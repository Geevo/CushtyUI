using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.Metal;

/// <summary>
/// The renderer on Metal itself, for macOS: the same quads, shaders and passes as the others, its MSL compiled by the
/// system. Draws off screen, or into the window's CAMetalLayer. Thread-affine: create, render, and dispose on
/// the same (render) thread. Steady-state frames perform zero managed allocations.
/// </summary>
internal sealed unsafe partial class MetalRenderer : IRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public float ViewportWidth, ViewportHeight, Scale;
        public uint FirstQuad;
        public float OriginX, OriginY, Pad2, Pad3;
    }

    private const uint LargestTextureSide = 16384;
    private const int FramesInFlight = 2;

    private readonly NativeSurface _native;
    private nint _layer; // its own hold on the window's layer: a window can close before a slow frame is done
    private readonly PresentPacing _pacing;
    private readonly FramePlan _plan = new();
    private Gpu? _gpu;
    private nint _queue;
    private nint _format;

    // The frame's command buffer, retained, and each frame in flight's, waited for before its buffers are written.
    private nint _commands;
    private readonly nint[] _slotCommands = new nint[FramesInFlight];
    private int _slot;

    private nint _atlasTexture;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    private nint _colorAtlasTexture;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private nint _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    private uint _width, _height;
    private uint _wantWidth, _wantHeight;
    private bool _needsReconfigure;
    private bool _inFrame;
    private nint _targetTexture; // offscreen
    private nint _sceneTexture;  // windowed with glass, which reads what is under it
    private uint _sceneWidth, _sceneHeight;
    private nint _download;
    private nint _downloadBytes;

    private string? _lossReason;

    public string AdapterName => _gpu?.Name ?? "unknown";
    public string BackendName => "metal";
    public string ProviderName => "CushtyUI";
    public string PresentModeName => _pacing.ToString();
    public string SurfaceFormatName => _format == Mtl.FormatBgra8 ? "B8G8R8A8Unorm" : "R8G8B8A8Unorm";
    public string? DeviceError => null;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware => false;
    public bool IsOffscreen { get; }
    public bool CanBeTransparent => false;
    public bool Transparent { get; set; }
    public float Origin { get; set; }
    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;
    public bool ResizePending => _needsReconfigure;
    public uint MaxTextureSide => LargestTextureSide;
    public uint LargestBlockImage { get; private set; }
    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }
    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths { get; private set; }

    public int FramesUnfinished
    {
        get
        {
            int unfinished = 0;
            foreach (nint commands in _slotCommands)
            {
                if (commands != 0 && ObjC.Send(commands, Sel.Status) < Mtl.StatusCompleted)
                {
                    unfinished++;
                }
            }

            return unfinished;
        }
    }

    public MetalRenderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        if (native.Kind != NativeSurfaceKind.MetalLayer || native.Window == 0)
        {
            throw new InvalidOperationException("MetalRenderer draws to a CAMetalLayer.");
        }

        _native = native;
        _pacing = pacing;
        Start(pixelWidth, pixelHeight);
        _layer = ObjC.Retain(native.Window);
    }

    private MetalRenderer(int pixelWidth, int pixelHeight)
    {
        IsOffscreen = true;
        Start(pixelWidth, pixelHeight);
    }

    private void Start(int pixelWidth, int pixelHeight)
    {
        try
        {
            CreateDeviceResources();
            Resize(pixelWidth, pixelHeight);
            ConfigureTarget();
        }
        catch
        {
            ReleaseDeviceResources();
            throw;
        }
    }

    public static MetalRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private static Task? s_startedDevice;

    /// <summary>Command queues made for renderers: closed ones give theirs back for the next.</summary>
    internal static int OffscreenDeviceCount => Gpu.Take().QueuesMade;

    /// <summary>
    /// Starts making the device and compiling the shaders, on a thread of its own, beside the app's fonts and window.
    /// </summary>
    public static Task StartDevice() => s_startedDevice ??= Task.Run(Gpu.Take);

    // ---- Glyphs and images -------------------------

    private void SyncAtlases(GlyphCache? cache, ImageCache? images)
    {
        if (cache != null)
        {
            AtlasPage gray = cache.Gray;
            bool isNew = !ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion;
            _atlasSource = cache;
            _atlasVersion = gray.Version;
            SyncAtlas(ref _atlasTexture, gray, isNew, Mtl.FormatR8);
            if (cache.Color is { } color)
            {
                bool isNewColor = !ReferenceEquals(color, _colorAtlasSource) || color.Version != _colorAtlasVersion;
                _colorAtlasSource = color;
                _colorAtlasVersion = color.Version;
                SyncAtlas(ref _colorAtlasTexture, color, isNewColor, Mtl.FormatBgra8);
            }
        }

        if (images?.Page is { } page && (page.UsedHeight > 0 || _imageAtlasSource != null))
        {
            bool isNew = !ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion;
            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            SyncAtlas(ref _imageAtlasTexture, page, isNew, Mtl.FormatRgba8);
        }
    }

    private void SyncAtlas(ref nint texture, AtlasPage page, bool isNew, nint format)
    {
        bool dirty = page.TryTakeDirty(out int x, out int y, out int width, out int height);
        if (isNew)
        {
            MakeTexture(ref texture, (uint)page.Size, (uint)page.Size, 1, format, target: false);
            (x, y, width, height) = (0, 0, page.Size, page.UsedHeight);
        }
        else if (!dirty)
        {
            return;
        }

        if (width <= 0 || height <= 0)
        {
            return;
        }

        // Whole rows from the left edge, the pixels left of the change as the page has them: Metal copies from a
        // buffer it reads rows of.
        int rowBytes = page.Size * page.BytesPerPixel;
        fixed (byte* pixels = page.Pixels)
        {
            Upload(texture, pixels + (y * rowBytes), rowBytes, y, x + width, height);
        }

        AtlasUploadBytes += (long)width * height * page.BytesPerPixel;
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        if (_gpu == null)
        {
            return;
        }

        nint pool = ObjC.PoolPush();
        int before = QuadBufferGrowths;
        EnsureQuadCapacity(quadCapacity);
        QuadBufferGrowths = before;
        SyncAtlases(glyphs, images);
        Commit();
        ObjC.PoolPop(pool);
    }

    // ---- A frame -----------------------------------

    // Changes when a glyph or an image may have moved in its atlas.
    private ulong AtlasVersions =>
        ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion;

    // True when the main target must be a texture of its own, as a blur reads it and a drawable is only drawn into.
    private bool PlanFrame(Scene.Scene scene, ColorF clear, float scale)
    {
        _plan.Room.Follow(_width, _height, Environment.TickCount64);
        if (scene.Glasses.Length > 0 && scene.Quads.Length > 0)
        {
            EnsureGlassCapacity(scene.Glasses.Length);
            EnsureBackdropTextures();
        }

        _plan.Make(scene, clear, scale, Origin, _width, _height, AtlasVersions);
        if (_plan.LayerDepths > 0)
        {
            EnsureLayerTextures(_plan.LayerDepths);
        }

        if (_plan.Blurs == 0)
        {
            return false;
        }

        if (IsOffscreen)
        {
            _plan.PrepareBlurs(_width, _height, _backdropWidth, _backdropHeight);
            return false;
        }

        EnsureSceneTexture();
        _plan.PrepareBlurs(_sceneWidth, _sceneHeight, _backdropWidth, _backdropHeight);
        return true;
    }

    public void EndFrame(
        Scene.Scene scene,
        ColorF clear,
        float scale,
        GlyphCache? glyphs = null,
        ImageCache? images = null,
        Action? beforePresent = null)
    {
        if (!_inFrame)
        {
            return;
        }

        _inFrame = false;
        nint pool = ObjC.PoolPush();
        try
        {
            DrawFrame(scene, clear, scale, glyphs, images, beforePresent);
        }
        finally
        {
            ObjC.PoolPop(pool);
        }
    }

    private void DrawFrame(
        Scene.Scene scene, ColorF clear, float scale, GlyphCache? glyphs, ImageCache? images, Action? beforePresent)
    {
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        EnsureLiquidCapacity(scene.LiquidShapes.Length);
        if (_surfaces != null || scene.Surfaces is { Count: > 0 })
        {
            _surfaces ??= new(() => new Surface(this));
            if (_surfaces.Update(scene.Surfaces))
            {
                _plan.ForgetBackdrops();
            }
        }

        SyncAtlases(glyphs, images);
        _hasBlockImages = BlockTextures.Prepare(scene) > 0;
        bool useSceneTarget = PlanFrame(scene, clear, scale);

        UploadBuffer(_quadBuffers[_slot], quads);
        UploadBuffer(_transformBuffers[_slot], transforms.Length > 1 ? transforms : default);
        UploadBuffer(_liquidBuffers[_slot], scene.LiquidShapes);
        UploadBuffer(_glassBuffers[_slot], _plan.Glasses);

        nint mainTarget = useSceneTarget ? _sceneTexture : IsOffscreen ? _targetTexture : _drawableTexture;
        LastLayers = scene.Layers.Length;
        LayerDrawing? layered = LayerHook.Drawing;
        DrawPasses(scene, quads, mainTarget, layered?.Split(this, scene) ?? int.MaxValue, clear, scale);
        if (!IsOffscreen)
        {
            if (useSceneTarget)
            {
                CopySceneToWindow();
            }

            layered?.Present(this);
            beforePresent?.Invoke();
            Present();
        }

        _slotCommands[_slot] = _commands;
        _commands = 0;
        ObjC.Call(_slotCommands[_slot], Sel.Commit);
        _slot = (_slot + 1) % FramesInFlight;
    }

    private void DrawPass(
        in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, nint mainTarget, ColorF clear, float scale)
    {
        if (!pass.Clear && pass.End <= pass.Start)
        {
            return;
        }

        nint encoder;
        if (pass.Target == 0)
        {
            encoder = BeginPass(mainTarget, 0, pass.Clear, clear);
            SetViewport(encoder, _width, _height);
            SetScissor(encoder, 0, 0, (int)_width, (int)_height);
        }
        else
        {
            _plan.LayerScissor(quads[pass.Area], out int x, out int y, out int width, out int height);
            if (!Clamp(ref x, ref y, ref width, ref height))
            {
                return;
            }

            encoder = BeginPass(_layerTextures[pass.Target], 0, clear: false, clear);
            SetViewport(encoder, _width, _height);
            SetScissor(encoder, x, y, width, height);
            if (pass.Clear)
            {
                ObjC.Call(encoder, Sel.SetPipeline, _gpu!.Pipeline(Shader.Clear, _format));
                ObjC.Call(encoder, Sel.Draw, Mtl.Triangles, 0, 3, 1);
            }
        }

        if (pass.End > pass.Start)
        {
            DrawQuads(encoder, pass, quads, scale);
        }

        ObjC.Call(encoder, Sel.EndEncoding);
    }

    // A scissor kept inside the window, as Metal asks; false when nothing of it is left.
    private bool Clamp(ref int x, ref int y, ref int width, ref int height)
    {
        int x1 = Math.Min(x + width, (int)_width);
        int y1 = Math.Min(y + height, (int)_height);
        x = Math.Max(x, 0);
        y = Math.Max(y, 0);
        width = x1 - x;
        height = y1 - y;
        return width > 0 && height > 0;
    }

    // The pass's quads, or with an erase shape, that one shape cleared out of the target.
    private void DrawQuads(
        nint encoder, in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, float scale,
        QuadPrimitive* erase = null)
    {
        var globals = new Globals
        {
            ViewportWidth = _width,
            ViewportHeight = _height,
            Scale = scale,
            OriginX = Origin,
            OriginY = Origin,
        };
        ObjC.Call(encoder, Sel.SetPipeline, _gpu!.Pipeline(erase != null ? Shader.Erase : Shader.Quad, _format));
        if (erase != null)
        {
            ObjC.Call(encoder, Sel.SetVertexBytes, (nint)erase, sizeof(QuadPrimitive), 1);
            ObjC.Call(encoder, Sel.SetFragmentBytes, (nint)erase, sizeof(QuadPrimitive), 1);
        }
        else
        {
            ObjC.Call(encoder, Sel.SetVertexBuffer, _quadBuffers[_slot], 0, 1);
            ObjC.Call(encoder, Sel.SetFragmentBuffer, _quadBuffers[_slot], 0, 1);
        }

        ObjC.Call(encoder, Sel.SetVertexBuffer, _transformBuffers[_slot], 0, 2);
        ObjC.Call(encoder, Sel.SetFragmentBuffer, _transformBuffers[_slot], 0, 2);
        ObjC.Call(encoder, Sel.SetFragmentBuffer, _glassBuffers[_slot], 0, 3);
        ObjC.Call(encoder, Sel.SetFragmentBuffer, _liquidBuffers[_slot], 0, 4);
        ObjC.Call(encoder, Sel.SetFragmentTexture, _atlasTexture, 0);
        ObjC.Call(encoder, Sel.SetFragmentTexture, _colorAtlasTexture, 1);
        ObjC.Call(encoder, Sel.SetFragmentTexture, _backdropTexture, 3);
        ObjC.Call(encoder, Sel.SetFragmentTexture, LayerSource(pass.Target), 4);
        nint nearest = _gpu.NearestSampler;
        ObjC.Call(encoder, Sel.SetFragmentSampler, nearest, 0);
        ObjC.Call(encoder, Sel.SetFragmentSampler, nearest, 1);
        ObjC.Call(encoder, Sel.SetFragmentSampler, nearest, 2);
        ObjC.Call(encoder, Sel.SetFragmentSampler, _gpu.LinearSampler, 3);
        ObjC.Call(encoder, Sel.SetFragmentSampler, nearest, 4);
        nint images = pass.Surface == 0 ? _imageAtlasTexture : _surfaces![pass.Surface].Texture;
        var runs = new ImageRuns(quads, pass.Start, pass.End, _hasBlockImages && erase == null);
        while (runs.MoveNext())
        {
            nint read = runs.Image == 0 ? images : BlockTextures[runs.Image];
            ObjC.Call(encoder, Sel.SetFragmentTexture, read, 2);
            globals.FirstQuad = (uint)runs.Start;
            ObjC.Call(encoder, Sel.SetVertexBytes, (nint)(&globals), sizeof(Globals), 0);
            ObjC.Call(encoder, Sel.SetFragmentBytes, (nint)(&globals), sizeof(Globals), 0);
            ObjC.Call(encoder, Sel.Draw, Mtl.TriangleStrip, 0, 4, runs.End - runs.Start);
        }
    }

    public void ForceDeviceLoss() => _lossReason = "forced";

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        // Metal has no device on the CPU: whatever the use, the next device is the GPU's.
        ReleaseDeviceResources();
        _lossReason = null;
        CreateDeviceResources();
        _needsReconfigure = true;
    }

    public void Dispose()
    {
        ReleaseDeviceResources();
        ObjC.Release(ref _layer);
    }
}
