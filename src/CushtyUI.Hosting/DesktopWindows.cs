using System.Collections.Concurrent;
using CushtyUI.Compositing;
using CushtyUI.Hosting.Tray;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.Android;
using CushtyUI.Platform.Cocoa;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

/// <summary>One open desktop window: its platform window, command queue, snapshot, context and render thread.</summary>
internal sealed class DesktopWindow
{
    public required AppWindow Handle;
    public required IPlatformWindow Window;
    public required CommandQueue Queue;
    public required PresentationSnapshot Snapshot;
    public required UiContext Ui;
    public required RenderLoop Render;
    public required NativeSurface Surface;
    public FontRasterizer? Rasterizer;
    /// <summary>Events for it arrived in this batch (it publishes even if it sent nothing).</summary>
    public bool HadEvents;
    /// <summary>Kept off the screen, by the app or because its owner is (<see cref="WindowVisibility"/>).</summary>
    public bool Concealed;
    /// <summary>Concealed because its owner is: shown again with it.</summary>
    public bool HiddenWithOwner;
    /// <summary>Concealed because there is no screen for it: shown once there is.</summary>
    public bool WaitsForScreen;
    /// <summary>To leave the screen once the frame on its way is done.</summary>
    public bool Leaving;
    /// <summary>It has been on screen: it comes back as it was, not as it was asked to open.</summary>
    public bool WasShown;
    /// <summary>On screen again, to be drawn once the batch that has its size is over (Wayland).</summary>
    public bool DrawsAfterBatch;
    public AppBase App => Handle.App;
}

/// <summary>
/// The desktop host's windows. Opening and closing happen between batches (<see cref="ApplyPending"/>), so the
/// list never changes while the loop walks it. Each window has its own render thread and GPU device; fonts and
/// the shaper are shared on the app thread, each render thread rasterizes with its own font faces.
/// </summary>
internal sealed class DesktopWindows(
    DesktopOptions options,
    AnimationClock clock,
    FontLibrary? fonts,
    FontShaper? shaper)
    : IWindowSystem, IDisposable
{
    private readonly DesktopOptions _options = options;
    private readonly AnimationClock _clock = clock;
    private readonly FontLibrary? _fonts = fonts;
    private readonly FontShaper? _shaper = shaper;
    private readonly List<AppWindow> _toOpen = [], _toClose = [], _toApply = [];
    private readonly ConcurrentQueue<(UiContext Ui, FileDialogResult Result)> _dialogs = new();
    private UiContext.QuitFlag? _quit;
    private bool _wake;
    private WindowIcon? _icon;
    private Imaging.ImageSource? _iconImage;
    private bool _iconRead;

    /// <summary>The OS's reduced motion and text size, given to each window as it's made.</summary>
    public SystemPreferences? Preferences { get; init; }

    /// <summary>Every window's semantic tree as one, for the accessibility bridge.</summary>
    public WindowSemantics Semantics { get; } = new();

    /// <summary>Shows and hides them.</summary>
    public WindowVisibility Visibility => field ??= new WindowVisibility(Open);

    /// <summary>What closed windows' apps still run.</summary>
    public UnfinishedWork Unfinished { get; } = new();

    /// <summary>Open windows, the main one first.</summary>
    public List<DesktopWindow> Open { get; } = [];

    /// <summary>
    /// The semantic tree's visual id of the window with this native handle (Windows), or -1: its root, once the tree
    /// has been read.
    /// </summary>
    public int FrameOf(nint nativeWindow)
    {
        foreach (DesktopWindow open in Open)
        {
            if (open.Window.NativeHandle == nativeWindow)
            {
                return open.Handle.FrameId;
            }
        }

        return -1;
    }

    /// <summary>The first error of any render thread.</summary>
    public Exception? RenderError
    {
        get
        {
            foreach (DesktopWindow open in Open)
            {
                if (open.Render.Error != null)
                {
                    return open.Render.Error;
                }
            }

            return null;
        }
    }

    public DesktopWindow? Find(uint id)
    {
        foreach (DesktopWindow open in Open)
        {
            if (open.Window.Id == id)
            {
                return open;
            }
        }

        return null;
    }

    private DesktopWindow? Find(AppWindow handle)
    {
        foreach (DesktopWindow open in Open)
        {
            if (open.Handle == handle)
            {
                return open;
            }
        }

        return null;
    }

    /// <summary>
    /// How long the loop may sleep: until the earliest app timer or a window's rest, 0 with posted events or a wake
    /// pending.
    /// </summary>
    public int TimeoutMs()
    {
        if (_wake || !_dialogs.IsEmpty)
        {
            _wake = false;
            return 0;
        }

        double timer = double.PositiveInfinity;
        foreach (DesktopWindow open in Open)
        {
            if (open.Ui.HasPostedEvents)
            {
                return 0;
            }

            timer = Math.Min(timer, Math.Min(open.App.NextTimer(open.Ui), open.Ui.RestDue));
        }

        if (double.IsPositiveInfinity(timer))
        {
            return -1;
        }

        double milliseconds = Math.Ceiling((timer - _clock.Now) * 1000);
        return (int)Math.Clamp(milliseconds, 0, int.MaxValue);
    }

    // The app's icon on a window as it opens, decoded with the first. A bad image is said once and the window kept.
    private void SetIcon(IPlatformWindow window)
    {
        if (!_iconRead && _options.Icon != null)
        {
            _iconRead = true;
            (_icon, string? error) = WindowIcon.Reader!(_options.Icon, _options.IconSize);
            if (_icon == null)
            {
                Console.Error.WriteLine("[cushtyui] warning: the app's icon can't be read: " + error);
            }
            else
            {
                _iconImage = Imaging.ImageSource.FromPixels(_icon.Width, _icon.Height, _icon.Rgba);
            }
        }

        if (_icon is { } icon)
        {
            window.SetIcon(icon.Width, icon.Height, icon.Rgba);
        }
    }

    public DesktopWindow Create(AppWindow handle)
    {
        using CocoaPool pool = DesktopPlatform.OpenPool(); // a first render can be before the loop's batches
        WindowOptions options = handle.Options;
        const int OtherWidth = 480, OtherHeight = 360;
        (int width, int height) = options.SizeOr(OtherWidth, OtherHeight);
        WindowBounds placement = Placement(handle, width, height);
        bool systemPlaces = options.Start == WindowStart.System;
        IPlatformWindow window = DesktopPlatform.Open(
            options.Title, placement, options.Resizable, options.Frame, options.State == WindowState.Maximized,
            systemPlaces, options.DesktopBlur, options.LayerRequest);
        LaunchTimeline.Mark("os window");
        if (options.Layer != null && !window.IsLayer)
        {
            Console.Error.WriteLine(
                "[cushtyui] warning: this desktop has no layer-shell, so the window opens as an ordinary one");
        }

        SetIcon(window);
        if (options.MinWidth > 0 || options.MinHeight > 0)
        {
            window.SetMinimumSize(options.MinWidth, options.MinHeight);
        }

        if (options.MaxWidth > 0 || options.MaxHeight > 0)
        {
            window.SetMaximumSize(options.MaxWidth, options.MaxHeight);
        }

        if (!options.MinimizeButton || !options.MaximizeButton)
        {
            window.SetButtons(options.MinimizeButton, options.MaximizeButton);
        }

        handle.Controls = window;

        var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var ui = new UiContext(queue, snapshot, _clock)
        {
            Shaper = _shaper,
            TextInput = window,
            Windows = this,
            Window = handle,
            FileDialogs = window.FileDialogs,
            TakesPictures = true,
            UrlOpener = DesktopPlatform.UrlOpener,
            ThreadWake = window.WakePlain, // thread-safe
            WindowControls = window,
            Frame = handle.Frame,
            AppIcon = _iconImage,
        };
        ui.DeliverFileDialog = (target, result) =>
        {
            _dialogs.Enqueue((target, result));
            if (Open.Count > 0)
            {
                Open[0].Window.WakePlain(); // thread-safe
            }
        };
        if (_quit == null)
        {
            _quit = ui.SharedQuit;
        }
        else
        {
            ui.SharedQuit = _quit;
        }

        handle.Ui = ui;

        FontRasterizer? rasterizer = _fonts?.CreateRasterizer(); // render-thread only
        NativeSurface surface = window.GetNativeSurface();
        DesktopOptions renderOptions = handle.IsMain ? _options : _options with { LiveStats = false };
        bool ownerConcealed = handle.IsOwned && Find(handle.Parent!) is { Concealed: true };
        bool concealed = (!options.Visible || ownerConcealed) && handle.Can(WindowCapabilities.Hide);
        var render = new RenderLoop(queue, snapshot, _clock, surface, renderOptions, rasterizer)
        {
            WaitsUntilShown = window.DrawsOnlyOnceShown,
            StartsHidden = concealed,
            DisplayRate = window.RefreshRate,
        };
        render.PresentationChanged = window.Wake; // one delegate, created once
        render.BeforePresent = window.BeforePresent;
        render.AfterPresent = window.AfterPresent;
        (int pixelWidth, int pixelHeight) = window.PixelSize;
        if (DesktopPlatform.UsesAndroid)
        {
            AndroidWindow.DrawnBy(surface, render.TakeSurface, render.GiveSurface);
        }

        LaunchTimeline.Mark("rasterizer");
        // The GPU device is made on the render thread, most of the time to a first frame: the app starts meanwhile.
        render.Begin(pixelWidth + (2 * window.Inset), pixelHeight + (2 * window.Inset));
        handle.Native = surface;

        if (handle.IsOwned && Find(handle.Parent!) is { } parent)
        {
            window.SetParent(parent.Window, options.Modal);
        }

        if (options.TopMost)
        {
            window.SetTopMost(true);
        }

        WindowEvents.Resize(ui, pixelWidth, pixelHeight, window.Scale, window.Inset);
        ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        ui.SystemTheme = DesktopPlatform.SystemTheme;
        if (OperatingSystem.IsMacOS() && DesktopPlatform.UsesCocoa)
        {
            UiContext.SystemMenuBar = true;
        }

        Preferences?.ApplyTo(ui);
        LaunchTimeline.Mark("ui");
        handle.App.OnStart(ui);
        LaunchTimeline.Mark("app start");
        FitToContent(handle, window, ui);
        handle.FollowBlur();
        ui.Commit();
        try
        {
            render.WaitUntilReady();
        }
        catch (RendererUnavailableException)
        {
            render.Stop(TimeSpan.FromSeconds(2));
            window.Dispose();
            queue.Dispose();
            rasterizer?.Dispose();
            throw;
        }

        // The app started before the renderer was there to say so: it hears now, before the window is shown.
        if (handle.IsBlurred && !render.CanBeTransparent)
        {
            handle.CanDrawSeeThrough = false;
            WindowEvents.FollowBlur(handle.App, ui);
        }

        if (!handle.IsMain && _options.LiveStats)
        {
            // Each window makes its own device: after the first went to software, this says where a new one is.
            Console.WriteLine($"[cushtyui] window \"{options.Title}\": {render.RendererDescription}");
        }

        var made = new DesktopWindow
        {
            Handle = handle,
            Window = window,
            Queue = queue,
            Snapshot = snapshot,
            Ui = ui,
            Render = render,
            Surface = surface,
            Rasterizer = rasterizer,
            Concealed = concealed,
            HiddenWithOwner = ownerConcealed && options.Visible,
        };
        Open.Add(made);
        FollowWaker();
        Semantics.Add(handle);
        // A batch follows, for what its app did as it started (a command posted, a tray icon): the system sends a
        // window that opens hidden nothing, so the loop may have no event to wait for.
        _wake = true;
        return made;
    }

    // A window that follows its content takes the size its views laid out at, before it is shown, kept centred where
    // it was centred.
    private static void FitToContent(AppWindow handle, IPlatformWindow window, UiContext ui)
    {
        void LayOut(int width, int height)
        {
            float scale = window.Scale;
            int pixelWidth = (int)MathF.Round(width * scale), pixelHeight = (int)MathF.Round(height * scale);
            WindowEvents.Resize(ui, pixelWidth, pixelHeight, scale, window.Inset);
            handle.App.OnResize(ui);
        }

        float askedWidth = ui.Width, askedHeight = ui.Height;
        if (WindowFit.Fit(handle, ui, window.Screen, LayOut) is not (int width, int height))
        {
            return;
        }

        WindowBounds now = window.Bounds;
        bool placed = handle.Options.X != null && handle.Options.Y != null;
        int? x = now.X, y = now.Y;
        if (!placed)
        {
            float scale = window.Scale;
            x += (int)MathF.Round((askedWidth - width) * scale / 2);
            y += (int)MathF.Round((askedHeight - height) * scale / 2);
        }

        window.SetBounds(new WindowBounds(x, y, width, height));
        LayOut(width, height);
    }

    // Where a window opens: where it was asked to, else centred over its opener where that says where it is (the
    // platform centres the rest on a screen, or places it with WindowStart.System).
    private WindowBounds Placement(AppWindow handle, int width, int height)
    {
        WindowOptions options = handle.Options;
        if (options.X is int x && options.Y is int y)
        {
            return new WindowBounds(x, y, width, height);
        }

        bool overOwner = options.Start is null or WindowStart.CenterOwner;
        if (overOwner
            && handle.Parent is { } opener
            && Find(opener) is { } owner
            && owner.Handle.Bounds is { X: int ownerX, Y: int ownerY } ownerBounds)
        {
            // Screen coordinates are the screen's pixels: the sizes go there at the opener's scale.
            float scale = owner.Window.Scale;
            int left = ownerX + (int)MathF.Round((ownerBounds.Width - width) * scale / 2);
            int top = ownerY + (int)MathF.Round((ownerBounds.Height - height) * scale / 2);
            return new WindowBounds(left, top, width, height);
        }

        return new WindowBounds(null, null, width, height);
    }

    /// <summary>The desktop's tray once a page has asked for it, null in an app with no icon there.</summary>
    public SystemTray? Tray { get; private set; }

    private bool _trayOpened;

    // Opened by the app's first call that needs it, which is what keeps it out of an app with none.
    private SystemTray? OpenTray()
    {
        if (!_trayOpened)
        {
            _trayOpened = true;
            Tray = SystemTray.Open(WakeAny);
            Tray?.HasTrayChanged = () => Open.ForEach(window => window.App.RenderAgain());
        }

        return Tray;
    }

    bool IWindowSystem.HasTray => OpenTray() is { HasTray: true };

    void IWindowSystem.ShowTray(AppWindow window, int visualId, TrayLook look)
    {
        if (window.IsOpen) // a closed one's app may still render, for what it had begun
        {
            OpenTray()?.Show(window, visualId, look);
        }
    }

    void IWindowSystem.HideTray(AppWindow window, int visualId) => Tray?.Hide(window, visualId);

    void IWindowSystem.Open(AppWindow window) => _toOpen.Add(window);

    void IWindowSystem.Close(AppWindow window)
    {
        if (!_toClose.Contains(window))
        {
            _toClose.Add(window);
        }
    }

    /// <summary>
    /// Whether the loop is in its wait, with no batch running. The system can call the app there, on the app's thread:
    /// a notification icon's window or a timer of the app's own.
    /// </summary>
    public bool IsWaiting { get; set; }

    void IWindowSystem.Wake()
    {
        _wake = true;
        if (IsWaiting)
        {
            WakeAny(); // how long it waits is settled, so only an event ends it
        }
    }

    void IWindowSystem.Raise(AppWindow window) => Find(window)?.Window.Raise();

    void IWindowSystem.SetVisible(AppWindow window, bool visible)
    {
        if (Find(window) is { } found)
        {
            Visibility.Set(found, visible);
        }
    }

    void IWindowSystem.Apply(AppWindow window)
    {
        if (!_toApply.Contains(window))
        {
            _toApply.Add(window);
        }
    }

    /// <summary>Opens and closes what the batch asked for, and carries out the windows' requests.</summary>
    public void ApplyPending()
    {
        for (int i = 0; i < _toApply.Count; i++)
        {
            _toApply[i].ApplyRequests();
        }

        _toApply.Clear();
        Visibility.Follow();
        for (int i = 0; i < _toClose.Count; i++)
        {
            CloseTree(_toClose[i]);
        }

        _toClose.Clear();
        for (int i = 0; i < _toOpen.Count; i++)
        {
            AppWindow handle = _toOpen[i];
            if (!handle.IsOpen)
            {
                continue; // closed before it opened
            }

            if (handle.Parent is { } parent && Find(parent) == null)
            {
                handle.IsOpen = false; // its parent closed in the same batch
                continue;
            }

            try
            {
                Visibility.Open(Create(handle));
            }
            catch (Exception error)
            {
                handle.IsOpen = false;
                Console.Error.WriteLine($"[cushtyui] could not open window \"{handle.Title}\": {error.Message}");
                continue;
            }

            if (handle.Options.Modal && handle.Parent is { } owner && Find(owner) is { } ownerWindow)
            {
                owner.ModalChildren++;
                owner.ModalChild = handle;
                // The owner's hover and press end now: it gets no pointer input until the dialog closes.
                ownerWindow.Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerLeave });
            }
        }

        _toOpen.Clear();
    }

    private void CloseTree(AppWindow handle)
    {
        if (handle.IsMain && !(_options.QuitWhenLastWindowCloses && OthersStayOpen(handle)))
        {
            handle.Ui?.Quit(); // the loop ends; the host closes the rest
            return;
        }

        for (int i = Open.Count - 1; i >= 0; i--)
        {
            if (i < Open.Count && Open[i].Handle.Parent == handle && Open[i].Handle.IsOwned)
            {
                CloseTree(Open[i].Handle);
            }
        }

        foreach (AppWindow pending in _toOpen)
        {
            if (pending.Parent == handle && pending.IsOwned)
            {
                pending.IsOpen = false;
            }
        }

        if (Find(handle) is { } found)
        {
            Destroy(found);
        }

        if (Open.Count == 0)
        {
            handle.Ui?.Quit(); // the main window closed before: this was the last
        }
    }

    // Whether a window not owned by this one is open, which closing it leaves open.
    private bool OthersStayOpen(AppWindow handle)
    {
        foreach (DesktopWindow window in Open)
        {
            if (window.Handle != handle && !OwnedBy(window.Handle, handle))
            {
                return true;
            }
        }

        return false;
    }

    private static bool OwnedBy(AppWindow window, AppWindow owner)
    {
        for (AppWindow? at = window; at is { IsOwned: true }; at = at.Parent)
        {
            if (at.Parent == owner)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Wakes the loop, from any thread, through a window still open (the main one may have closed before the app
    /// quits).
    /// </summary>
    public void WakeAny() => Volatile.Read(ref _waker)?.WakePlain();

    // The first open window, which WakeAny wakes: kept as the windows open and close, read from any thread.
    private IPlatformWindow? _waker;

    private void FollowWaker() => Volatile.Write(ref _waker, Open.Count > 0 ? Open[0].Window : null);

    private void Destroy(DesktopWindow window)
    {
        AppWindow handle = window.Handle;
        Open.Remove(window);
        FollowWaker();
        Semantics.Remove(handle);
        handle.IsOpen = false;
        handle.IsActive = false;
        Tray?.Closed(handle);
        window.App.HearClosed(window.Ui);
        window.Render.Stop(TimeSpan.FromSeconds(2));
        window.Ui.ThreadWake = WakeAny; // what its app still runs wakes a window that's there
        window.Ui.TextInput = null;
        window.Window.Dispose();
        Unfinished.Add(window.App);
        window.Queue.Dispose();
        window.Rasterizer?.Dispose();
        if (handle.Options.Modal && handle.Parent is { } owner)
        {
            owner.ModalChildren--;
            if (owner.ModalChild == handle)
            {
                owner.ModalChild = null;
            }

            if (Find(owner) is { } parent)
            {
                parent.Window.Raise();
            }
        }
    }

    /// <summary>Hands answered file dialogs to the apps that asked (on the app thread).</summary>
    public void DeliverDialogs()
    {
        while (_dialogs.TryDequeue(out (UiContext Ui, FileDialogResult Result) delivery))
        {
            if (delivery.Ui.Window is { IsOpen: false })
            {
                continue; // its window closed meanwhile
            }

            delivery.Ui.Window?.App.OnFileDialog(delivery.Ui, delivery.Result);
        }
    }

    /// <summary>
    /// Closes every window but <paramref name="except"/>, or every one (children before parents).
    /// </summary>
    public void CloseAll(DesktopWindow? except = null)
    {
        for (int i = Open.Count - 1; i >= 0; i--)
        {
            if (Open[i] != except)
            {
                Destroy(Open[i]);
            }
        }
    }

    public void Dispose()
    {
        Tray?.Dispose();
        foreach (DesktopWindow open in Open)
        {
            open.Render.Stop(TimeSpan.FromSeconds(2));
            open.Window.Dispose();
            open.Queue.Dispose();
            open.Rasterizer?.Dispose();
        }

        Open.Clear();
    }
}
