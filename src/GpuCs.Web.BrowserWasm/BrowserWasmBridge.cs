using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.Web.BrowserWasm;

/// <summary>
/// Official .NET 10 <c>browser-wasm</c> (<c>[JSImport]</c> / <c>[JSExport]</c>) implementation of
/// <see cref="IWebBridge"/>. Replace only this small adapter to target another WASM provider (such as
/// <c>NetWasm.Sdk</c> or <c>NativeAOT-LLVM</c>).
/// </summary>
[SupportedOSPlatform("browser")]
public sealed partial class BrowserWasmBridge : IWebBridge
{
    private const string ModuleName = "gpucs-browserwasm";

    public double NowSeconds() => JsNowSeconds();

    public void RequestAnimationFrame() => JsRequestAnimationFrame();

    public bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat)
    {
        bool ok = JsIsWebGpuReady();
        adapterName = JsGetAdapterName();
        surfaceFormat = JsGetSurfaceFormat();
        if (ok)
        {
            JsResizeSurface(pixelWidth, pixelHeight);
        }

        return ok;
    }

    public void ResizeSurface(int pixelWidth, int pixelHeight) => JsResizeSurface(pixelWidth, pixelHeight);

    public void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        JsUploadGrayAtlas(
            atlasSize,
            x,
            y,
            width,
            height,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length));

    public void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        JsUploadColorAtlas(
            atlasSize,
            x,
            y,
            width,
            height,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length));

    public void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        JsUploadImageAtlas(
            atlasSize,
            x,
            y,
            width,
            height,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length));

    public void DrawFrame(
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
        int firstGlassQuad)
    {
        JsDrawFrame(
            pixelWidth,
            pixelHeight,
            scale,
            clear.R,
            clear.G,
            clear.B,
            clear.A,
            quadCount,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(quads), quads.Length),
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(transforms), transforms.Length),
            glassCount,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(glasses), glasses.Length),
            liquidCount,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(liquids), liquids.Length),
            firstGlassQuad);
    }

    public FontMetrics MeasureFont(FontId font, float size)
    {
        double[] metrics = JsMeasureFont(font.Value, size);
        return new FontMetrics((float)metrics[0], (float)metrics[1], (float)metrics[2]);
    }

    public float MeasureCodepoint(FontId font, float size, uint codepoint) =>
        (float)JsMeasureCodepoint(font.Value, size, (int)codepoint);

    public bool RasterizeCodepoint(
        FontId font,
        uint codepoint,
        float pixelSize,
        float subpixelX,
        Span<byte> destination,
        out WebGlyphMetrics metrics)
    {
        int[]? info = JsRasterizeCodepoint(font.Value, (int)codepoint, pixelSize, subpixelX);
        if (info == null || info.Length < 5 || info[0] <= 0 || info[1] <= 0)
        {
            metrics = default;
            return false;
        }

        byte[] bytes = JsTakeRasterBytes();
        int count = Math.Min(bytes.Length, destination.Length);
        bytes.AsSpan(0, count).CopyTo(destination);
        metrics = new WebGlyphMetrics(info[0], info[1], info[2], info[3], info[4] != 0);
        return true;
    }

    public void SetCursor(PointerCursor cursor) => JsSetCursor(cursor.ToString());

    public void SetTitle(string title) => JsSetTitle(title);

    public void SetClipboardText(string text) => JsSetClipboardText(text);

    public void SetTextInputActive(bool active) => JsSetTextInputActive(active);

    public void SetTextInputArea(float x, float y, float width, float height, float caretX) =>
        JsSetTextInputArea(x, y, width, height, caretX);

    [JSImport("nowSeconds", ModuleName)]
    private static partial double JsNowSeconds();

    [JSImport("requestAnimationFrame", ModuleName)]
    private static partial void JsRequestAnimationFrame();

    [JSImport("isWebGpuReady", ModuleName)]
    private static partial bool JsIsWebGpuReady();

    [JSImport("getAdapterName", ModuleName)]
    private static partial string JsGetAdapterName();

    [JSImport("getSurfaceFormat", ModuleName)]
    private static partial string JsGetSurfaceFormat();

    [JSImport("resizeSurface", ModuleName)]
    private static partial void JsResizeSurface(int pixelWidth, int pixelHeight);

    [JSImport("uploadGrayAtlas", ModuleName)]
    private static partial void JsUploadGrayAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("uploadColorAtlas", ModuleName)]
    private static partial void JsUploadColorAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("uploadImageAtlas", ModuleName)]
    private static partial void JsUploadImageAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("drawFrame", ModuleName)]
    private static partial void JsDrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        float r,
        float g,
        float b,
        float a,
        int quadCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> quads,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> transforms,
        int glassCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> glasses,
        int liquidCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> liquids,
        int firstGlassQuad);

    [JSImport("measureFont", ModuleName)]
    private static partial double[] JsMeasureFont(int fontId, float size);

    [JSImport("measureCodepoint", ModuleName)]
    private static partial double JsMeasureCodepoint(int fontId, float size, int codepoint);

    [JSImport("rasterizeCodepoint", ModuleName)]
    private static partial int[]? JsRasterizeCodepoint(int fontId, int codepoint, float pixelSize, float subpixelX);

    [JSImport("takeRasterBytes", ModuleName)]
    private static partial byte[] JsTakeRasterBytes();

    [JSImport("setCursor", ModuleName)]
    private static partial void JsSetCursor(string cursor);

    [JSImport("setTitle", ModuleName)]
    private static partial void JsSetTitle(string title);

    [JSImport("setClipboardText", ModuleName)]
    private static partial void JsSetClipboardText(string text);

    [JSImport("setTextInputActive", ModuleName)]
    private static partial void JsSetTextInputActive(bool active);

    [JSImport("setTextInputArea", ModuleName)]
    private static partial void JsSetTextInputArea(float x, float y, float width, float height, float caretX);
}
