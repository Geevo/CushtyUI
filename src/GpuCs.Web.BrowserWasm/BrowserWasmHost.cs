using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using GpuCs.Desktop;
using GpuCs.Platform;

namespace GpuCs.Web.BrowserWasm;

/// <summary>
/// Static <c>[JSExport]</c> entry points for the .NET 10 <c>browser-wasm</c> provider. Apps register either a
/// standard <see cref="DesktopApp"/> / <see cref="UiApp"/> (such as <c>GalleryApp</c>) or an
/// <see cref="IWebApp{TMsg}"/> via <see cref="Register"/> and <c>browserwasm-bridge.mjs</c> drives
/// <see cref="Start"/>, <see cref="OnFrame"/>, and DOM input callbacks.
/// </summary>
[SupportedOSPlatform("browser")]
public static partial class BrowserWasmHost
{
    private static Func<IWebBridge, float, float, float, IDisposable>? s_factory;
    private static Action<double>? s_onFrame;
    private static Action<float, float, float>? s_onResize;
    private static Action<float, float>? s_onPointerMove;
    private static Action<float, float, int, int, int>? s_onPointerDown;
    private static Action<float, float, int, int>? s_onPointerUp;
    private static Action<float, float, float, float, int>? s_onWheel;
    private static Action<int, int, bool>? s_onKeyDown;
    private static Action<int, int>? s_onKeyUp;
    private static Action<string>? s_onTextInput;
    private static IDisposable? s_activeHost;

    public static void Register(DesktopApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        s_factory = (bridge, w, h, dpr) =>
        {
            var host = new WebAppHost(app, bridge, w, h, dpr);
            s_onFrame = host.OnFrame;
            s_onResize = host.OnResize;
            s_onPointerMove = host.OnPointerMove;
            s_onPointerDown = (x, y, b, c, m) => host.OnPointerDown(x, y, b, c, (KeyModifiers)m);
            s_onPointerUp = (x, y, b, m) => host.OnPointerUp(x, y, b, (KeyModifiers)m);
            s_onWheel = (x, y, dx, dy, m) => host.OnWheel(x, y, dx, dy, (KeyModifiers)m);
            s_onKeyDown = (k, m, r) => host.OnKeyDown(k, (KeyModifiers)m, r);
            s_onKeyUp = (k, m) => host.OnKeyUp(k, (KeyModifiers)m);
            s_onTextInput = host.OnTextInput;
            return host;
        };
    }

    public static void Register<TMsg>(IWebApp<TMsg> app) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(app);
        s_factory = (bridge, w, h, dpr) =>
        {
            var host = new WebHost<TMsg>(app, bridge, w, h, dpr);
            s_onFrame = host.OnFrame;
            s_onResize = host.OnResize;
            s_onPointerMove = host.OnPointerMove;
            s_onPointerDown = (x, y, b, c, m) => host.OnPointerDown(x, y, b, c, (KeyModifiers)m);
            s_onPointerUp = (x, y, b, m) => host.OnPointerUp(x, y, b, (KeyModifiers)m);
            s_onWheel = (x, y, dx, dy, m) => host.OnWheel(x, y, dx, dy, (KeyModifiers)m);
            s_onKeyDown = (k, m, r) => host.OnKeyDown(k, (KeyModifiers)m, r);
            s_onKeyUp = null;
            s_onTextInput = host.OnTextInput;
            return host;
        };
    }

    [JSExport]
    public static void Start(float logicalWidth, float logicalHeight, float dpr)
    {
        s_activeHost?.Dispose();
        if (s_factory != null)
        {
            s_activeHost = s_factory(new BrowserWasmBridge(), logicalWidth, logicalHeight, dpr);
        }
    }

    [JSExport]
    public static void OnFrame(double nowSeconds) => s_onFrame?.Invoke(nowSeconds);

    [JSExport]
    public static void OnResize(float width, float height, float dpr) => s_onResize?.Invoke(width, height, dpr);

    [JSExport]
    public static void OnPointerMove(float x, float y) => s_onPointerMove?.Invoke(x, y);

    [JSExport]
    public static void OnPointerDown(float x, float y, int button, int clicks, int modifiers) =>
        s_onPointerDown?.Invoke(x, y, button, clicks, modifiers);

    [JSExport]
    public static void OnPointerUp(float x, float y, int button, int modifiers) =>
        s_onPointerUp?.Invoke(x, y, button, modifiers);

    [JSExport]
    public static void OnWheel(float x, float y, float dx, float dy, int modifiers) =>
        s_onWheel?.Invoke(x, y, dx, dy, modifiers);

    [JSExport]
    public static void OnKeyDown(int key, int modifiers, bool repeat) => s_onKeyDown?.Invoke(key, modifiers, repeat);

    [JSExport]
    public static void OnKeyUp(int key, int modifiers) => s_onKeyUp?.Invoke(key, modifiers);

    [JSExport]
    public static void OnTextInput(string text) => s_onTextInput?.Invoke(text);
}
