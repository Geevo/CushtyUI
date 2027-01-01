using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Text;

namespace CushtyUI.Web;

/// <summary>
/// Application contract hosted by <see cref="WebHost{TMsg}"/>. Uses the same Elm-style <c>Render</c> +
/// <c>Update</c> model as desktop <c>CushtyUI</c> apps, with zero desktop dependencies. A page derived from
/// <c>View&lt;TMsg&gt;</c> has its <c>Render(Ui)</c> already and writes <c>Render()</c> in bare calls, as a
/// desktop page does: <c>sealed class Counter : View&lt;int&gt;, IWebApp&lt;int&gt;</c>.
/// </summary>
public interface IWebApp<TMsg> where TMsg : struct
{
    Theme Theme => Theme.Light;

    void Render(Ui<TMsg> ui);

    void Update(TMsg message);
}

/// <summary>
/// Single-threaded cooperative <c>requestAnimationFrame</c> host for <c>CushtyUI</c> on WebAssembly.
/// Drives <see cref="ElementTree{TMsg}"/>, <see cref="Compositor"/>, <see cref="GlyphCache"/>, and
/// <see cref="WebGpuRenderer"/> through any <see cref="IWebBridge"/> provider. Idle frames schedule zero
/// <c>rAF</c> callbacks.
/// </summary>
public sealed class WebHost<TMsg> : IWebHost where TMsg : struct
{
    private sealed class DirectSink(Compositor compositor) : ICompositorSink
    {
        public void Send(in CompositorCommand command) => compositor.Apply(in command);

        public void SendGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs) => compositor.AddGlyphs(visual, glyphs);
    }

    private readonly IWebApp<TMsg> _app;
    private readonly IWebBridge _bridge;
    private readonly WebTextEngine _textEngine;
    private readonly GlyphCache _glyphs;
    private readonly Compositor _compositor;
    private readonly ElementTree<TMsg> _tree;
    private readonly Ui<TMsg> _ui;
    private readonly Scene.Scene _scene = new();
    private readonly PresentationSnapshot _snapshot = new();
    private readonly WebGpuRenderer _renderer;

    private float _logicalWidth;
    private float _logicalHeight;
    private float _scale;
    private bool _dirty = true;
    private bool _snapNextLayout = true;
    private bool _animating;
    private bool _rafScheduled;
    private bool _closed;
    private int _imageCompletions;
    private float _pointerX;
    private float _pointerY;

    public WebHost(
        IWebApp<TMsg> app,
        IWebBridge bridge,
        float logicalWidth,
        float logicalHeight,
        float scale = 1f)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(bridge);

        _app = app;
        _bridge = bridge;
        _logicalWidth = MathF.Max(1f, logicalWidth);
        _logicalHeight = MathF.Max(1f, logicalHeight);
        _scale = MathF.Max(0.5f, scale);

        _textEngine = new WebTextEngine(_bridge);
        _glyphs = new GlyphCache(_textEngine, initialSize: 512, maxSize: 2048);
        int pixelW = (int)MathF.Round(_logicalWidth * _scale);
        int pixelH = (int)MathF.Round(_logicalHeight * _scale);
        _compositor = new Compositor(_glyphs);
        _compositor.Apply(CompositorCommand.Viewport(pixelW, pixelH, _scale, _bridge.NowSeconds()));
        _tree = new ElementTree<TMsg>(new DirectSink(_compositor))
        {
            Shaper = _textEngine,
            Snapshot = _snapshot,
        };
        _ui = new Ui<TMsg> { Windows = _tree };
        _renderer = new WebGpuRenderer(_bridge, pixelW, pixelH);
        ImageSource.InstallDefaultDecoder();
        ImageSource.Loaded += ScheduleFrame;

        ScheduleFrame();
    }

    public int FramesRendered { get; private set; }
    public bool IsAnimating => _animating;
    public bool IsFrameScheduled => _rafScheduled;
    internal WebGpuRenderer Renderer => _renderer;

    /// <summary>Runs one <c>requestAnimationFrame</c> tick. Schedules another only if springs remain active.</summary>
    public void OnFrame(double nowSeconds)
    {
        _rafScheduled = false;

        int completions = ImageSource.Completions;
        if (_dirty || (_imageCompletions != completions && _tree.ImagesChanged))
        {
            RenderApp(nowSeconds, animate: !_snapNextLayout);
            _dirty = false;
            _snapNextLayout = false;
        }

        _imageCompletions = completions;
        _animating = _compositor.Tick(nowSeconds) || _compositor.IsLooping;
        _compositor.WriteSnapshot(_snapshot, nowSeconds);
        _compositor.BuildScene(_scene, nowSeconds);

        FrameStatus status = _renderer.BeginFrame();
        if (status == FrameStatus.SurfaceReconfigured)
        {
            _renderer.BeginFrame();
        }

        if (status != FrameStatus.DeviceLost)
        {
            ColorF clear = ResolvedTheme.Background;
            _renderer.EndFrame(_scene, clear, _scale, _glyphs, _compositor.Images);
            FramesRendered++;
        }

        if (_dirty || _animating)
        {
            ScheduleFrame();
        }
    }

    public void OnResize(float logicalWidth, float logicalHeight, float scale)
    {
        _logicalWidth = MathF.Max(1f, logicalWidth);
        _logicalHeight = MathF.Max(1f, logicalHeight);
        _scale = MathF.Max(0.5f, scale);
        int pixelW = (int)MathF.Round(_logicalWidth * _scale);
        int pixelH = (int)MathF.Round(_logicalHeight * _scale);
        _compositor.Apply(CompositorCommand.Viewport(pixelW, pixelH, _scale, _bridge.NowSeconds()));
        _renderer.Resize(pixelW, pixelH);
        _dirty = true;
        _snapNextLayout = true;
        ScheduleFrame();
    }

    public void OnPointerMove(float x, float y)
    {
        _pointerX = x;
        _pointerY = y;
        double now = _bridge.NowSeconds();
        int hit = _snapshot.HitTest(x, y);

        if (_tree.ElementPointerMove(x, y, out bool deliver, out TMsg dragMsg))
        {
            if (deliver)
            {
                Dispatch(dragMsg);
            }

            ScheduleFrame();
            return;
        }

        _tree.ElementHover(hit, x, y);
        DrainTreeMessages();
        if (_tree.PointerMove(hit, now))
        {
            ScheduleFrame();
        }
    }

    public void OnPointerDown(float x, float y, int button, int clicks, KeyModifiers modifiers)
    {
        _pointerX = x;
        _pointerY = y;
        double now = _bridge.NowSeconds();
        int hit = _snapshot.HitTest(x, y);

        if (_tree.DraggingElement || _tree.PressedVisualId >= 0)
        {
            return;
        }

        PlatformEvent press = WebEntry.Press(x, y, button, clicks, modifiers);
        if (_tree.ElementPointerDown(hit, in press, now, out bool deliver, out TMsg dragMsg))
        {
            if (deliver)
            {
                Dispatch(dragMsg);
            }

            ScheduleFrame();
        }
        else if (press.Button == PointerButton.Left && _tree.PointerDown(hit, now))
        {
            ScheduleFrame();
        }
    }

    public void OnPointerUp(float x, float y, int button, KeyModifiers modifiers)
    {
        _pointerX = x;
        _pointerY = y;
        double now = _bridge.NowSeconds();
        int hit = _snapshot.HitTest(x, y);

        if (_tree.DraggingElement)
        {
            if (_tree.DragButton == WebEntry.Button(button)
                && _tree.ElementPointerUp(x, y, cancelled: false, out bool deliver, out TMsg dragMsg))
            {
                if (deliver)
                {
                    Dispatch(dragMsg);
                }

                ScheduleFrame();
            }
        }
        else if (button == 0)
        {
            if (_tree.PointerUp(hit, now, out TMsg clickMsg))
            {
                Dispatch(clickMsg);
            }

            ScheduleFrame();
        }
    }

    public void OnWheel(float x, float y, float dx, float dy, KeyModifiers modifiers)
    {
        double now = _bridge.NowSeconds();
        int hit = _snapshot.HitTest(x, y);

        if (_tree.ElementWheel(hit, x, y, dx, dy, modifiers, now, out bool deliver, out TMsg wheelMsg))
        {
            if (deliver)
            {
                Dispatch(wheelMsg);
            }

            ScheduleFrame();
            return;
        }

        if (_tree.Wheel(hit, dx, dy, now))
        {
            ScheduleFrame();
        }
    }

    public void OnKeyDown(int key, KeyModifiers modifiers, bool repeat)
    {
        double now = _bridge.NowSeconds();
        if (_tree.FieldKey(key, modifiers, now))
        {
            DrainTreeMessages();
            ScheduleFrame();
            return;
        }

        if (key == Keys.Tab)
        {
            _tree.FocusNext((modifiers & KeyModifiers.Shift) != 0, now);
            ScheduleFrame();
            return;
        }

        if ((key == Keys.Enter || key == Keys.Space) && !repeat
            && _tree.TryActivateFocused(out TMsg activated, key))
        {
            if (_tree.ClickSends)
            {
                Dispatch(activated);
            }

            DrainTreeMessages();
            ScheduleFrame();
            return;
        }

        if (_tree.ScrollKey(key, _snapshot.HitTest(_pointerX, _pointerY), now))
        {
            ScheduleFrame();
        }
    }

    public void OnTextInput(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_tree.TryFocusedText(text, out TMsg textMsg))
        {
            Dispatch(textMsg);
            ScheduleFrame();
        }
    }

    public void Invalidate()
    {
        _dirty = true;
        ScheduleFrame();
    }

    public void Dispose()
    {
        _closed = true;
        ImageSource.Loaded -= ScheduleFrame;
        _renderer.Dispose();
    }

    // What an app of this kind, with no window or theme of its own, has no use for.
    void IWebHost.OnPointerLeave() { }

    void IWebHost.OnKeyUp(int key, KeyModifiers modifiers) { }

    void IWebHost.OnTextEditing(string text, int caret) { }

    void IWebHost.OnPaste(string text) { }

    void IWebHost.OnWindowFocus(bool focused) { }

    void IWebHost.OnSystemThemeChanged(bool darkMode) { }

    void IWebHost.OnSemanticAction(int action, int visualId, double number, int start, int end, string? text) { }

    // The app's theme as drawn: one that follows the system is Dark here, the browser's preference not yet asked.
    private Theme ResolvedTheme => _app.Theme.Resolve(SystemTheme.Unknown);

    private void RenderApp(double now, bool animate)
    {
        _ui.Theme = ResolvedTheme;
        _ui.Now = now;
        _ui.Reset(_logicalWidth, _logicalHeight);
        _app.Render(_ui);
        _tree.Update(_ui, now, animate);
        DrainTreeMessages();
    }

    private void Dispatch(TMsg message)
    {
        _app.Update(message);
        _dirty = true;
        ScheduleFrame();
    }

    private void DrainTreeMessages()
    {
        while (_tree.TryTakeMessage(out TMsg queued))
        {
            _app.Update(queued);
            _dirty = true;
        }
    }

    private void ScheduleFrame()
    {
        if (!_closed && !_rafScheduled)
        {
            _rafScheduled = true;
            _bridge.RequestAnimationFrame();
        }
    }
}
