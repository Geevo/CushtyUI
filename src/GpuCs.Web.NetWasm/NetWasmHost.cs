using System.Runtime.InteropServices.JavaScript;
using GpuCs.UI;

namespace GpuCs.Web.NetWasm;

/// <summary>
/// Static <c>[JSExport]</c> entry points for the <c>NetWasm.Sdk</c> provider. Mirrors
/// <c>GpuCs.Web.BrowserWasm.BrowserWasmHost</c> so apps swap providers by changing only the project reference.
/// </summary>
public static class NetWasmHost
{
    private static readonly WebEntry Entry = new();

    /// <summary>The app the page shows, once its script calls <see cref="Start"/>.</summary>
    public static void Register(AppBase app) => Entry.Register(app);

    /// <inheritdoc cref="Register(AppBase)"/>
    public static void Register<TMsg>(IWebApp<TMsg> app) where TMsg : struct => Entry.Register(app);

    [JSExport("start")]
    public static void Start(float logicalWidth, float logicalHeight, float dpr, bool darkMode) =>
        Entry.Start(new NetWasmBridge(), logicalWidth, logicalHeight, dpr, darkMode);

    [JSExport("onFrame")]
    public static void OnFrame(double nowSeconds) => Entry.OnFrame(nowSeconds);

    [JSExport("onResize")]
    public static void OnResize(float width, float height, float dpr) => Entry.OnResize(width, height, dpr);

    [JSExport("onPointerMove")]
    public static void OnPointerMove(float x, float y) => Entry.OnPointerMove(x, y);

    [JSExport("onPointerDown")]
    public static void OnPointerDown(float x, float y, int button, int clicks, int modifiers) =>
        Entry.OnPointerDown(x, y, button, clicks, modifiers);

    [JSExport("onPointerUp")]
    public static void OnPointerUp(float x, float y, int button, int modifiers) =>
        Entry.OnPointerUp(x, y, button, modifiers);

    [JSExport("onPointerLeave")]
    public static void OnPointerLeave() => Entry.OnPointerLeave();

    [JSExport("onWheel")]
    public static void OnWheel(float x, float y, float dx, float dy, int modifiers) =>
        Entry.OnWheel(x, y, dx, dy, modifiers);

    [JSExport("onKeyDown")]
    public static void OnKeyDown(int key, int modifiers, bool repeat) => Entry.OnKeyDown(key, modifiers, repeat);

    [JSExport("onKeyUp")]
    public static void OnKeyUp(int key, int modifiers) => Entry.OnKeyUp(key, modifiers);

    [JSExport("onTextInput")]
    public static void OnTextInput(string text) => Entry.OnTextInput(text);

    [JSExport("onTextEditing")]
    public static void OnTextEditing(string text, int caret) => Entry.OnTextEditing(text, caret);

    [JSExport("onPaste")]
    public static void OnPaste(string text) => Entry.OnPaste(text);

    [JSExport("onWindowFocus")]
    public static void OnWindowFocus(bool focused) => Entry.OnWindowFocus(focused);

    [JSExport("onSystemThemeChanged")]
    public static void OnSystemThemeChanged(bool darkMode) => Entry.OnSystemThemeChanged(darkMode);

    /// <summary>
    /// A mirrored element's DOM was asked to do something (focus, click, a value set): see
    /// <see cref="WebAppHost.OnSemanticAction"/>.
    /// </summary>
    [JSExport("onSemanticAction")]
    public static void OnSemanticAction(int action, int visualId, double number, int start, int end, string text) =>
        Entry.OnSemanticAction(action, visualId, number, start, end, text);
}
