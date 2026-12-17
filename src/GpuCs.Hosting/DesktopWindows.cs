using GpuCs.UI;
using System.Collections.Concurrent;
using GpuCs.Compositing;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text.FreeType;

namespace GpuCs.Hosting;

/// <summary>One open desktop window: its SDL window, command queue, snapshot, context and render thread.</summary>
internal sealed class DesktopWindow
{
    public required AppWindow Handle;
    public required IPlatformWindow Window;
    public required CommandQueue Queue;
    public required PresentationSnapshot Snapshot;
    public required UiContext Ui;
    public required RenderLoop Render;
    public required NativeSurface Surface;
    public FreeTypeRasterizer? Rasterizer;
    /// <summary>Events for it arrived in this batch (it publishes even if it sent nothing).</summary>
    public bool HadEvents;
    /// <summary>Whether it was maximized when the app last heard (a change sends WindowStateChanged).</summary>
    public bool WasMaximized;
    /// <summary>What the system let it do when the app last heard (a change sends WindowStateChanged).</summary>
    public WindowCapabilities WasCapabilities = WindowCapabilities.All;
    public AppBase App => Handle.App;
}

/// <summary>
/// The desktop host's windows. Opening and closing happen between batches (<see cref="ApplyPending"/>), so the
/// list never changes while the loop walks it. Each window has its own render thread and GPU device; fonts and
/// the shaper are shared on the app thread, each render thread rasterizes with its own FreeType instance.
/// </summary>
internal sealed class DesktopWindows(
    DesktopOptions options,
    AnimationClock clock,
    FontLibrary? fonts,
    HarfBuzzShaper? shaper)
    : IWindowSystem, IDisposable
{
    private readonly DesktopOptions _options = options;
    private readonly AnimationClock _clock = clock;
    private readonly FontLibrary? _fonts = fonts;
    private readonly HarfBuzzShaper? _shaper = shaper;
    private readonly List<AppWindow> _toOpen = [], _toClose = [];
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
            _icon = WindowIcon.Decode(_options.Icon, _options.IconSize, Imaging.ImageSource.Decoder, out string? error);
            if (_icon == null)
            {
                Console.Error.WriteLine("[gpu-cs] warning: the app's icon can't be read: " + error);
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

    public DesktopWindow Create(AppWindow handle, bool show)
    {
        WindowOptions options = handle.Options;
        var placement = new WindowBounds(options.X, options.Y, options.Width, options.Height);
        IPlatformWindow window = DesktopPlatform.Open(
            options.Title, placement, options.Resizable, options.Frame, options.Maximized);
        LaunchTimeline.Mark("os window");
        SetIcon(window);
        if (options.MinWidth > 0 || options.MinHeight > 0)
        {
            window.SetMinimumSize(options.MinWidth, options.MinHeight);
        }

        var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var ui = new UiContext(queue, snapshot, _clock)
        {
            Shaper = _shaper,
            TextInput = window,
            Windows = this,
            Window = handle,
            FileDialogs = window.FileDialogs,
            UrlOpener = DesktopPlatform.UrlOpener,
            ThreadWake = window.WakePlain, // thread-safe
            WindowControls = window,
            Frame = options.Frame,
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

        FreeTypeRasterizer? rasterizer = _fonts?.CreateRasterizer(); // render-thread only
        NativeSurface surface = window.GetNativeSurface();
        DesktopOptions renderOptions = handle.IsMain ? _options : _options with
        {
            Title = options.Title,
            LiveStats = false
        };
        var render = new RenderLoop(queue, snapshot, _clock, surface, renderOptions, rasterizer)
        {
            WaitsUntilShown = window.DrawsOnlyOnceShown,
        };
        render.PresentationChanged = window.Wake; // one delegate, created once
        render.BeforePresent = window.BeforePresent;
        render.AfterPresent = window.AfterPresent;
        (int pixelWidth, int pixelHeight) = window.PixelSize;
        LaunchTimeline.Mark("rasterizer");
        // The GPU device is made on the render thread, most of the time to a first frame: the app starts meanwhile.
        render.Begin(pixelWidth + (2 * window.Inset), pixelHeight + (2 * window.Inset));

        if (handle.Parent != null && Find(handle.Parent) is { } parent)
        {
            window.SetParent(parent.Window, options.Modal);
        }

        WindowEvents.Resize(ui, pixelWidth, pixelHeight, window.Scale, window.Inset);
        ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        ui.SystemTheme = DesktopPlatform.SystemTheme;
        Preferences?.ApplyTo(ui);
        LaunchTimeline.Mark("ui");
        handle.App.OnStart(ui);
        LaunchTimeline.Mark("app start");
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

        if (!handle.IsMain && _options.LiveStats)
        {
            // Each window makes its own device: after the first went to software, this says where a new one is.
            Console.WriteLine($"[gpu-cs] window \"{options.Title}\": {render.RendererDescription}");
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
        };
        Open.Add(made);
        Semantics.Add(handle);
        if (show)
        {
            window.Show();
        }

        return made;
    }

    void IWindowSystem.Open(AppWindow window) => _toOpen.Add(window);

    void IWindowSystem.Close(AppWindow window)
    {
        if (!_toClose.Contains(window))
        {
            _toClose.Add(window);
        }
    }

    void IWindowSystem.Wake() => _wake = true;

    void IWindowSystem.Raise(AppWindow window) => Find(window)?.Window.Raise();

    /// <summary>Opens and closes what the batch asked for.</summary>
    public void ApplyPending()
    {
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
                Create(handle, show: true);
            }
            catch (Exception error)
            {
                handle.IsOpen = false;
                Console.Error.WriteLine($"[gpu-cs] could not open window \"{handle.Title}\": {error.Message}");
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
        if (handle.IsMain)
        {
            handle.Ui?.Quit(); // the loop ends; the host closes the rest
            return;
        }

        for (int i = Open.Count - 1; i >= 0; i--)
        {
            if (i < Open.Count && Open[i].Handle.Parent == handle)
            {
                CloseTree(Open[i].Handle);
            }
        }

        foreach (AppWindow pending in _toOpen)
        {
            if (pending.Parent == handle)
            {
                pending.IsOpen = false;
            }
        }

        if (Find(handle) is { } found)
        {
            Destroy(found);
        }
    }

    private void Destroy(DesktopWindow window)
    {
        AppWindow handle = window.Handle;
        Open.Remove(window);
        Semantics.Remove(handle);
        handle.IsOpen = false;
        handle.IsActive = false;
        window.App.OnClosed(window.Ui);
        window.Render.Stop(TimeSpan.FromSeconds(2));
        window.Window.Dispose();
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

    /// <summary>Closes every window but <paramref name="except"/> (children before parents).</summary>
    public void CloseAll(DesktopWindow except)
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
