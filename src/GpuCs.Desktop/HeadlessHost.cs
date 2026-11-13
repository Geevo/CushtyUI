using GpuCs.Compositing;
using GpuCs.Diagnostics;
using GpuCs.Graphics.WebGpu;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.AtSpi;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Desktop;

public sealed record HeadlessOptions
{
    /// <summary>Viewport size in logical pixels.</summary>
    public int Width { get; init; } = 960;
    public int Height { get; init; } = 640;
    public float Scale { get; init; } = 1;

    /// <summary>Fonts for text (the caller keeps ownership). Null: no text is shaped or drawn.</summary>
    public FontLibrary? Fonts { get; init; }

    /// <summary>
    /// Render frames through Dawn into an offscreen texture (needed for <see cref="HeadlessHost.Capture"/>).
    /// False runs the compositor only: layout, motion, hit testing and semantics, with no GPU at all.
    /// </summary>
    public bool Render { get; init; } = true;

    /// <summary>Clock time at start (seconds).</summary>
    public double StartTime { get; init; }

    /// <summary>
    /// Puts the app on the AT-SPI accessibility bus (Linux), so pyatspi or a screen reader can read and drive it
    /// while the caller pumps. Off by default: tests don't touch the session's buses unless they ask to.
    /// </summary>
    public bool Accessibility { get; init; }
}

/// <summary>Text input for a headless host: records what the app asked for and keeps an in-memory clipboard.</summary>
public sealed class HeadlessTextInput : ITextInputHost
{
    public bool Active { get; private set; }
    public RectF Area { get; private set; }
    public float CaretX { get; private set; }
    public string Clipboard { get; set; } = "";

    public void StartTextInput() => Active = true;
    public void StopTextInput() => Active = false;

    public void SetTextInputArea(RectF area, float caretX)
    {
        Area = area;
        CaretX = caretX;
    }

    public void SetClipboardText(ReadOnlySpan<char> text) => Clipboard = text.ToString();

    public int GetClipboardText(ref char[] buffer)
    {
        if (buffer.Length < Clipboard.Length) buffer = new char[Clipboard.Length];
        Clipboard.CopyTo(buffer);
        return Clipboard.Length;
    }
}

/// <summary>
/// Runs a <see cref="DesktopApp"/> with no window, display or second thread: events go in through the
/// same dispatch the desktop host uses, and each <see cref="Pump"/> applies the app's commands to the
/// compositor and produces a frame at the manual clock's time. Time only moves when the caller moves
/// it, so runs are deterministic. With <see cref="HeadlessOptions.Render"/> frames go through the real
/// Dawn pipeline into an offscreen texture that <see cref="Capture"/> reads back.
/// <para>For tests, benchmarks and agents that drive and inspect an app.</para>
/// </summary>
public sealed class HeadlessHost : IDisposable
{
    private readonly DesktopApp _app;
    private readonly CommandQueue _queue = new(16384, growable: true);
    private readonly HarfBuzzShaper? _shaper;
    private readonly FreeTypeRasterizer? _rasterizer;
    private readonly GlyphCache? _glyphs;
    private readonly global::GpuCs.Scene.Scene _scene = new();
    private readonly WebGpuRenderer? _renderer;
    private bool _presentationPending;
    private int _lastScrollVersion;

    public HeadlessHost(DesktopApp app, HeadlessOptions? options = null)
    {
        options ??= new HeadlessOptions();
        _app = app;
        Clock = new ManualAnimationClock(options.StartTime);
        Snapshot = new PresentationSnapshot();
        Ui = new UiContext(_queue, Snapshot, Clock) { TextInput = TextInput };
        if (options.Fonts is { } fonts)
        {
            _shaper = fonts.CreateShaper();
            _rasterizer = fonts.CreateRasterizer();
            _glyphs = new GlyphCache(_rasterizer);
            Ui.Shaper = _shaper;
        }
        Compositor = new Compositor(_glyphs);
        GpuCs.Imaging.ImageSource.InstallDefaultDecoder(GpuCs.Platform.Sdl3.SdlImage.TryCreate());
        int pw = (int)MathF.Round(options.Width * options.Scale), ph = (int)MathF.Round(options.Height * options.Scale);
        if (options.Render) _renderer = WebGpuRenderer.CreateOffscreen(pw, ph);

        DesktopHost.ApplySize(Ui, pw, ph, options.Scale);
        Ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        _app.OnStart(Ui);
        Ui.Commit();
        Frame();
        if (options.Accessibility && app.SemanticTree is { } tree)
            AccessibilityBridge = AtSpiBridge.Start(tree, app.SemanticActions, "gpu-cs headless", static () => { }, windowActive: true);
    }

    /// <summary>The AT-SPI bridge when <see cref="HeadlessOptions.Accessibility"/> asked for one (it connects in the background).</summary>
    public AtSpiBridge? AccessibilityBridge { get; }

    public UiContext Ui { get; }
    public ManualAnimationClock Clock { get; }
    public double Now => Clock.Now;
    public Compositor Compositor { get; }
    public PresentationSnapshot Snapshot { get; }
    public HeadlessTextInput TextInput { get; } = new();
    public GlyphCache? GlyphCache => _glyphs;

    /// <summary>Adapter and backend of the offscreen renderer, or "none" without one.</summary>
    public string RendererDescription => _renderer is { } r ? $"{r.AdapterName} via Dawn/{r.BackendName}" : "none";

    /// <summary>Frames produced so far (only frames where something changed on screen).</summary>
    public int FramesRendered { get; private set; }

    /// <summary>Managed bytes allocated by the last frame (tick, scene, render, snapshot).</summary>
    public long LastFrameAllocatedBytes { get; private set; }

    /// <summary>True once the app called <see cref="UiContext.Quit"/>.</summary>
    public bool QuitRequested => Ui.QuitRequested;

    /// <summary>Queues an event; it is handled by the next <see cref="Pump"/>. A zero timestamp means "now".</summary>
    public void Post(PlatformEvent ev) => Ui.PostEvent(ev);

    /// <summary>
    /// Handles queued events, runs a due app timer, publishes the app's commands and produces a frame at the
    /// current clock time (if anything changed). Render-thread notifications (scrolling moved content, a
    /// paced drag may go on) are queued as events for the next pump, as the desktop host delivers them.
    /// </summary>
    public void Pump()
    {
        while (!Ui.QuitRequested && Ui.TryTakePostedEvent(out PlatformEvent ev))
        {
            if (ev.Kind == PlatformEventKind.PresentationChanged) _presentationPending = false;
            DesktopHost.Handle(_app, Ui, in ev);
        }
        AccessibilityBridge?.Pump();
        if (!Ui.QuitRequested) _app.OnEventsHandled(Ui);
        if (Now >= _app.NextTimer(Ui)) _app.OnTimer(Ui);
        Ui.Commit();
        AccessibilityBridge?.AfterCommit();
        Frame();
    }

    /// <summary>Moves the clock forward in frame-sized steps, pumping at each.</summary>
    public void Advance(double seconds, double frameInterval = 1.0 / 60)
    {
        Pump();
        double end = Now + seconds;
        while (Now < end - 1e-9)
        {
            Clock.Set(Math.Min(end, Now + frameInterval));
            Pump();
        }
    }

    /// <summary>
    /// Pumps frame by frame until nothing animates, nothing needs drawing and no event is queued (timers such
    /// as a caret blink or a pending tooltip don't count). Returns the time it took; throws if motion is still
    /// running after <paramref name="maxSeconds"/> (a spring that never settles is a bug worth seeing).
    /// </summary>
    public double Settle(double maxSeconds = 10, double frameInterval = 1.0 / 60)
    {
        double start = Now;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        Pump();
        while (Compositor.IsAnimating || Compositor.NeedsRedraw || Ui.HasPostedEvents || GpuCs.Imaging.ImageSource.Pending > 0)
        {
            // Decodes run on worker threads in real time: wait for them without moving the clock.
            if (!Compositor.IsAnimating && !Compositor.NeedsRedraw && !Ui.HasPostedEvents)
            {
                if (waited.Elapsed.TotalSeconds > maxSeconds)
                    throw new TimeoutException($"{GpuCs.Imaging.ImageSource.Pending} image(s) still loading after {maxSeconds} s");
                Thread.Sleep(1);
                Pump();
                continue;
            }
            if (Now - start > maxSeconds)
                throw new TimeoutException($"Still animating after {maxSeconds} s: {Compositor.DescribeActive(Now)}");
            Clock.Set(Now + frameInterval);
            Pump();
        }
        return Now - start;
    }

    /// <summary>Renders the current state (at the current clock time) and reads it back. Needs <see cref="HeadlessOptions.Render"/>.</summary>
    public RgbaImage Capture()
    {
        WebGpuRenderer renderer = _renderer ?? throw new InvalidOperationException("Capture needs HeadlessOptions.Render.");
        Compositor.Invalidate();
        Frame();
        var image = new RgbaImage(renderer.PixelWidth, renderer.PixelHeight);
        renderer.ReadPixels(image.Pixels);
        return image;
    }

    private void Frame()
    {
        long limit = _queue.DrainLimit();
        while (_queue.TryDequeue(limit, out CompositorCommand cmd))
        {
            Compositor.Apply(cmd);
            if (cmd.Kind == CommandKind.SetViewport) _renderer?.Resize((int)cmd.Value.X, (int)cmd.Value.Y);
        }
        double now = Now;
        Compositor.CheckTimers(now);
        if (!Compositor.IsAnimating && !Compositor.NeedsRedraw)
        {
            if (Snapshot.TakeWakeRequest())
            {
                Snapshot.MarkCaughtUp();
                NotifyPresentation();
            }
            return;
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        Compositor.Tick(now);
        Compositor.BuildScene(_scene, now);
        if (_renderer != null)
        {
            FrameStatus status = _renderer.BeginFrame();
            if (status == FrameStatus.DeviceLost) throw new InvalidOperationException("GPU device lost: " + _renderer.DeviceLossReason);
            if (status == FrameStatus.Presented) _renderer.EndFrame(_scene, Compositor.Background, Compositor.Scale, _glyphs, Compositor.Images);
            if (_renderer.DeviceError is { } err) throw new InvalidOperationException("GPU error: " + err);
        }
        Compositor.WriteSnapshot(Snapshot, now);
        LastFrameAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        FramesRendered++;
        bool wake = Snapshot.TakeWakeRequest();
        if (Compositor.ScrollVersion != _lastScrollVersion || wake)
        {
            _lastScrollVersion = Compositor.ScrollVersion;
            NotifyPresentation();
        }
    }

    private void NotifyPresentation()
    {
        if (_presentationPending) return;
        _presentationPending = true;
        Ui.PostEvent(new PlatformEvent { Kind = PlatformEventKind.PresentationChanged });
    }

    // Input --------------------------------------------------------------------------------------

    public void PointerMove(float x, float y)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
        Pump();
    }

    /// <summary>Moves to (x, y), presses and releases the left button, and pumps.</summary>
    public void Click(float x, float y, KeyModifiers modifiers = KeyModifiers.None, byte clicks = 1)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x, Y = y, Clicks = clicks, Modifiers = modifiers });
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = x, Y = y, Clicks = clicks, Modifiers = modifiers });
        Pump();
    }

    /// <summary>Moves to (x, y) and presses and releases the right button (a context menu), and pumps.</summary>
    public void ContextClick(float x, float y)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Right, X = x, Y = y, Clicks = 1 });
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Right, X = x, Y = y, Clicks = 1 });
        Pump();
    }

    /// <summary>Right-clicks the middle of the element with this name, and settles.</summary>
    public void ContextClick(string name, Role role = Role.None)
    {
        SemanticNode n = Find(name, role);
        ContextClick(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);
        Settle();
    }

    /// <summary>Presses the left button at (x, y) (after moving there), and pumps.</summary>
    public void PointerDown(float x, float y)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y });
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
        Pump();
    }

    /// <summary>Releases the left button at (x, y), and pumps.</summary>
    public void PointerUp(float x, float y)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
        Pump();
    }

    /// <summary>
    /// Drags with the left button from (x0, y0) to (x1, y1): a press, <paramref name="steps"/> moves a frame apart
    /// (pumping after each, as a person's drag arrives), and the release unless <paramref name="release"/> is false.
    /// </summary>
    public void DragTo(float x0, float y0, float x1, float y1, int steps = 8, bool release = true)
    {
        PointerDown(x0, y0);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            Clock.Set(Now + 1.0 / 60);
            Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x0 + (x1 - x0) * t, Y = y0 + (y1 - y0) * t });
            Pump();
        }
        if (release) PointerUp(x1, y1);
    }

    /// <summary>Drags the element named <paramref name="from"/> onto the middle of <paramref name="to"/>, and settles.</summary>
    public void Drag(string from, string to)
    {
        SemanticNode a = Find(from), b = Find(to);
        DragTo(a.Bounds.X + a.Bounds.Width / 2, a.Bounds.Y + a.Bounds.Height / 2, b.Bounds.X + b.Bounds.Width / 2, b.Bounds.Y + b.Bounds.Height / 2);
        Settle();
    }

    /// <summary>Files dragged in from another app and dropped at (x, y): the drop events SDL sends, then pumps.</summary>
    public void DropFiles(float x, float y, params string[] paths)
    {
        BeginExternalDrop(x, y);
        foreach (string path in paths) PostDropItem(PlatformEventKind.DropFile, path);
        Post(new PlatformEvent { Kind = PlatformEventKind.DropComplete, X = x, Y = y });
        Pump();
    }

    /// <summary>Text dragged in from another app and dropped at (x, y), then pumps.</summary>
    public void DropText(float x, float y, string text)
    {
        BeginExternalDrop(x, y);
        PostDropItem(PlatformEventKind.DropText, text);
        Post(new PlatformEvent { Kind = PlatformEventKind.DropComplete, X = x, Y = y });
        Pump();
    }

    /// <summary>The start of a drag from another app, moved over (x, y) (no drop yet): pumps after each step.</summary>
    public void BeginExternalDrop(float x, float y)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.DropBegin });
        Pump();
        Post(new PlatformEvent { Kind = PlatformEventKind.DropPosition, X = x, Y = y });
        Pump();
    }

    private void PostDropItem(PlatformEventKind kind, string item)
    {
        ReadOnlySpan<char> rest = item;
        do
        {
            var ev = new PlatformEvent { Kind = kind };
            rest = rest[ev.SetText(rest)..];
            ev.Continued = rest.Length > 0;
            Post(ev);
        } while (rest.Length > 0);
    }

    /// <summary>A wheel or trackpad scroll at (x, y) by (dx, dy) logical px; positive dy scrolls down (content moves up).</summary>
    public void Wheel(float x, float y, float dx, float dy)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.Wheel, X = x, Y = y, DeltaX = dx, DeltaY = dy });
        Pump();
    }

    public void Key(int key, KeyModifiers modifiers = KeyModifiers.None)
    {
        Post(new PlatformEvent { Kind = PlatformEventKind.KeyDown, Key = key, Modifiers = modifiers });
        Post(new PlatformEvent { Kind = PlatformEventKind.KeyUp, Key = key, Modifiers = modifiers });
        Pump();
    }

    /// <summary>Types text as committed text input (as a keyboard without an IME delivers it).</summary>
    public void Type(ReadOnlySpan<char> text)
    {
        while (text.Length > 0)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
            int n = ev.SetText(text);
            if (n <= 0) break;
            Post(ev);
            text = text[n..];
        }
        Pump();
    }

    // Semantics and scripted input by name -------------------------------------------------------

    private ISemanticTree Tree => _app.SemanticTree ?? throw new InvalidOperationException("The app has no semantic tree (not a UiApp).");

    /// <summary>The app's semantic tree as it is now presented (see <see cref="Semantics"/>).</summary>
    public IReadOnlyList<SemanticNode> Semantics() => Tree.GetSemantics();

    /// <summary>The semantic tree as indented text, one element per line.</summary>
    public string Dump() => UI.Semantics.Dump(Tree.GetSemantics());

    /// <summary>The one element with this name (and role); throws with the dump if none or several match.</summary>
    public SemanticNode Find(string name, Role role = Role.None) => UI.Semantics.Find(Tree.GetSemantics(), name, role);

    /// <summary>The element with keyboard focus, or null.</summary>
    public SemanticNode? Focused
    {
        get
        {
            int id = Tree.FocusedVisualId;
            foreach (SemanticNode n in Tree.GetSemantics())
                if (n.VisualId == id) return n;
            return null;
        }
    }

    /// <summary>Clicks the middle of the visible part of the element with this name (and role).</summary>
    public SemanticNode Click(string name, Role role = Role.None)
    {
        SemanticNode n = Find(name, role);
        if (!n.Is(SemanticState.Visible))
            throw new InvalidOperationException($"Can't click {n.Role} \"{name}\": it isn't visible.\nSemantic tree:\n{Dump()}");
        Click(n.Bounds.X + n.Bounds.Width / 2, n.Bounds.Y + n.Bounds.Height / 2);
        return n;
    }

    /// <summary>Presses Tab (as a user would) until the element with this name (and role) has focus.</summary>
    public SemanticNode Focus(string name, Role role = Role.None)
    {
        SemanticNode target = Find(name, role);
        if (!target.Is(SemanticState.Focusable))
            throw new InvalidOperationException($"{target.Role} \"{name}\" can't take focus.");
        for (int i = 0; i <= Semantics().Count; i++)
        {
            if (Tree.FocusedVisualId == target.VisualId) return target;
            Key(Keys.Tab);
        }
        throw new InvalidOperationException($"Tab never reached {target.Role} \"{name}\".\nSemantic tree:\n{Dump()}");
    }

    /// <summary>Focuses the text field with this name, selects all its text and types <paramref name="text"/> over it.</summary>
    public void TypeInto(string name, string text)
    {
        Focus(name, Role.TextField);
        Key('a', KeyModifiers.Ctrl);
        Type(text);
    }

    public void Dispose()
    {
        AccessibilityBridge?.Dispose();
        _renderer?.Dispose();
        _rasterizer?.Dispose();
        _shaper?.Dispose();
        _queue.Dispose();
    }
}
