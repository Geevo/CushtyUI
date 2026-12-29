using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Text;

namespace CushtyUI.Web;

/// <summary>
/// Single-threaded cooperative <c>requestAnimationFrame</c> host that runs any standard <see cref="AppBase"/> /
/// <see cref="UiApp"/> (such as the full 24-page Gallery) unmodified on WebAssembly + WebGPU through any
/// <see cref="IWebBridge"/> provider. Idle = 0 <c>rAF</c> ticks.
/// </summary>
public sealed class WebAppHost : IWebHost
{
    private sealed class WebClock : AnimationClock
    {
        public double Current { get; set; }
        public override double Now => Current;
        public override double FromStopwatchTimestamp(long timestamp) => Current;
    }

    private sealed class WebTextInput(IWebBridge bridge) : ITextInputHost
    {
        private string _clipboard = "";

        public void StartTextInput() => bridge.SetTextInputActive(true);

        public void StopTextInput() => bridge.SetTextInputActive(false);

        public void SetTextInputArea(RectF area, float caretX) =>
            bridge.SetTextInputArea(area.X, area.Y, area.Width, area.Height, caretX);

        public void ReceiveClipboard(string text) => _clipboard = text ?? "";

        public bool SetClipboardText(ReadOnlySpan<char> text)
        {
            _clipboard = text.ToString();
            bridge.SetClipboardText(_clipboard);
            return true; // the browser answers later, if at all
        }

        public bool SetClipboardImage(RgbaImage picture)
        {
            _clipboard = "";
            bridge.SetClipboardImage(Png.Encode(picture));
            return true;
        }

        public int GetClipboardText(ref char[] buffer)
        {
            if (_clipboard.Length == 0)
            {
                return 0;
            }

            if (buffer.Length < _clipboard.Length)
            {
                buffer = new char[_clipboard.Length];
            }

            _clipboard.CopyTo(0, buffer, 0, _clipboard.Length);
            return _clipboard.Length;
        }

        public void SetCursor(PointerCursor cursor) => bridge.SetCursor(cursor);
    }

    private readonly AppBase _app;
    private readonly IWebBridge _bridge;
    private readonly WebClock _clock = new();
    private readonly CommandQueue _queue = new(16384, growable: true);
    private readonly PresentationSnapshot _snapshot = new();
    private readonly WebTextEngine _textEngine;
    private readonly GlyphCache _glyphs;
    private readonly ImageCache _images = new();
    private readonly Compositor _compositor;
    private readonly Scene.Scene _scene = new();
    private readonly WebTextInput _textInput;
    private readonly UiContext _ui;
    private readonly WebGpuRenderer _renderer;
    private WebSemantics? _semantics;

    private bool _started;
    private bool _animating;
    private bool _rafScheduled;
    private bool _closed;

    // Work that finished with no input waits for the next frame. True at first, for what came before the app started.
    private volatile bool _woken = true;

    private int _lastScrollVersion;
    private int _languageVersion = -1;

    public WebAppHost(
        AppBase app,
        IWebBridge bridge,
        float logicalWidth,
        float logicalHeight,
        float scale = 1f,
        bool darkMode = true)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(bridge);

        _app = app;
        _bridge = bridge;
        _clock.Current = _bridge.NowSeconds();

        // The browser's first language, as a desktop host takes the system's: a page setting Language wins.
        string first = _bridge.PreferredLanguages().Split(',')[0].Trim();
        if (first.Length > 0)
        {
            AppLanguage.Set(first);
        }

        float width = MathF.Max(1f, logicalWidth);
        float height = MathF.Max(1f, logicalHeight);
        float dpr = MathF.Max(0.5f, scale);
        int pixelW = (int)MathF.Round(width * dpr);
        int pixelH = (int)MathF.Round(height * dpr);

        _textEngine = new WebTextEngine(_bridge);
        _glyphs = new GlyphCache(_textEngine, initialSize: 512, maxSize: 4096);
        _compositor = new Compositor(_glyphs, _images);
        _compositor.Apply(CompositorCommand.Viewport(pixelW, pixelH, dpr, _clock.Current));

        _textInput = new WebTextInput(_bridge);
        // The page's canvas is the window: it reads as one, normal and active, and a request of it does nothing.
        var window = new AppWindow(app, new WindowOptions { Width = (int)width, Height = (int)height }, null, null)
        {
            IsOpen = true,
            IsActive = true,
        };
        _ui = new UiContext(_queue, _snapshot, _clock)
        {
            Window = window,
            Width = width,
            Height = height,
            Scale = dpr,
            Shaper = _textEngine,
            TextInput = _textInput,
            SystemTheme = darkMode ? SystemTheme.Dark : SystemTheme.Light,
            ThreadWake = Wake,
        };
        window.Ui = _ui;
        ImageSource.InstallDefaultDecoder(); // unless the app chose its own before opening
        ImageSource.Loaded += Wake;

        _renderer = new WebGpuRenderer(_bridge, pixelW, pixelH);
        ScheduleFrame();
    }

    public int FramesRendered { get; private set; }
    public bool IsFrameScheduled => _rafScheduled;

    /// <summary>The app's semantic tree as mirrored into the page, or null when the provider doesn't.</summary>
    public WebSemantics? Semantics => _semantics;

    public void OnFrame(double nowSeconds)
    {
        _rafScheduled = false;
        _clock.Current = nowSeconds;

        if (!_started)
        {
            _started = true;
            _app.OnStart(_ui);
            _ui.Commit();

            // The app's tree is there once it has started.
            if (_bridge.MirrorsSemantics && _app.SemanticTree is { } tree && _app.SemanticActions is { } actions)
            {
                _semantics = new WebSemantics(tree, actions, _bridge);
            }
        }
        else if (nowSeconds >= _app.NextTimer(_ui))
        {
            _app.OnTimer(_ui);
            _ui.Commit();
        }

        if (_woken)
        {
            _woken = false;
            _app.OnEventsHandled(_ui);
            _ui.Commit();
        }

        DrainCommands();
        _animating = _compositor.Tick(nowSeconds) || _compositor.IsLooping;
        _compositor.WriteSnapshot(_snapshot, nowSeconds);

        // Deliver PresentationChanged whenever the compositor moved a scroll offset (e.g. Chat scrolling to the latest
        // messages on first load) or the app requested a wake, so virtualised lists immediately populate their window.
        bool woken = _snapshot.TakeWakeRequest() | _snapshot.TakeFrameWake();
        if (_compositor.ScrollVersion != _lastScrollVersion || woken)
        {
            _lastScrollVersion = _compositor.ScrollVersion;
            _snapshot.MarkCaughtUp();
            var presentationEvent = new PlatformEvent { Kind = PlatformEventKind.PresentationChanged };
            WindowEvents.Deliver(_app, _ui, in presentationEvent);
            _app.OnEventsHandled(_ui);
            _ui.Commit();
            DrainCommands();
            _animating = _compositor.Tick(nowSeconds) || _compositor.IsLooping;
            _compositor.WriteSnapshot(_snapshot, nowSeconds);
            if (_compositor.ScrollVersion != _lastScrollVersion)
            {
                _animating = true;
            }
        }

        _compositor.BuildScene(_scene, nowSeconds);
        _semantics?.Publish();
        if (AppLanguage.Version != _languageVersion)
        {
            _languageVersion = AppLanguage.Version;
            _bridge.SetLanguage(AppLanguage.Shown, AppLanguage.IsRightToLeft);
        }

        FrameStatus status = _renderer.BeginFrame();
        if (status == FrameStatus.SurfaceReconfigured)
        {
            _renderer.BeginFrame();
        }

        if (status != FrameStatus.DeviceLost)
        {
            _renderer.EndFrame(_scene, _compositor.Background, _ui.Scale, _glyphs, _images);
            FramesRendered++;
        }

        if (_animating || !double.IsPositiveInfinity(_app.NextTimer(_ui)))
        {
            ScheduleFrame();
        }
    }

    public void OnResize(float logicalWidth, float logicalHeight, float scale)
    {
        _clock.Current = _bridge.NowSeconds();
        float width = MathF.Max(1f, logicalWidth);
        float height = MathF.Max(1f, logicalHeight);
        float dpr = MathF.Max(0.5f, scale);
        int pixelW = (int)MathF.Round(width * dpr);
        int pixelH = (int)MathF.Round(height * dpr);

        _ui.Width = width;
        _ui.Height = height;
        _ui.Scale = dpr;
        _compositor.Apply(CompositorCommand.Viewport(pixelW, pixelH, dpr, _clock.Current));
        _renderer.Resize(pixelW, pixelH);

        if (_started)
        {
            _app.OnResize(_ui);
            _ui.Commit();
            DrainCommands();
            _compositor.WriteSnapshot(_snapshot, _clock.Current);
        }

        ScheduleFrame();
    }

    public void OnPointerMove(float x, float y)
    {
        var ev = new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y };
        DispatchEvent(in ev);
    }

    public void OnPointerDown(float x, float y, int button, int clicks, KeyModifiers modifiers)
    {
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            X = x,
            Y = y,
            Button = button switch
            {
                0 => PointerButton.Left,
                1 => PointerButton.Middle,
                2 => PointerButton.Right,
                _ => PointerButton.Left,
            },
            Clicks = (byte)Math.Clamp(clicks, 1, 255),
            Modifiers = modifiers,
        };
        DispatchEvent(in ev);
    }

    public void OnPointerUp(float x, float y, int button, KeyModifiers modifiers)
    {
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.PointerUp,
            X = x,
            Y = y,
            Button = button switch
            {
                0 => PointerButton.Left,
                1 => PointerButton.Middle,
                2 => PointerButton.Right,
                _ => PointerButton.Left,
            },
            Modifiers = modifiers,
        };
        DispatchEvent(in ev);
    }

    public void OnWheel(float x, float y, float dx, float dy, KeyModifiers modifiers)
    {
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.Wheel,
            X = x,
            Y = y,
            DeltaX = dx,
            DeltaY = dy,
            Modifiers = modifiers,
        };
        DispatchEvent(in ev);
    }

    public void OnKeyDown(int key, KeyModifiers modifiers, bool repeat)
    {
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.KeyDown,
            Key = key,
            Modifiers = modifiers,
            Repeat = repeat,
        };
        DispatchEvent(in ev);
    }

    public void OnKeyUp(int key, KeyModifiers modifiers)
    {
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.KeyUp,
            Key = key,
            Modifiers = modifiers,
        };
        DispatchEvent(in ev);
    }

    public void OnTextInput(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Dictation and an accepted suggestion can come in one piece longer than an event holds.
        ReadOnlySpan<char> rest = text;
        while (!rest.IsEmpty)
        {
            var ev = new PlatformEvent { Kind = PlatformEventKind.TextInput };
            rest = rest[ev.SetText(rest)..];
            DispatchEvent(in ev);
        }
    }

    public void OnTextEditing(string text, int caret)
    {
        var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = caret };
        if (!string.IsNullOrEmpty(text))
        {
            ev.SetText(text);
        }

        DispatchEvent(in ev);
    }

    public void OnPaste(string text)
    {
        _textInput.ReceiveClipboard(text);
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.KeyDown,
            Key = 'v',
            Modifiers = KeyModifiers.Ctrl,
        };
        DispatchEvent(in ev);
    }

    public void OnPointerLeave()
    {
        var ev = new PlatformEvent { Kind = PlatformEventKind.PointerLeave };
        DispatchEvent(in ev);
    }

    public void OnWindowFocus(bool focused)
    {
        var ev = new PlatformEvent
        {
            Kind = focused ? PlatformEventKind.Activated : PlatformEventKind.Deactivated,
        };
        DispatchEvent(in ev);
    }

    public void OnSystemThemeChanged(bool darkMode)
    {
        SystemTheme theme = darkMode ? SystemTheme.Dark : SystemTheme.Light;
        _ui.SystemTheme = theme; // known before the app has started, too
        var ev = new PlatformEvent
        {
            Kind = PlatformEventKind.SystemThemeChanged,
            SystemTheme = theme,
        };
        DispatchEvent(in ev);
    }

    /// <summary>
    /// What the page's mirrored element <paramref name="visualId"/> was asked to do (see <see cref="SemanticAction"/>),
    /// done as the desktop bridges do it, then committed and drawn as input is.
    /// </summary>
    public void OnSemanticAction(int action, int visualId, double number, int start, int end, string? text)
    {
        if (!_started || _semantics == null)
        {
            return;
        }

        _clock.Current = _bridge.NowSeconds();
        _semantics.Act((SemanticAction)action, visualId, number, start, end, text);
        _app.OnEventsHandled(_ui);
        _ui.Commit();
        DrainCommands();
        _compositor.WriteSnapshot(_snapshot, _clock.Current);
        ScheduleFrame();
    }

    public void Dispose()
    {
        _closed = true;
        ImageSource.Loaded -= Wake;
        _renderer.Dispose();
        _queue.Dispose();
    }

    private void DispatchEvent(in PlatformEvent platformEvent)
    {
        if (!_started)
        {
            ScheduleFrame();
            return;
        }

        _clock.Current = _bridge.NowSeconds();
        WindowEvents.Deliver(_app, _ui, in platformEvent);
        _app.OnEventsHandled(_ui);
        _ui.Commit();
        DrainCommands();
        _compositor.WriteSnapshot(_snapshot, _clock.Current);
        ScheduleFrame();
    }

    private void DrainCommands()
    {
        while (_queue.TryDequeue(out CompositorCommand command))
        {
            _compositor.Apply(in command);
        }
    }

    // A posted command, the rest of an awaiting one or a loaded image: the page draws only when it asks for a frame.
    private void Wake()
    {
        if (!_closed)
        {
            _woken = true;
            ScheduleFrame();
        }
    }

    private void ScheduleFrame()
    {
        if (!_rafScheduled)
        {
            _rafScheduled = true;
            _bridge.RequestAnimationFrame();
        }
    }
}
