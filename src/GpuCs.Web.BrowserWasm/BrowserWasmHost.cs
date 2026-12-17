using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using GpuCs.UI;

namespace GpuCs.Web.BrowserWasm;

/// <summary>
/// Static <c>[JSExport]</c> entry points for the .NET 10 <c>browser-wasm</c> provider. Apps register either a
/// standard <see cref="AppBase"/> / <see cref="UiApp"/> (such as <c>GalleryApp</c>) or an
/// <see cref="IWebApp{TMsg}"/> via <see cref="Register"/> and <c>browserwasm-bridge.mjs</c> drives
/// <see cref="Start"/>, <see cref="OnFrame"/>, and DOM input callbacks.
/// </summary>
[SupportedOSPlatform("browser")]
public static partial class BrowserWasmHost
{
    private static readonly WebEntry Entry = new();

    /// <summary>The app the page shows, once its script calls <see cref="Start"/>.</summary>
    public static void Register(AppBase app) => Entry.Register(app);

    /// <inheritdoc cref="Register(AppBase)"/>
    public static void Register<TMsg>(IWebApp<TMsg> app) where TMsg : struct => Entry.Register(app);

    [JSExport]
    public static void Start(float logicalWidth, float logicalHeight, float dpr, bool darkMode) =>
        Entry.Start(new BrowserWasmBridge(), logicalWidth, logicalHeight, dpr, darkMode);

    [JSExport]
    public static void OnFrame(double nowSeconds) => Entry.OnFrame(nowSeconds);

    [JSExport]
    public static void OnResize(float width, float height, float dpr) => Entry.OnResize(width, height, dpr);

    [JSExport]
    public static void OnPointerMove(float x, float y) => Entry.OnPointerMove(x, y);

    [JSExport]
    public static void OnPointerDown(float x, float y, int button, int clicks, int modifiers) =>
        Entry.OnPointerDown(x, y, button, clicks, modifiers);

    [JSExport]
    public static void OnPointerUp(float x, float y, int button, int modifiers) =>
        Entry.OnPointerUp(x, y, button, modifiers);

    [JSExport]
    public static void OnPointerLeave() => Entry.OnPointerLeave();

    [JSExport]
    public static void OnWheel(float x, float y, float dx, float dy, int modifiers) =>
        Entry.OnWheel(x, y, dx, dy, modifiers);

    [JSExport]
    public static void OnKeyDown(int key, int modifiers, bool repeat) => Entry.OnKeyDown(key, modifiers, repeat);

    [JSExport]
    public static void OnKeyUp(int key, int modifiers) => Entry.OnKeyUp(key, modifiers);

    [JSExport]
    public static void OnTextInput(string text) => Entry.OnTextInput(text);

    [JSExport]
    public static void OnTextEditing(string text, int caret) => Entry.OnTextEditing(text, caret);

    [JSExport]
    public static void OnPaste(string text) => Entry.OnPaste(text);

    [JSExport]
    public static void OnWindowFocus(bool focused) => Entry.OnWindowFocus(focused);

    [JSExport]
    public static void OnSystemThemeChanged(bool darkMode) => Entry.OnSystemThemeChanged(darkMode);

    /// <summary>
    /// A mirrored element's DOM was asked to do something (focus, click, a value set): see
    /// <see cref="WebAppHost.OnSemanticAction"/>.
    /// </summary>
    [JSExport]
    public static void OnSemanticAction(int action, int visualId, double number, int start, int end, string text) =>
        Entry.OnSemanticAction(action, visualId, number, start, end, text);
}
