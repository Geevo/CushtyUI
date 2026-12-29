using CushtyUI.Platform;

namespace CushtyUI.Web;

/// <summary>What a page of the browser tells an app's host: a frame is due, and each thing done to the page.</summary>
internal interface IWebHost : IDisposable
{
    void OnFrame(double nowSeconds);

    void OnResize(float logicalWidth, float logicalHeight, float scale);

    void OnPointerMove(float x, float y);

    void OnPointerDown(float x, float y, int button, int clicks, KeyModifiers modifiers);

    void OnPointerUp(float x, float y, int button, KeyModifiers modifiers);

    void OnPointerLeave();

    void OnWheel(float x, float y, float dx, float dy, KeyModifiers modifiers);

    void OnKeyDown(int key, KeyModifiers modifiers, bool repeat);

    void OnKeyUp(int key, KeyModifiers modifiers);

    void OnTextInput(string text);

    void OnTextEditing(string text, int caret);

    void OnPaste(string text);

    void OnWindowFocus(bool focused);

    void OnSystemThemeChanged(bool darkMode);

    void OnSemanticAction(int action, int visualId, double number, int start, int end, string? text);
}

/// <summary>
/// The app a web page shows, from being registered to each thing the page tells it. A provider (BrowserWasmHost,
/// NetWasmHost) exports a function for each of these to the page's script, in the way its tools do, and passes it on
/// here. Before the app has started there is nobody to tell, and nothing happens.
/// </summary>
public sealed class WebEntry
{
    internal static PointerButton Button(int button) => button switch
    {
        0 => PointerButton.Left,
        1 => PointerButton.Middle,
        2 => PointerButton.Right,
        3 => PointerButton.Back,
        4 => PointerButton.Forward,
        _ => PointerButton.None,
    };

    internal static PlatformEvent Press(float x, float y, int button, int clicks, KeyModifiers modifiers) => new()
    {
        Kind = PlatformEventKind.PointerDown,
        X = x,
        Y = y,
        Button = Button(button),
        Clicks = (byte)Math.Clamp(clicks, 1, 255),
        Modifiers = modifiers,
    };

    private Func<IWebBridge, float, float, float, bool, IWebHost>? _open;
    private IWebHost? _host;

    /// <summary>The app to show, once the page calls <see cref="Start"/>.</summary>
    public void Register(AppBase app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _open = (bridge, width, height, scale, dark) => new WebAppHost(app, bridge, width, height, scale, dark);
    }

    /// <inheritdoc cref="Register(AppBase)"/>
    public void Register<TMsg>(IWebApp<TMsg> app) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(app);
        _open = (bridge, width, height, scale, _) => new WebHost<TMsg>(app, bridge, width, height, scale);
    }

    /// <summary>Opens the registered app in the page, closing one already open.</summary>
    public void Start(IWebBridge bridge, float logicalWidth, float logicalHeight, float scale, bool darkMode)
    {
        _host?.Dispose();
        _host = _open?.Invoke(bridge, logicalWidth, logicalHeight, scale, darkMode);
    }

    public void OnFrame(double nowSeconds) => _host?.OnFrame(nowSeconds);

    public void OnResize(float width, float height, float scale) => _host?.OnResize(width, height, scale);

    public void OnPointerMove(float x, float y) => _host?.OnPointerMove(x, y);

    public void OnPointerDown(float x, float y, int button, int clicks, int modifiers) =>
        _host?.OnPointerDown(x, y, button, clicks, (KeyModifiers)modifiers);

    public void OnPointerUp(float x, float y, int button, int modifiers) =>
        _host?.OnPointerUp(x, y, button, (KeyModifiers)modifiers);

    public void OnPointerLeave() => _host?.OnPointerLeave();

    public void OnWheel(float x, float y, float dx, float dy, int modifiers) =>
        _host?.OnWheel(x, y, dx, dy, (KeyModifiers)modifiers);

    public void OnKeyDown(int key, int modifiers, bool repeat) =>
        _host?.OnKeyDown(key, (KeyModifiers)modifiers, repeat);

    public void OnKeyUp(int key, int modifiers) => _host?.OnKeyUp(key, (KeyModifiers)modifiers);

    public void OnTextInput(string text) => _host?.OnTextInput(text);

    public void OnTextEditing(string text, int caret) => _host?.OnTextEditing(text, caret);

    public void OnPaste(string text) => _host?.OnPaste(text);

    public void OnWindowFocus(bool focused) => _host?.OnWindowFocus(focused);

    public void OnSystemThemeChanged(bool darkMode) => _host?.OnSystemThemeChanged(darkMode);

    /// <summary>
    /// A mirrored element's DOM was asked to do something (focus, click, a value set): see
    /// <see cref="WebAppHost.OnSemanticAction"/>.
    /// </summary>
    public void OnSemanticAction(int action, int visualId, double number, int start, int end, string text) =>
        _host?.OnSemanticAction(action, visualId, number, start, end, text);
}
