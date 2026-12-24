using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI.Web.BrowserWasm;

/// <summary>
/// Official .NET 10 <c>browser-wasm</c> (<c>[JSImport]</c> / <c>[JSExport]</c>) implementation of
/// <see cref="IWebBridge"/>. Replace only this small adapter to target another WASM provider (such as
/// <c>NetWasm.Sdk</c> or <c>NativeAOT-LLVM</c>).
/// </summary>
[SupportedOSPlatform("browser")]
public sealed partial class BrowserWasmBridge : IWebBridge
{
    private const string ModuleName = "cushtyui-browserwasm";

    public double NowSeconds() => HostNowSeconds();

    public void RequestAnimationFrame() => HostRequestAnimationFrame();

    public bool InitWebGpu(int pixelWidth, int pixelHeight, out string adapterName, out string surfaceFormat)
    {
        bool ok = HostIsWebGpuReady();
        adapterName = HostGetAdapterName();
        surfaceFormat = HostGetSurfaceFormat();
        if (ok)
        {
            HostResizeSurface(pixelWidth, pixelHeight);
        }

        return ok;
    }

    public void ResizeSurface(int pixelWidth, int pixelHeight) => HostResizeSurface(pixelWidth, pixelHeight);

    public void UploadGrayAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        HostUploadGrayAtlas(
            atlasSize,
            x,
            y,
            width,
            height,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length));

    public void UploadColorAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        HostUploadColorAtlas(
            atlasSize,
            x,
            y,
            width,
            height,
            MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(pixels), pixels.Length));

    public void UploadImageAtlas(int atlasSize, int x, int y, int width, int height, ReadOnlySpan<byte> pixels) =>
        HostUploadImageAtlas(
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
        HostDrawFrame(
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
        double[] metrics = HostMeasureFont(font.Value, size);
        return new FontMetrics((float)metrics[0], (float)metrics[1], (float)metrics[2]);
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
        int[]? info = HostRasterizeCodepoint(font.Value, (int)codepoint, pixelSize, subpixelX);
        if (info == null || info.Length < 5 || info[0] <= 0 || info[1] <= 0)
        {
            metrics = default;
            return false;
        }

        byte[] bytes = HostTakeRasterBytes();
        int count = Math.Min(bytes.Length, destination.Length);
        bytes.AsSpan(0, count).CopyTo(destination);
        metrics = new WebGlyphMetrics(info[0], info[1], info[2], info[3], info[4] != 0);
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

    public void MoveSemantics(ReadOnlySpan<byte> moves) =>
        HostMoveSemantics(MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(moves), moves.Length));

    [JSImport("updateSemantics", ModuleName)]
    private static partial void HostUpdateSemantics(string changes);

    [JSImport("moveSemantics", ModuleName)]
    private static partial void HostMoveSemantics([JSMarshalAs<JSType.MemoryView>] Span<byte> moves);

    [JSImport("nowSeconds", ModuleName)]
    private static partial double HostNowSeconds();

    [JSImport("requestAnimationFrame", ModuleName)]
    private static partial void HostRequestAnimationFrame();

    [JSImport("isWebGpuReady", ModuleName)]
    private static partial bool HostIsWebGpuReady();

    [JSImport("getAdapterName", ModuleName)]
    private static partial string HostGetAdapterName();

    [JSImport("getSurfaceFormat", ModuleName)]
    private static partial string HostGetSurfaceFormat();

    [JSImport("resizeSurface", ModuleName)]
    private static partial void HostResizeSurface(int pixelWidth, int pixelHeight);

    [JSImport("uploadGrayAtlas", ModuleName)]
    private static partial void HostUploadGrayAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("uploadColorAtlas", ModuleName)]
    private static partial void HostUploadColorAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("uploadImageAtlas", ModuleName)]
    private static partial void HostUploadImageAtlas(
        int atlasSize, int x, int y, int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels);

    [JSImport("drawFrame", ModuleName)]
    private static partial void HostDrawFrame(
        int pixelWidth,
        int pixelHeight,
        float scale,
        float red,
        float green,
        float blue,
        float alpha,
        int quadCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> quads,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> transforms,
        int glassCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> glasses,
        int liquidCount,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> liquids,
        int firstGlassQuad);

    [JSImport("measureFont", ModuleName)]
    private static partial double[] HostMeasureFont(int fontId, float size);

    [JSImport("measureCodepoint", ModuleName)]
    private static partial double HostMeasureCodepoint(int fontId, float size, int codepoint);

    [JSImport("rasterizeCodepoint", ModuleName)]
    private static partial int[]? HostRasterizeCodepoint(int fontId, int codepoint, float pixelSize, float subpixelX);

    [JSImport("takeRasterBytes", ModuleName)]
    private static partial byte[] HostTakeRasterBytes();

    [JSImport("setCursor", ModuleName)]
    private static partial void HostSetCursor(string cursor);

    [JSImport("preferredLanguages", ModuleName)]
    private static partial string HostPreferredLanguages();

    [JSImport("setLanguage", ModuleName)]
    private static partial void HostSetLanguage(string tag, bool rightToLeft);

    [JSImport("setTitle", ModuleName)]
    private static partial void HostSetTitle(string title);

    [JSImport("setClipboardText", ModuleName)]
    private static partial void HostSetClipboardText(string text);

    [JSImport("setClipboardImage", ModuleName)]
    private static partial void HostSetClipboardImage(byte[] png);

    [JSImport("setTextInputActive", ModuleName)]
    private static partial void HostSetTextInputActive(bool active);

    [JSImport("setTextInputArea", ModuleName)]
    private static partial void HostSetTextInputArea(float x, float y, float width, float height, float caretX);
}
