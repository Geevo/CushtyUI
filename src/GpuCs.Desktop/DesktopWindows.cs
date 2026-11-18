using System.Collections.Concurrent;
using GpuCs.Compositing;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.Text.FreeType;

namespace GpuCs.Desktop;

/// <summary>One open desktop window: its SDL window, command queue, snapshot, context and render thread.</summary>
internal sealed class DesktopWindow
{
    public required AppWindow Handle;
    public required Sdl3Window Window;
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
    public DesktopApp App => Handle.App;
}

/// <summary>
/// The desktop host's windows. Opening and closing happen between batches (<see cref="ApplyPending"/>), so the
/// list never changes while the loop walks it. Each window has its own render thread and Dawn device; fonts and
/// the shaper are shared on the app thread, each render thread rasterizes with its own FreeType instance.
/// </summary>
internal sealed class DesktopWindows : IWindowSystem, IDisposable
{
    private readonly DesktopOptions _options;
    private readonly AnimationClock _clock;
    private readonly FontLibrary? _fonts;
    private readonly HarfBuzzShaper? _shaper;
    private readonly List<AppWindow> _toOpen = [], _toClose = [];
    private readonly ConcurrentQueue<(UiContext Ui, FileDialogResult Result)> _dialogs = new();
    private UiContext.QuitFlag? _quit;
    private bool _wake;

    public DesktopWindows(DesktopOptions options, AnimationClock clock, FontLibrary? fonts, HarfBuzzShaper? shaper)
    {
        _options = options;
        _clock = clock;
        _fonts = fonts;
        _shaper = shaper;
    }

    /// <summary>Every window's semantic tree as one, for the accessibility bridge.</summary>
    public WindowSemantics Semantics { get; } = new();

    /// <summary>Open windows, the main one first.</summary>
    public List<DesktopWindow> Open { get; } = [];

    /// <summary>The semantic tree's visual id of the window with this native handle (Windows), or -1: its root, once the tree has been read.</summary>
    public int FrameOf(nint nativeWindow)
    {
        foreach (DesktopWindow w in Open)
            if (w.Window.NativeHandle == nativeWindow) return w.Handle.FrameId;
        return -1;
    }

    /// <summary>The first error of any render thread.</summary>
    public Exception? RenderError
    {
        get
        {
            foreach (DesktopWindow w in Open)
                if (w.Render.Error != null) return w.Render.Error;
            return null;
        }
    }

    public DesktopWindow? Find(uint id)
    {
        foreach (DesktopWindow w in Open)
            if (w.Window.Id == id) return w;
        return null;
    }

    private DesktopWindow? Find(AppWindow handle)
    {
        foreach (DesktopWindow w in Open)
            if (w.Handle == handle) return w;
        return null;
    }

    /// <summary>How long the loop may sleep: until the earliest app timer, 0 with posted events or a wake pending.</summary>
    public int TimeoutMs()
    {
        if (_wake || !_dialogs.IsEmpty)
        {
            _wake = false;
            return 0;
        }
        double timer = double.PositiveInfinity;
        foreach (DesktopWindow w in Open)
        {
            if (w.Ui.HasPostedEvents) return 0;
            timer = Math.Min(timer, w.App.NextTimer(w.Ui));
        }
        return double.IsPositiveInfinity(timer) ? -1 : (int)Math.Clamp(Math.Ceiling((timer - _clock.Now) * 1000), 0, int.MaxValue);
    }

    public DesktopWindow Create(AppWindow handle, bool show)
    {
        WindowOptions o = handle.Options;
        var window = new Sdl3Window(o.Title, o.Width, o.Height, o.Resizable, o.Frame);
        if (o.MinWidth > 0 || o.MinHeight > 0) window.SetMinimumSize(o.MinWidth, o.MinHeight);
        var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var ui = new UiContext(queue, snapshot, _clock)
        {
            Shaper = _shaper,
            TextInput = window,
            Windows = this,
            Window = handle,
            FileDialogs = new SdlFileDialogs(window),
            UrlOpener = GpuCs.Platform.Sdl3.SdlUrls.Open,
            ThreadWake = window.WakePlain, // SDL_PushEvent is thread-safe
            WindowControls = window,
            Frame = o.Frame,
        };
        ui.DeliverFileDialog = (target, result) =>
        {
            _dialogs.Enqueue((target, result));
            if (Open.Count > 0) Open[0].Window.WakePlain(); // SDL_PushEvent is thread-safe
        };
        if (_quit == null) _quit = ui.SharedQuit;
        else ui.SharedQuit = _quit;
        handle.Ui = ui;

        FreeTypeRasterizer? rasterizer = _fonts?.CreateRasterizer(); // render-thread only
        NativeSurface surface = window.GetNativeSurface();
        DesktopOptions renderOptions = handle.IsMain ? _options : _options with { Title = o.Title, LiveStats = false };
        var render = new RenderLoop(queue, snapshot, _clock, surface, renderOptions, rasterizer);
        render.PresentationChanged = window.Wake; // one delegate, created once
        render.BeforePresent = window.BeforePresent;
        (int pw, int ph) = window.PixelSize;
        render.Start(pw + 2 * window.Inset, ph + 2 * window.Inset);

        if (handle.Parent != null && Find(handle.Parent) is { } parent) window.SetParent(parent.Window, o.Modal);
        var w = new DesktopWindow
        {
            Handle = handle, Window = window, Queue = queue, Snapshot = snapshot, Ui = ui, Render = render,
            Surface = surface, Rasterizer = rasterizer,
        };
        Open.Add(w);
        Semantics.Add(handle);

        DesktopHost.ApplySize(ui, pw, ph, window.Scale, window.Inset);
        ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        ui.SystemTheme = Sdl3Window.SystemTheme;
        handle.App.OnStart(ui);
        ui.Commit();
        if (show) window.Show();
        return w;
    }

    void IWindowSystem.Open(AppWindow window) => _toOpen.Add(window);

    void IWindowSystem.Close(AppWindow window)
    {
        if (!_toClose.Contains(window)) _toClose.Add(window);
    }

    void IWindowSystem.Wake() => _wake = true;

    void IWindowSystem.Raise(AppWindow window) => Find(window)?.Window.Raise();

    /// <summary>Opens and closes what the batch asked for.</summary>
    public void ApplyPending()
    {
        for (int i = 0; i < _toClose.Count; i++) CloseTree(_toClose[i]);
        _toClose.Clear();
        for (int i = 0; i < _toOpen.Count; i++)
        {
            AppWindow handle = _toOpen[i];
            if (!handle.IsOpen) continue; // closed before it opened
            if (handle.Parent is { } parent && Find(parent) == null)
            {
                handle.IsOpen = false; // its parent closed in the same batch
                continue;
            }
            try
            {
                Create(handle, show: true);
            }
            catch (Exception e)
            {
                handle.IsOpen = false;
                Console.Error.WriteLine($"[gpu-cs] could not open window \"{handle.Title}\": {e.Message}");
                continue;
            }
            if (handle.Options.Modal && handle.Parent is { } owner && Find(owner) is { } p)
            {
                owner.ModalChildren++;
                owner.ModalChild = handle;
                // The owner's hover and press end now: it gets no pointer input until the dialog closes.
                p.Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PointerLeave });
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
            if (i < Open.Count && Open[i].Handle.Parent == handle) CloseTree(Open[i].Handle);
        foreach (AppWindow pending in _toOpen)
            if (pending.Parent == handle) pending.IsOpen = false;
        if (Find(handle) is { } w) Destroy(w);
    }

    private void Destroy(DesktopWindow w)
    {
        AppWindow handle = w.Handle;
        Open.Remove(w);
        Semantics.Remove(handle);
        handle.IsOpen = false;
        handle.IsActive = false;
        w.App.OnClosed(w.Ui);
        w.Render.Stop(TimeSpan.FromSeconds(2));
        w.Window.Dispose();
        w.Queue.Dispose();
        w.Rasterizer?.Dispose();
        if (handle.Options.Modal && handle.Parent is { } owner)
        {
            owner.ModalChildren--;
            if (owner.ModalChild == handle) owner.ModalChild = null;
            if (Find(owner) is { } p) p.Window.Raise();
        }
    }

    /// <summary>Hands answered file dialogs to the apps that asked (on the app thread).</summary>
    public void DeliverDialogs()
    {
        while (_dialogs.TryDequeue(out var d))
        {
            if (d.Ui.Window is { IsOpen: false }) continue; // its window closed meanwhile
            d.Ui.Window?.App.OnFileDialog(d.Ui, d.Result);
        }
    }

    /// <summary>Closes every window but <paramref name="except"/> (children before parents).</summary>
    public void CloseAll(DesktopWindow except)
    {
        for (int i = Open.Count - 1; i >= 0; i--)
            if (Open[i] != except) Destroy(Open[i]);
    }

    public void Dispose()
    {
        foreach (DesktopWindow w in Open)
        {
            w.Render.Stop(TimeSpan.FromSeconds(2));
            w.Window.Dispose();
            w.Queue.Dispose();
            w.Rasterizer?.Dispose();
        }
        Open.Clear();
    }
}
