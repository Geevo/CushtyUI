using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Web;

/// <summary>
/// WebGPU implementation of <see cref="IRenderer"/> backed by a provider-agnostic <see cref="IWebBridge"/>.
/// Packs <see cref="QuadPrimitive"/> and <see cref="TransformPrimitive"/> spans directly with zero per-frame
/// allocations and uploads only dirty glyph atlas tiles.
/// </summary>
internal sealed class WebGpuRenderer : IRenderer
{
    private readonly IWebBridge _bridge;
    private byte[] _tileScratch = new byte[64 * 64 * 4];
    private QuadPrimitive[] _quadScratch = [];
    private GlassPrimitive[] _glassScratch = [];
    private int _uploadedGraySize;
    private int _uploadedColorSize;
    private int _uploadedImageSize;
    private bool _resizePending;
    private int _pendingWidth;
    private int _pendingHeight;

    public WebGpuRenderer(IWebBridge bridge, int pixelWidth, int pixelHeight)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
        PixelWidth = Math.Max(1, pixelWidth);
        PixelHeight = Math.Max(1, pixelHeight);

        if (_bridge.InitWebGpu(PixelWidth, PixelHeight, out string adapter, out string format))
        {
            AdapterName = adapter;
            SurfaceFormatName = format;
        }
        else
        {
            AdapterName = "Unavailable";
            SurfaceFormatName = "BGRA8Unorm";
            DeviceError = "Neither WebGPU nor WebGL 2 is available in this browser.";
        }
    }

    public string AdapterName { get; private set; }
    public string BackendName => "WebGPU";
    public string ProviderName => "CushtyUI.Web";
    public string PresentModeName => "rAF";
    public string SurfaceFormatName { get; private set; }

    public string? DeviceError { get; private set; }
    public bool DeviceLost { get; private set; }
    public string? DeviceLossReason { get; private set; }
    public bool IsSoftware => false;
    public bool IsOffscreen => false;
    public bool CanBeTransparent => true;
    public bool Transparent { get; set; }
    public float Origin { get; set; }

    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    public bool ResizePending => _resizePending;
    public uint MaxTextureSide => 4096;

    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }

    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths => 0;
    public int LastLayers => 1;
    public int LastPasses => 1;
    public int LastBackdropSegments => 0;
    public int LastBackdropBlurs => 0;
    public int FramesUnfinished => 0;

    public void Resize(int pixelWidth, int pixelHeight)
    {
        int width = Math.Max(1, pixelWidth);
        int height = Math.Max(1, pixelHeight);
        if (width == PixelWidth && height == PixelHeight && !_resizePending)
        {
            return;
        }

        _pendingWidth = width;
        _pendingHeight = height;
        _resizePending = true;
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        if (glyphs != null)
        {
            UploadDirtyAtlases(glyphs);
        }
    }

    public FrameStatus BeginFrame()
    {
        if (DeviceLost || DeviceError != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_resizePending)
        {
            PixelWidth = _pendingWidth;
            PixelHeight = _pendingHeight;
            _resizePending = false;
            _bridge.ResizeSurface(PixelWidth, PixelHeight);
            return FrameStatus.SurfaceReconfigured;
        }

        return FrameStatus.Presented;
    }

    public void EndFrame(
        Scene.Scene scene,
        ColorF clear,
        float scale,
        GlyphCache? glyphs = null,
        ImageCache? images = null,
        Action? beforePresent = null)
    {
        if (DeviceLost || DeviceError != null)
        {
            return;
        }

        if (glyphs != null)
        {
            UploadDirtyAtlases(glyphs);
        }

        if (images != null)
        {
            UploadDirtyImageAtlas(images);
        }

        beforePresent?.Invoke();

        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        if (scene.Layers.Length > 0 && quads.Length > 0)
        {
            if (_quadScratch.Length < quads.Length)
            {
                _quadScratch = new QuadPrimitive[Math.Max(quads.Length, _quadScratch.Length * 2)];
            }

            quads.CopyTo(_quadScratch);
            ReadOnlySpan<LayerSpan> layers = scene.Layers;
            for (int layerIndex = 0; layerIndex < layers.Length; layerIndex++)
            {
                LayerSpan layer = layers[layerIndex];
                float groupOpacity = _quadScratch[layer.End].Opacity;
                for (int quadIndex = layer.Start; quadIndex < layer.End; quadIndex++)
                {
                    if (_quadScratch[quadIndex].Kind != QuadPrimitive.KindLayer)
                    {
                        _quadScratch[quadIndex].Opacity *= groupOpacity;
                    }
                }
            }

            quads = _quadScratch.AsSpan(0, quads.Length);
        }

        int firstGlassQuad = -1;
        ReadOnlySpan<GlassPrimitive> glasses = scene.Glasses;
        if (glasses.Length > 0 && quads.Length > 0)
        {
            for (int i = 0; i < quads.Length; i++)
            {
                if (quads[i].IsGlass)
                {
                    firstGlassQuad = i;
                    break;
                }
            }

            if (firstGlassQuad >= 0)
            {
                if (_glassScratch.Length < glasses.Length)
                {
                    _glassScratch = new GlassPrimitive[Math.Max(glasses.Length, _glassScratch.Length * 2)];
                }

                glasses.CopyTo(_glassScratch);
                for (int i = 0; i < glasses.Length; i++)
                {
                    _glassScratch[i].Look.Z = 0f; // single half-res backdrop layer 0
                }

                glasses = _glassScratch.AsSpan(0, glasses.Length);
            }
        }

        ReadOnlySpan<byte> quadBytes = MemoryMarshal.AsBytes(quads);
        ReadOnlySpan<byte> transformBytes = MemoryMarshal.AsBytes(scene.Transforms);
        ReadOnlySpan<byte> glassBytes = MemoryMarshal.AsBytes(glasses);
        ReadOnlySpan<byte> liquidBytes = MemoryMarshal.AsBytes(scene.LiquidShapes);
        _bridge.DrawFrame(
            PixelWidth,
            PixelHeight,
            scale,
            clear,
            quads.Length,
            quadBytes,
            scene.Transforms.Length,
            transformBytes,
            glasses.Length,
            glassBytes,
            scene.LiquidShapes.Length,
            liquidBytes,
            firstGlassQuad);
    }

    public void ReadPixels(Span<byte> rgba) => rgba.Clear();

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        DeviceLost = false;
        DeviceLossReason = null;
        if (_bridge.InitWebGpu(PixelWidth, PixelHeight, out string adapter, out string format))
        {
            AdapterName = adapter;
            SurfaceFormatName = format;
            DeviceError = null;
        }
    }

    public void ForceDeviceLoss()
    {
        DeviceLost = true;
        DeviceLossReason = "Forced device loss";
    }

    public void Dispose()
    {
    }

    private void UploadDirtyAtlases(GlyphCache glyphs)
    {
        if (glyphs.Gray.Size != _uploadedGraySize)
        {
            _ = glyphs.Gray.TryTakeDirty(out _, out _, out _, out _);
            int usedHeight = Math.Clamp(glyphs.Gray.UsedHeight, 1, glyphs.Gray.Size);
            ReadOnlySpan<byte> full = PackTile(glyphs.Gray, 0, 0, glyphs.Gray.Size, usedHeight, bytesPerPixel: 1);
            _bridge.UploadGrayAtlas(glyphs.Gray.Size, 0, 0, glyphs.Gray.Size, usedHeight, full);
            AtlasUploadBytes += full.Length;
            _uploadedGraySize = glyphs.Gray.Size;
        }
        else if (glyphs.Gray.TryTakeDirty(out int gx, out int gy, out int gw, out int gh))
        {
            ReadOnlySpan<byte> tile = PackTile(glyphs.Gray, gx, gy, gw, gh, bytesPerPixel: 1);
            _bridge.UploadGrayAtlas(glyphs.Gray.Size, gx, gy, gw, gh, tile);
            AtlasUploadBytes += tile.Length;
        }

        if (glyphs.Color is { } color)
        {
            if (color.Size != _uploadedColorSize)
            {
                _ = color.TryTakeDirty(out _, out _, out _, out _);
                int usedHeight = Math.Clamp(color.UsedHeight, 1, color.Size);
                ReadOnlySpan<byte> full = PackTile(color, 0, 0, color.Size, usedHeight, bytesPerPixel: 4);
                _bridge.UploadColorAtlas(color.Size, 0, 0, color.Size, usedHeight, full);
                AtlasUploadBytes += full.Length;
                _uploadedColorSize = color.Size;
            }
            else if (color.TryTakeDirty(out int cx, out int cy, out int cw, out int ch))
            {
                ReadOnlySpan<byte> tile = PackTile(color, cx, cy, cw, ch, bytesPerPixel: 4);
                _bridge.UploadColorAtlas(color.Size, cx, cy, cw, ch, tile);
                AtlasUploadBytes += tile.Length;
            }
        }
    }

    private void UploadDirtyImageAtlas(ImageCache images)
    {
        AtlasPage page = images.Page;
        if (page.Size != _uploadedImageSize)
        {
            _ = page.TryTakeDirty(out _, out _, out _, out _);
            int usedHeight = Math.Clamp(page.UsedHeight, 1, page.Size);
            ReadOnlySpan<byte> full = PackTile(page, 0, 0, page.Size, usedHeight, bytesPerPixel: 4);
            _bridge.UploadImageAtlas(page.Size, 0, 0, page.Size, usedHeight, full);
            AtlasUploadBytes += full.Length;
            _uploadedImageSize = page.Size;
        }
        else if (page.TryTakeDirty(out int x, out int y, out int width, out int height))
        {
            ReadOnlySpan<byte> tile = PackTile(page, x, y, width, height, bytesPerPixel: 4);
            _bridge.UploadImageAtlas(page.Size, x, y, width, height, tile);
            AtlasUploadBytes += tile.Length;
        }
    }

    private ReadOnlySpan<byte> PackTile(AtlasPage page, int x, int y, int width, int height, int bytesPerPixel)
    {
        int rowBytes = width * bytesPerPixel;
        int needed = rowBytes * height;
        if (_tileScratch.Length < needed)
        {
            _tileScratch = new byte[Math.Max(needed, _tileScratch.Length * 2)];
        }

        int atlasStride = page.Size * bytesPerPixel;
        byte[] src = page.Pixels;
        for (int row = 0; row < height; row++)
        {
            int srcOffset = ((y + row) * atlasStride) + (x * bytesPerPixel);
            Buffer.BlockCopy(src, srcOffset, _tileScratch, row * rowBytes, rowBytes);
        }

        return _tileScratch.AsSpan(0, needed);
    }
}
