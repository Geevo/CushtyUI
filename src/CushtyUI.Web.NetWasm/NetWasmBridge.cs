using System.Runtime.InteropServices.JavaScript;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Web.NetWasm;

/// <summary>
/// <see cref="IWebBridge"/> implementation for <c>NetWasm.Sdk</c> (<c>net10.0-netwasm</c>).
/// Shares the exact same <c>cushtyui-web.mjs</c> WebGPU runtime as <c>CushtyUI.Web.BrowserWasm</c>, proving that
/// <see cref="CushtyUI.Web"/> and all apps built on it are completely independent of the WASM provider.
/// </summary>
public sealed class NetWasmBridge : IWebBridge
{
    private const string ModuleName = "cushtyui";

    private byte[] _quadScratch = new byte[512 * 128];
    private byte[] _transformScratch = new byte[64 * 48];
    private byte[] _glassScratch = new byte[16 * 80];
    private byte[] _liquidScratch = new byte[64 * 48];
    private byte[] _atlasScratch = new byte[256 * 256];
    private byte[] _moveScratch = new byte[20 * 64];

    public double NowSeconds() => HostNowSeconds();

    public void RequestAnimationFrame() => HostRequestAnimationFrame();

    public bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat)
    {
        bool ready = HostIsWebGpuReady();
        adapterName = ready ? HostGetAdapterName() : "Unavailable";
        surfaceFormat = ready ? HostGetSurfaceFormat() : "bgra8unorm";
        return ready;
    }

    public void ResizeSurface(int pixelWidth, int pixelHeight) => HostResizeSurface(pixelWidth, pixelHeight);

    public void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        HostUploadGrayAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
    }

    public void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        HostUploadColorAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
    }

    public void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty)
        {
            return;
        }

        CopyInto(pixels, ref _atlasScratch);
        HostUploadImageAtlas(atlasSize, x, y, width, height, _atlasScratch, pixels.Length);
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

        HostDrawFrame(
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
        HostMeasureFont(font.Value, size);
        return new FontMetrics((float)HostGetMetric(0), (float)HostGetMetric(1), (float)HostGetMetric(2));
    }

    public float MeasureCodepoint(FontId font, float size, uint codepoint) =>
        (float)HostMeasureCodepoint(font.Value, size, (int)codepoint);

    public bool RasterizeCodepoint(
        FontId font,
        uint codepoint,
        float pixelSize,
        float subpixelX,
        Span<byte> destination,
        out WebGlyphMetrics metrics)
    {
        if (!HostRasterizeCodepoint(font.Value, (int)codepoint, pixelSize, subpixelX))
        {
            metrics = default;
            return false;
        }

        int width = HostGetRasterInfo(0);
        int height = HostGetRasterInfo(1);
        int left = HostGetRasterInfo(2);
        int top = HostGetRasterInfo(3);
        bool color = HostGetRasterInfo(4) != 0;

        byte[] bytes = HostTakeRasterBytes();
        int count = Math.Min(bytes.Length, destination.Length);
        bytes.AsSpan(0, count).CopyTo(destination);
        metrics = new WebGlyphMetrics(width, height, left, top, color);
        return true;
    }

    public void SetCursor(PointerCursor cursor) => HostSetCursor(cursor.ToString());

    public void SetTitle(string title) => HostSetTitle(title);

    public string PreferredLanguages() => HostPreferredLanguages();

    public void SetLanguage(string tag, bool rightToLeft) => HostSetLanguage(tag, rightToLeft);

    public void SetClipboardText(string text) => HostSetClipboardText(text);

    public void SetClipboardImage(byte[] png) => HostSetClipboardImage(png);

    public void SetTextInputActive(bool active) => HostSetTextInputActive(active);

    public void SetTextInputArea(float x, float y, float width, float height, float caretX) =>
        HostSetTextInputArea(x, y, width, height, caretX);

    public bool MirrorsSemantics => true;

    public void UpdateSemantics(string changes) => HostUpdateSemantics(changes);

    public void MoveSemantics(ReadOnlySpan<byte> moves)
    {
        CopyInto(moves, ref _moveScratch);
        HostMoveSemantics(_moveScratch, moves.Length);
    }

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
    private static extern double HostNowSeconds();

    [JSImport("requestAnimationFrame", ModuleName)]
    private static extern void HostRequestAnimationFrame();

    [JSImport("isWebGpuReady", ModuleName)]
    private static extern bool HostIsWebGpuReady();

    [JSImport("getAdapterName", ModuleName)]
    private static extern string HostGetAdapterName();

    [JSImport("getSurfaceFormat", ModuleName)]
    private static extern string HostGetSurfaceFormat();

    [JSImport("resizeSurface", ModuleName)]
    private static extern void HostResizeSurface(int pixelWidth, int pixelHeight);

    [JSImport("uploadGrayAtlas", ModuleName)]
    private static extern void HostUploadGrayAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("uploadColorAtlas", ModuleName)]
    private static extern void HostUploadColorAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("uploadImageAtlas", ModuleName)]
    private static extern void HostUploadImageAtlas(
        int atlasSize, int x, int y, int width, int height, byte[] pixels, int length);

    [JSImport("drawFrame", ModuleName)]
    private static extern void HostDrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        float red,
        float green,
        float blue,
        float alpha,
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
    private static extern void HostMeasureFont(int fontId, float size);

    [JSImport("getMetric", ModuleName)]
    private static extern double HostGetMetric(int index);

    [JSImport("measureCodepoint", ModuleName)]
    private static extern double HostMeasureCodepoint(int fontId, float size, int codepoint);

    [JSImport("rasterizeCodepoint", ModuleName)]
    private static extern bool HostRasterizeCodepoint(int fontId, int codepoint, float pixelSize, float subpixelX);

    [JSImport("getRasterInfo", ModuleName)]
    private static extern int HostGetRasterInfo(int index);

    [JSImport("takeRasterBytes", ModuleName)]
    private static extern byte[] HostTakeRasterBytes();

    [JSImport("setCursor", ModuleName)]
    private static extern void HostSetCursor(string cursor);

    [JSImport("preferredLanguages", ModuleName)]
    private static extern string HostPreferredLanguages();

    [JSImport("setLanguage", ModuleName)]
    private static extern void HostSetLanguage(string tag, bool rightToLeft);

    [JSImport("setTitle", ModuleName)]
    private static extern void HostSetTitle(string title);

    [JSImport("setClipboardText", ModuleName)]
    private static extern void HostSetClipboardText(string text);

    [JSImport("setClipboardImage", ModuleName)]
    private static extern void HostSetClipboardImage(byte[] png);

    [JSImport("setTextInputActive", ModuleName)]
    private static extern void HostSetTextInputActive(bool active);

    [JSImport("setTextInputArea", ModuleName)]
    private static extern void HostSetTextInputArea(float x, float y, float width, float height, float caretX);

    [JSImport("updateSemantics", ModuleName)]
    private static extern void HostUpdateSemantics(string changes);

    [JSImport("moveSemantics", ModuleName)]
    private static extern void HostMoveSemantics(byte[] moves, int length);
}
