using System.Runtime.InteropServices.JavaScript;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Web.NetWasm;

/// <summary>
/// Static <c>[JSExport]</c> entry points for the <c>NetWasm.Sdk</c> provider. Mirrors
/// <c>GpuCs.Web.BrowserWasm.BrowserWasmHost</c> so apps swap providers by changing only the project reference.
/// </summary>
public static class NetWasmHost
{
    private static Func<IWebBridge, float, float, float, bool, IDisposable>? s_factory;
    private static Action<double>? s_onFrame;
    private static Action<float, float, float>? s_onResize;
    private static Action<float, float>? s_onPointerMove;
    private static Action<float, float, int, int, int>? s_onPointerDown;
    private static Action<float, float, int, int>? s_onPointerUp;
    private static Action? s_onPointerLeave;
    private static Action<float, float, float, float, int>? s_onWheel;
    private static Action<int, int, bool>? s_onKeyDown;
    private static Action<int, int>? s_onKeyUp;
    private static Action<string>? s_onTextInput;
    private static Action<string, int>? s_onTextEditing;
    private static Action<string>? s_onPaste;
    private static Action<bool>? s_onWindowFocus;
    private static Action<bool>? s_onSystemThemeChanged;
    private static WebAppHost? s_appHost;
    private static IDisposable? s_activeHost;

    public static void Register(AppBase app)
    {
        ArgumentNullException.ThrowIfNull(app);
        s_factory = (bridge, width, height, dpr, dark) =>
        {
            var host = new WebAppHost(app, bridge, width, height, dpr, dark);
            s_onFrame = host.OnFrame;
            s_onResize = host.OnResize;
            s_onPointerMove = host.OnPointerMove;
            s_onPointerDown = (x, y, button, clicks, mods) =>
                host.OnPointerDown(x, y, button, clicks, (KeyModifiers)mods);
            s_onPointerUp = (x, y, button, mods) => host.OnPointerUp(x, y, button, (KeyModifiers)mods);
            s_onPointerLeave = host.OnPointerLeave;
            s_onWheel = (x, y, dx, dy, mods) => host.OnWheel(x, y, dx, dy, (KeyModifiers)mods);
            s_onKeyDown = (key, mods, repeat) => host.OnKeyDown(key, (KeyModifiers)mods, repeat);
            s_onKeyUp = (key, mods) => host.OnKeyUp(key, (KeyModifiers)mods);
            s_onTextInput = host.OnTextInput;
            s_onTextEditing = host.OnTextEditing;
            s_onPaste = host.OnPaste;
            s_onWindowFocus = host.OnWindowFocus;
            s_onSystemThemeChanged = host.OnSystemThemeChanged;
            s_appHost = host;
            return host;
        };
    }

    public static void Register<TMsg>(IWebApp<TMsg> app) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(app);
        s_factory = (bridge, width, height, dpr, _) =>
        {
            var host = new WebHost<TMsg>(app, bridge, width, height, dpr);
            s_onFrame = host.OnFrame;
            s_onResize = host.OnResize;
            s_onPointerMove = host.OnPointerMove;
            s_onPointerDown = (x, y, button, clicks, mods) =>
                host.OnPointerDown(x, y, button, clicks, (KeyModifiers)mods);
            s_onPointerUp = (x, y, button, mods) => host.OnPointerUp(x, y, button, (KeyModifiers)mods);
            s_onPointerLeave = null;
            s_onWheel = (x, y, dx, dy, mods) => host.OnWheel(x, y, dx, dy, (KeyModifiers)mods);
            s_onKeyDown = (key, mods, repeat) => host.OnKeyDown(key, (KeyModifiers)mods, repeat);
            s_onKeyUp = null;
            s_onTextInput = host.OnTextInput;
            s_onTextEditing = null;
            s_onPaste = null;
            s_onWindowFocus = null;
            s_onSystemThemeChanged = null;
            s_appHost = null;
            return host;
        };
    }

    [JSExport("start")]
    public static void Start(float logicalWidth, float logicalHeight, float dpr, bool darkMode)
    {
        s_activeHost?.Dispose();
        if (s_factory != null)
        {
            s_activeHost = s_factory(new NetWasmBridge(), logicalWidth, logicalHeight, dpr, darkMode);
        }
    }

    [JSExport("onFrame")]
    public static void OnFrame(double nowSeconds) => s_onFrame?.Invoke(nowSeconds);

    [JSExport("onResize")]
    public static void OnResize(float width, float height, float dpr) => s_onResize?.Invoke(width, height, dpr);

    [JSExport("onPointerMove")]
    public static void OnPointerMove(float x, float y) => s_onPointerMove?.Invoke(x, y);

    [JSExport("onPointerDown")]
    public static void OnPointerDown(float x, float y, int button, int clicks, int modifiers) =>
        s_onPointerDown?.Invoke(x, y, button, clicks, modifiers);

    [JSExport("onPointerUp")]
    public static void OnPointerUp(float x, float y, int button, int modifiers) =>
        s_onPointerUp?.Invoke(x, y, button, modifiers);

    [JSExport("onPointerLeave")]
    public static void OnPointerLeave() => s_onPointerLeave?.Invoke();

    [JSExport("onWheel")]
    public static void OnWheel(float x, float y, float dx, float dy, int modifiers) =>
        s_onWheel?.Invoke(x, y, dx, dy, modifiers);

    [JSExport("onKeyDown")]
    public static void OnKeyDown(int key, int modifiers, bool repeat) => s_onKeyDown?.Invoke(key, modifiers, repeat);

    [JSExport("onKeyUp")]
    public static void OnKeyUp(int key, int modifiers) => s_onKeyUp?.Invoke(key, modifiers);

    [JSExport("onTextInput")]
    public static void OnTextInput(string text) => s_onTextInput?.Invoke(text);

    [JSExport("onTextEditing")]
    public static void OnTextEditing(string text, int caret) => s_onTextEditing?.Invoke(text, caret);

    [JSExport("onPaste")]
    public static void OnPaste(string text) => s_onPaste?.Invoke(text);

    [JSExport("onWindowFocus")]
    public static void OnWindowFocus(bool focused) => s_onWindowFocus?.Invoke(focused);

    [JSExport("onSystemThemeChanged")]
    public static void OnSystemThemeChanged(bool darkMode) => s_onSystemThemeChanged?.Invoke(darkMode);

    /// <summary>
    /// A mirrored element's DOM was asked to do something (focus, click, a value set): see
    /// <see cref="WebAppHost.OnSemanticAction"/>.
    /// </summary>
    [JSExport("onSemanticAction")]
    public static void OnSemanticAction(int action, int visualId, double number, int start, int end, string text) =>
        s_appHost?.OnSemanticAction(action, visualId, number, start, end, text);
}
