using System.Runtime.InteropServices;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Rendering;
using GpuCs.Scene;
using GpuCs.Text;

namespace GpuCs.Graphics.D3D11;

/// <summary>
/// The renderer on D3D11 itself, for Windows: the same quads, shaders and passes as the SDL_GPU one, whose D3D12
/// device costs about 40 MiB more. Thread-affine: create, render, and dispose on the same (render) thread.
/// Steady-state frames perform zero managed allocations.
/// </summary>
public sealed unsafe partial class D3D11Renderer : IRenderer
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
    private readonly PresentPacing _pacing;
    private Gpu? _gpu;
    private nint _swapChain;
    private nint _frameReady; // set when the swapchain can take another frame
    private bool _frameTaken; // waited for, and not presented yet
    private nint _backBuffer;
    private int _format;

    private nint _quadVertex, _quadPixel;
    private nint _blend, _rasterizer, _constants;
    private nint _nearestSampler, _linearSampler;
    private StructuredBuffer _quadBuffer;
    private uint _quadCapacity;
    private StructuredBuffer _transformBuffer;
    private uint _transformCapacity;

    private Texture? _atlasTexture;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    private Texture? _colorAtlasTexture;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private Texture? _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    private uint _width, _height;
    private uint _wantWidth, _wantHeight;
    private bool _needsReconfigure;
    private bool _inFrame;
    private Texture? _targetTexture; // offscreen
    private Texture? _sceneTexture;  // windowed with glass, which reads what is under it
    private uint _sceneWidth, _sceneHeight;
    private nint _download;
    private uint _downloadWidth, _downloadHeight;

    // Offscreen frames the GPU hasn't finished, so a fast loop can't queue without end.
    private readonly nint[] _frameQueries = new nint[FramesInFlight];
    private readonly bool[] _frameQueued = new bool[FramesInFlight];
    private int _frameCursor;

    private string? _lossReason;

    public string AdapterName => _gpu?.Name ?? "unknown";
    public string BackendName => "direct3d11";
    public string ProviderName => "gpu-cs";
    public string PresentModeName => _pacing.ToString();
    public string SurfaceFormatName => _format == Native.FormatBgra8 ? "B8G8R8A8Unorm" : "R8G8B8A8Unorm";
    public string? DeviceError => null;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware => _gpu?.IsSoftware ?? false;
    public bool IsOffscreen { get; }
    public bool CanBeTransparent => false;
    public bool Transparent { get; set; }
    public float Origin { get; set; }
    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;
    public bool ResizePending => _needsReconfigure;
    public uint MaxTextureSide => LargestTextureSide;
    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }
    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths { get; private set; }

    public int FramesUnfinished
    {
        get
        {
            int unfinished = 0;
            for (int i = 0; i < FramesInFlight; i++)
            {
                if (_frameQueued[i] && !IsFinished(i))
                {
                    unfinished++;
                }
            }

            return unfinished;
        }
    }

    public D3D11Renderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        if (native.Kind != NativeSurfaceKind.Win32)
        {
            throw new InvalidOperationException("D3D11Renderer draws to a Win32 window.");
        }

        _native = native;
        _pacing = pacing;
        CreateDeviceResources();
        Resize(pixelWidth, pixelHeight);
    }

    private D3D11Renderer(int pixelWidth, int pixelHeight)
    {
        IsOffscreen = true;
        CreateDeviceResources();
        Resize(pixelWidth, pixelHeight);
    }

    public static D3D11Renderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private static readonly Lock DeviceLock = new();
    private static readonly Stack<Gpu> FreeOffscreenDevices = new();
    private static Task<Gpu>? s_startedDevice;

    /// <summary>
    /// Starts making the device the first renderer will use, on a thread of its own, beside the app's fonts and window.
    /// </summary>
    public static void StartDevice() => s_startedDevice ??= Task.Run(Native.MakeDevice);

    private static Gpu TakeDevice(bool offscreen)
    {
        if (offscreen)
        {
            lock (DeviceLock)
            {
                if (FreeOffscreenDevices.TryPop(out Gpu? reused))
                {
                    return reused;
                }
            }
        }

        return Interlocked.Exchange(ref s_startedDevice, null)?.GetAwaiter().GetResult() ?? Native.MakeDevice();
    }

    // ---- Glyphs and images -------------------------

    private void CreateAtlas(ref Texture? atlas, int size, int format)
    {
        ReleaseTexture(ref atlas);
        atlas = CreateTexture2D((uint)size, (uint)size, 1, format, target: false);
    }

    private void SyncAtlases(GlyphCache? cache, ImageCache? images)
    {
        if (cache != null)
        {
            AtlasPage gray = cache.Gray;
            bool isNew = !ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion;
            _atlasSource = cache;
            _atlasVersion = gray.Version;
            SyncAtlas(ref _atlasTexture, gray, isNew, Native.FormatR8);
            if (cache.Color is { } color)
            {
                bool isNewColor = !ReferenceEquals(color, _colorAtlasSource) || color.Version != _colorAtlasVersion;
                _colorAtlasSource = color;
                _colorAtlasVersion = color.Version;
                SyncAtlas(ref _colorAtlasTexture, color, isNewColor, Native.FormatBgra8);
            }
        }

        if (images?.Page is { } page && (page.UsedHeight > 0 || _imageAtlasSource != null))
        {
            bool isNew = !ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion;
            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            SyncAtlas(ref _imageAtlasTexture, page, isNew, Native.FormatRgba8);
        }
    }

    private void SyncAtlas(ref Texture? texture, AtlasPage page, bool isNew, int format)
    {
        bool dirty = page.TryTakeDirty(out int x, out int y, out int width, out int height);
        if (isNew)
        {
            CreateAtlas(ref texture, page.Size, format);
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

        int rowBytes = page.Size * page.BytesPerPixel;
        var box = new Native.Box
        {
            Left = (uint)x,
            Top = (uint)y,
            Right = (uint)(x + width),
            Bottom = (uint)(y + height),
            Back = 1,
        };
        fixed (byte* pixels = page.Pixels)
        {
            Upload(texture!.Resource, box, pixels + (y * rowBytes) + (x * page.BytesPerPixel), (uint)rowBytes);
        }

        AtlasUploadBytes += (long)width * height * page.BytesPerPixel;
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        int before = QuadBufferGrowths;
        EnsureQuadCapacity(quadCapacity);
        QuadBufferGrowths = before;
        SyncAtlases(glyphs, images);
    }

    // ---- A frame -----------------------------------

    // Finds the glass, and what under it has to be blurred again. True when a window's frame must be drawn into a
    // texture first, as a swapchain's buffer can't be read.
    private bool PlanGlass(Scene.Scene scene, ColorF clear, float scale, out int segments)
    {
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<GlassPrimitive> glasses = scene.Glasses;
        segments = 0;
        LastBackdropBlurs = 0;
        LastBackdropSegments = 0;
        if (glasses.Length == 0 || quads.Length == 0)
        {
            return false;
        }

        bool useSceneTarget = false;
        EnsureGlassCapacity(glasses.Length);
        glasses.CopyTo(_glassUpload);
        for (int i = 0; i < glasses.Length; i++)
        {
            _glassUpload[i].Look.Z = -1;
        }

        EnsureBackdropTextures();
        segments = PlanBackdrops(quads, scene.Transforms, glasses);
        for (int index = 0; index < segments; index++)
        {
            ref Segment segment = ref _segments[index];
            Regions regions = RegionsOf(segment, scale);
            ulong hash = BackdropHash(
                quads, scene.Transforms, scene.LiquidShapes, segment, regions, scale, clear);
            segment.Reused = _layerValid[segment.Layer] && _layerHash[segment.Layer] == hash;
            _layerHash[segment.Layer] = hash;
            _layerValid[segment.Layer] = true;
            if (segment.Reused)
            {
                continue;
            }

            if (!IsOffscreen && !useSceneTarget)
            {
                EnsureSceneTexture();
                useSceneTarget = true;
            }

            PrepareBlur(index, regions);
            LastBackdropBlurs++;
        }

        LastBackdropSegments = segments;
        return useSceneTarget;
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
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        EnsureLiquidCapacity(scene.LiquidShapes.Length);
        SyncAtlases(glyphs, images);
        bool useSceneTarget = PlanGlass(scene, clear, scale, out int segments);

        UploadBuffer(_quadBuffer, quads);
        UploadBuffer(_transformBuffer, transforms.Length > 1 ? transforms : default);
        UploadBuffer(_liquidBuffer, scene.LiquidShapes);
        if (quads.Length > 0)
        {
            UploadBuffer<GlassPrimitive>(_glassBuffer, _glassUpload.AsSpan(0, scene.Glasses.Length));
        }

        Texture? mainTexture = useSceneTarget ? _sceneTexture : _targetTexture;
        nint mainTarget = mainTexture?.Targets[0] ?? _backBuffer;
        int passes = PlanPasses(quads, scene.Layers, segments);
        LastLayers = scene.Layers.Length;
        LastPasses = passes;
        for (int index = 0; index < passes; index++)
        {
            Pass pass = _passes[index];
            DrawPass(pass, quads, mainTarget, clear, scale);
            if (pass.Backdrop >= 0 && !_segments[pass.Backdrop].Reused)
            {
                EncodeBackdrop(mainTexture!, pass.Backdrop, RegionsOf(_segments[pass.Backdrop], scale));
            }
        }

        if (IsOffscreen)
        {
            QueueOffscreenFrame();
            return;
        }

        if (useSceneTarget)
        {
            CopySceneToWindow();
        }

        beforePresent?.Invoke();
        Present();
    }

    private void DrawPass(in Pass pass, ReadOnlySpan<QuadPrimitive> quads, nint mainTarget, ColorF clear, float scale)
    {
        if (!pass.Clear && pass.End <= pass.Start)
        {
            return;
        }

        SetTarget(pass.Target == 0 ? mainTarget : _layerTextures[pass.Target]!.Targets[0]);
        SetViewport(_width, _height);
        if (pass.Target == 0)
        {
            SetScissor(0, 0, (int)_width, (int)_height);
            if (pass.Clear)
            {
                ClearTarget(mainTarget, clear);
            }
        }
        else
        {
            LayerScissor(quads[pass.Area], scale, out int x, out int y, out int width, out int height);
            SetScissor(x, y, x + width, y + height);
            if (pass.Clear && width > 0 && height > 0)
            {
                SetProgram(_clearVertex, _clearPixel, blend: false, Native.TriangleList);
                Draw(3, 1);
            }
        }

        if (pass.End > pass.Start)
        {
            DrawQuads(pass, scale);
        }
    }

    private void DrawQuads(in Pass pass, float scale)
    {
        var globals = new Globals
        {
            ViewportWidth = _width,
            ViewportHeight = _height,
            Scale = scale,
            FirstQuad = (uint)pass.Start,
            OriginX = Origin,
            OriginY = Origin,
        };
        SetConstants(&globals, (uint)sizeof(Globals));
        SetProgram(_quadVertex, _quadPixel, blend: true, Native.TriangleStrip);
        nint* vertexViews = stackalloc nint[2] { _quadBuffer.Read, _transformBuffer.Read };
        VertexResources(vertexViews, 2);
        const int PixelViews = 9;
        nint* pixelViews = stackalloc nint[PixelViews]
        {
            _atlasTexture!.Read,
            _colorAtlasTexture!.Read,
            _imageAtlasTexture!.Read,
            _backdropTexture!.Read,
            LayerSource(pass.Target).Read,
            _quadBuffer.Read,
            _transformBuffer.Read,
            _glassBuffer.Read,
            _liquidBuffer.Read,
        };
        PixelResources(0, pixelViews, PixelViews);
        const int Samplers = 5;
        nint* samplers = stackalloc nint[Samplers]
        {
            _nearestSampler, _nearestSampler, _nearestSampler, _linearSampler, _nearestSampler,
        };
        PixelSamplers(samplers, Samplers);
        Draw(4, (uint)(pass.End - pass.Start));
    }

    public void ForceDeviceLoss() => _lossReason = "forced";

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        ReleaseDeviceResources();
        _lossReason = null;
        CreateDeviceResources();
        _needsReconfigure = true;
    }

    public void Dispose() => ReleaseDeviceResources();
}
