using System.Runtime.InteropServices.JavaScript;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.Web.NetWasm;

/// <summary>
/// <see cref="IWebBridge"/> implementation for <c>NetWasm.Sdk</c> (<c>net10.0-netwasm</c>).
/// Shares the exact same <c>gpucs-web.mjs</c> WebGPU runtime as <c>GpuCs.Web.BrowserWasm</c>, proving that
/// <see cref="GpuCs.Web"/> and all apps built on it are completely independent of the WASM provider.
/// </summary>
public sealed class NetWasmBridge : IWebBridge
{
    private const string ModuleName = "gpucs";

    private byte[] _quadScratch = new byte[512 * 128];
    private byte[] _transformScratch = new byte[64 * 48];
    private byte[] _glassScratch = new byte[16 * 80];
    private byte[] _liquidScratch = new byte[64 * 48];
    private byte[] _atlasScratch = new byte[256 * 256];

    public double NowSeconds() => JsNowSeconds();

    public void RequestAnimationFrame() => JsRequestAnimationFrame();

    public bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat)
    {
        bool ready = JsIsWebGpuReady();
        adapterName = ready ? JsGetAdapterName() : "Unavailable";
        surfaceFormat = ready ? JsGetSurfaceFormat() : "bgra8unorm";
        return ready;
    }

    public void ResizeSurface(int pixelWidth, int pixelHeight) => JsResizeSurface(pixelWidth, pixelHeight);

    public void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        JsUploadGrayAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
    }

    public void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        JsUploadColorAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
    }

    public void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        JsUploadImageAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
    }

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
        CopyInto(quads, ref _quadScratch);
        CopyInto(transforms, ref _transformScratch);
        CopyInto(glasses, ref _glassScratch);
        CopyInto(liquids, ref _liquidScratch);

        JsDrawFrame(
            pixelWidth,
            pixelHeight,
            scale,
            clear.R,
            clear.G,
            clear.B,
            clear.A,
            quadCount,
            _quadScratch,
            quads.Length,
            _transformScratch,
            transforms.Length,
            glassCount,
            _glassScratch,
            glasses.Length,
            liquidCount,
            _liquidScratch,
            liquids.Length,
            firstGlassQuad);
    }

    public FontMetrics MeasureFont(FontId font, float size)
    {
        JsMeasureFont(font.Value, size);
        return new FontMetrics((float)JsGetMetric(0), (float)JsGetMetric(1), (float)JsGetMetric(2));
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
        if (!JsRasterizeCodepoint(font.Value, (int)codepoint, pixelSize, subpixelX))
        {
            metrics = default;
            return false;
        }

        int width = JsGetRasterInfo(0);
        int height = JsGetRasterInfo(1);
        int left = JsGetRasterInfo(2);
        int top = JsGetRasterInfo(3);
        bool color = JsGetRasterInfo(4) != 0;

        byte[] bytes = JsTakeRasterBytes();
        int count = Math.Min(bytes.Length, destination.Length);
        bytes.AsSpan(0, count).CopyTo(destination);
        metrics = new WebGlyphMetrics(width, height, left, top, color);
        return true;
    }

    public void SetCursor(PointerCursor cursor) => JsSetCursor(cursor.ToString());

    public void SetTitle(string title) => JsSetTitle(title);

    public void SetClipboardText(string text) => JsSetClipboardText(text);

    public void SetTextInputActive(bool active) => JsSetTextInputActive(active);

    public void SetTextInputArea(float x, float y, float width, float height, float caretX) =>
        JsSetTextInputArea(x, y, width, height, caretX);

    private static void CopyInto(ReadOnlySpan<byte> source, ref byte[] scratch)
    {
        if (source.IsEmpty)
        {
            return;
        }

        if (scratch.Length < source.Length)
        {
            scratch = new byte[Math.Max(source.Length, scratch.Length * 2)];
        }

        source.CopyTo(scratch);
    }

    [JSImport("nowSeconds", ModuleName)]
    private static extern double JsNowSeconds();

    [JSImport("requestAnimationFrame", ModuleName)]
    private static extern void JsRequestAnimationFrame();

    [JSImport("isWebGpuReady", ModuleName)]
    private static extern bool JsIsWebGpuReady();

    [JSImport("getAdapterName", ModuleName)]
    private static extern string JsGetAdapterName();

    [JSImport("getSurfaceFormat", ModuleName)]
    private static extern string JsGetSurfaceFormat();

    [JSImport("resizeSurface", ModuleName)]
    private static extern void JsResizeSurface(int pixelWidth, int pixelHeight);

    [JSImport("uploadGrayAtlas", ModuleName)]
    private static extern void JsUploadGrayAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("uploadColorAtlas", ModuleName)]
    private static extern void JsUploadColorAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("uploadImageAtlas", ModuleName)]
    private static extern void JsUploadImageAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("drawFrame", ModuleName)]
    private static extern void JsDrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        float r,
        float g,
        float b,
        float a,
        int quadCount,
        byte[] quads,
        int quadBytes,
        byte[] transforms,
        int transformBytes,
        int glassCount,
        byte[] glasses,
        int glassBytes,
        int liquidCount,
        byte[] liquids,
        int liquidBytes,
        int firstGlassQuad);

    [JSImport("measureFont", ModuleName)]
    private static extern void JsMeasureFont(int fontId, float size);

    [JSImport("getMetric", ModuleName)]
    private static extern double JsGetMetric(int index);

    [JSImport("measureCodepoint", ModuleName)]
    private static extern double JsMeasureCodepoint(int fontId, float size, int codepoint);

    [JSImport("rasterizeCodepoint", ModuleName)]
    private static extern bool JsRasterizeCodepoint(int fontId, int codepoint, float pixelSize, float subpixelX);

    [JSImport("getRasterInfo", ModuleName)]
    private static extern int JsGetRasterInfo(int index);

    [JSImport("takeRasterBytes", ModuleName)]
    private static extern byte[] JsTakeRasterBytes();

    [JSImport("setCursor", ModuleName)]
    private static extern void JsSetCursor(string cursor);

    [JSImport("setTitle", ModuleName)]
    private static extern void JsSetTitle(string title);

    [JSImport("setClipboardText", ModuleName)]
    private static extern void JsSetClipboardText(string text);

    [JSImport("setTextInputActive", ModuleName)]
    private static extern void JsSetTextInputActive(bool active);

    [JSImport("setTextInputArea", ModuleName)]
    private static extern void JsSetTextInputArea(float x, float y, float width, float height, float caretX);
}
