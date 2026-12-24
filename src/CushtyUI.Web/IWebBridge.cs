using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Web;

/// <summary>
/// Metrics returned by the browser text engine for a single rasterized glyph.
/// </summary>
public readonly record struct WebGlyphMetrics(int Width, int Height, int Left, int Top, bool Color);

/// <summary>
/// Minimal, provider-agnostic bridge between portable <see cref="CushtyUI.Web"/> and a WebAssembly host runtime
/// (such as .NET 10 <c>browser-wasm</c> <c>[JSImport]</c>, <c>NetWasm.Sdk</c>, <c>NativeAOT-LLVM</c>, or a headless
/// test double). Swap the WASM provider by replacing only the implementation of this interface.
/// </summary>
public interface IWebBridge
{
    /// <summary>Monotonic clock in seconds (e.g. <c>performance.now() / 1000</c>).</summary>
    double NowSeconds();

    /// <summary>Schedules one <c>requestAnimationFrame</c> callback into <see cref="WebHost{TMsg}.OnFrame"/>.</summary>
    void RequestAnimationFrame();

    /// <summary>Initialises the WebGPU device and swapchain on the target canvas.</summary>
    bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat);

    /// <summary>Resizes the WebGPU canvas surface in physical pixels.</summary>
    void ResizeSurface(int pixelWidth, int pixelHeight);

    /// <summary>Uploads or resizes the 8-bit grayscale glyph atlas dirty tile.</summary>
    void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels);

    /// <summary>Uploads or resizes the premultiplied BGRA colour glyph atlas dirty tile.</summary>
    void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels);

    /// <summary>Uploads or resizes the premultiplied RGBA image atlas dirty tile.</summary>
    void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels);

    /// <summary>
    /// Uploads the scene's storage buffers and submits the WebGPU render pass(es) (including backdrop blur when
    /// <paramref name="firstGlassQuad"/> &gt;= 0).
    /// </summary>
    void DrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        ColorF clear,
        int quadCount,
        ReadOnlySpan<byte> quads,
        int transformCount,
        ReadOnlySpan<byte> transforms,
        int glassCount,
        ReadOnlySpan<byte> glasses,
        int liquidCount,
        ReadOnlySpan<byte> liquids,
        int firstGlassQuad);

    /// <summary>Measures font metrics for a CSS font family + style at <paramref name="size"/> logical px.</summary>
    FontMetrics MeasureFont(FontId font, float size);

    /// <summary>Measures the horizontal advance width (logical px) of a single Unicode scalar value.</summary>
    float MeasureCodepoint(FontId font, float size, uint codepoint);

    /// <summary>
    /// Rasterizes a single Unicode scalar value into <paramref name="destination"/> (8-bit coverage or BGRA8) and
    /// returns its bitmap metrics. Returns <c>false</c> when the glyph has no visible ink (e.g. space).
    /// </summary>
    bool RasterizeCodepoint(
        FontId font,
        uint codepoint,
        float pixelSize,
        float subpixelX,
        Span<byte> destination,
        out WebGlyphMetrics metrics);

    /// <summary>Sets the browser pointer cursor on the canvas.</summary>
    void SetCursor(PointerCursor cursor);

    /// <summary>Sets the browser document title.</summary>
    void SetTitle(string title);

    /// <summary>
    /// The languages the person reads, most wanted first, as the browser says (<c>navigator.languages</c>), joined by
    /// commas: <c>fr-CA,fr,en</c>.
    /// </summary>
    string PreferredLanguages();

    /// <summary>
    /// Sets the page's language and direction (<c>lang</c> and <c>dir</c> on the document): a screen reader speaks
    /// it in that language, and the browser's own text runs that way.
    /// </summary>
    void SetLanguage(string tag, bool rightToLeft);

    /// <summary>Copies text to the browser clipboard (best-effort).</summary>
    void SetClipboardText(string text);

    /// <summary>Copies a picture, a PNG file's bytes, to the browser clipboard (best-effort).</summary>
    void SetClipboardImage(byte[] png)
    {
    }

    /// <summary>Enables or disables browser IME / soft-keyboard text input capture.</summary>
    void SetTextInputActive(bool active)
    {
    }

    /// <summary>Positions the browser IME / soft-keyboard input anchor in logical pixels.</summary>
    void SetTextInputArea(float x, float y, float width, float height, float caretX)
    {
    }

    /// <summary>
    /// Whether the page mirrors the app's semantic tree into DOM elements for the browser's accessibility tree
    /// (<see cref="WebSemantics"/>); false for a provider or test double that doesn't.
    /// </summary>
    bool MirrorsSemantics => false;

    /// <summary>
    /// The semantic tree's changes since the last call, as JSON: <c>removed</c> ids, changed or added <c>nodes</c>
    /// in full, the <c>order</c> (id, parent id pairs) when the structure changed, text to <c>announce</c> and the
    /// <c>focus</c> (see <see cref="WebSemantics"/>).
    /// </summary>
    void UpdateSemantics(string changes)
    {
    }

    /// <summary>
    /// Mirrored elements that moved (scrolling, motion): for each, its id and its x, y, width and height in logical
    /// px, as a little-endian int and four floats.
    /// </summary>
    void MoveSemantics(ReadOnlySpan<byte> moves)
    {
    }
}
