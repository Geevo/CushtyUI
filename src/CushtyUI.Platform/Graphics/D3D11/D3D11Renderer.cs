using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.D3D11;

/// <summary>
/// The renderer on D3D11 itself, for Windows: the same quads, shaders and passes as the SDL_GPU one, whose D3D12
/// device costs about 40 MiB more. Thread-affine: create, render, and dispose on the same (render) thread.
/// Steady-state frames perform zero managed allocations.
/// </summary>
internal sealed unsafe partial class D3D11Renderer : IRenderer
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
    private WindowComposition? _composition; // shows the frames of a window that is seen through
    private readonly PresentPacing _pacing;
    private readonly FramePlan _plan = new();
    private Gpu? _gpu;
    private AdapterUse _gpuUse; // what _gpu was asked for as
    private nint _swapChain;
    private nint _frameReady; // set when the swapchain can take another frame
    private bool _frameTaken; // waited for, and not presented yet
    private uint _swapChainFlags;
    private bool _tears;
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
    private bool _hasBlockImages; // the current frame can switch textures between image quads
    private Texture? _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;
    private int _imageAtlasSize;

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
    public string ProviderName => "CushtyUI";
    public string PresentModeName => _pacing.ToString();
    public string SurfaceFormatName => _format == Native.FormatBgra8 ? "B8G8R8A8Unorm" : "R8G8B8A8Unorm";
    public string? DeviceError => null;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware => _gpu?.IsSoftware ?? false;

    /// <summary>Every device at the feature level asked for reads them.</summary>
    public uint LargestBlockImage => LargestTextureSide;

    public bool IsOffscreen { get; }
    public bool CanBeTransparent => _native.SeeThrough;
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
        Start(pixelWidth, pixelHeight);
    }

    private D3D11Renderer(int pixelWidth, int pixelHeight)
    {
        IsOffscreen = true;
        Start(pixelWidth, pixelHeight);
    }

    // The swapchain is made here rather than with the first frame, so that a window D3D11 can't draw to is known while
    // another renderer can still take it. That needs this one's swapchain gone from the window, so a failure lets go of
    // all that was made.
    private void Start(int pixelWidth, int pixelHeight)
    {
        try
        {
            CreateDeviceResources(AdapterUse.Display);
            Resize(pixelWidth, pixelHeight);
            ConfigureTarget();
            if (Environment.GetEnvironmentVariable("CUSHTY_TEST_D3D11_FAILS") == "window")
            {
                throw new InvalidOperationException("CUSHTY_TEST_D3D11_FAILS=window");
            }
        }
        catch (Exception error)
        {
            _lossReason ??= error.Message; // its device isn't one to use again
            ReleaseDeviceResources();
            throw;
        }
    }

    public static D3D11Renderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private static readonly Lock DeviceLock = new();
    private static readonly Stack<Gpu> FreeOffscreenDevices = new();
    private static Task<Gpu>? s_startedDevice;
    private static int s_offscreenDevicesCreated;

    internal static int OffscreenDeviceCount => Volatile.Read(ref s_offscreenDevicesCreated);

    /// <summary>
    /// Starts making the device the first renderer will use, on a thread of its own, beside the app's fonts and window.
    /// </summary>
    public static Task StartDevice() => s_startedDevice ??= Task.Run(() => Native.MakeDevice(AdapterUse.Display));

    private static Gpu TakeDevice(bool offscreen, AdapterUse use)
    {
        // After a loss the device is always a new one, on the adapter asked for.
        if (use != AdapterUse.Display)
        {
            return Native.MakeDevice(use);
        }

        while (offscreen && TryTakePooled(out Gpu? pooled))
        {
            if (!pooled.IsLost)
            {
                return pooled;
            }

            pooled.Release();
        }

        Gpu? started = Interlocked.Exchange(ref s_startedDevice, null)?.GetAwaiter().GetResult();
        if (started != null)
        {
            return started;
        }

        if (offscreen)
        {
            Interlocked.Increment(ref s_offscreenDevicesCreated);
        }

        return Native.MakeDevice(use);
    }

    private static bool TryTakePooled([NotNullWhen(true)] out Gpu? gpu)
    {
        lock (DeviceLock)
        {
            return FreeOffscreenDevices.TryPop(out gpu);
        }
    }

    /// <summary>Lets go of the devices kept for the next picture drawn off screen, which then makes its own.</summary>
    public static void ReleaseSpareDevices()
    {
        while (TryTakePooled(out Gpu? spare))
        {
            spare.Release();
        }
    }

    // ---- Glyphs and images -------------------------

    private void CreateAtlas(ref Texture? atlas, int size, int format)
    {
        MakeTexture(ref atlas, (uint)size, (uint)size, 1, format, target: false);
        atlas!.Size = (uint)size;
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
            if (page.Size < _imageAtlasSize)
            {
                // Only at rest: the driver still holds what the pictures were copied to the GPU through. It's asked
                // before the smaller page is copied there: asked after that, it keeps one of the blocks.
                ClearState();
                _imageAtlasTexture?.Release();
                Flush();
                TrimDriver();
            }

            _imageAtlasSize = page.Size;
            SyncAtlas(ref _imageAtlasTexture, page, isNew, Native.FormatRgba8);
        }
    }

    private void SyncAtlas(ref Texture? texture, AtlasPage page, bool isNew, int format)
    {
        Texture? smaller = isNew && texture?.Page == page && texture.Taken == page.Taken ? texture : null;
        bool dirty = page.TryTakeDirty(out int x, out int y, out int width, out int height);
        if (smaller != null)
        {
            // The page grew: what this texture has is copied on the GPU, and only what changed is sent.
            texture = null;
            CreateAtlas(ref texture, page.Size, format);
            CopyTo(texture!.Resource, smaller.Resource, smaller.Size, smaller.Size);
            smaller.Release();
        }
        else if (isNew)
        {
            CreateAtlas(ref texture, page.Size, format);
            (x, y, width, height) = (0, 0, page.Size, page.UsedHeight);
        }
        else if (!dirty)
        {
            return;
        }

        (texture!.Page, texture.Taken) = (page, page.Taken);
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
            Upload(texture.Resource, box, pixels + (y * rowBytes) + (x * page.BytesPerPixel), (uint)rowBytes);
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

    // Changes when a glyph or an image may have moved in its atlas.
    private ulong AtlasVersions =>
        ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion;

    // True when the main target must be a texture of its own, as a blur reads it and a swapchain's can't be read.
    private bool PlanFrame(Scene.Scene scene, ColorF clear, float scale)
    {
        if (_surfaces != null || scene.Surfaces is { Count: > 0 })
        {
            _surfaces ??= new(() => new Surface(this));
            if (_surfaces.Update(scene.Surfaces))
            {
                _plan.ForgetBackdrops();
                _overDrawn?.Forget();
            }
        }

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
        if (LayerHook.Drawing is { } layers
            && layers.EndFrame(this, scene, in clear, scale, glyphs, images, beforePresent))
        {
            return;
        }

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
        _hasBlockImages = BlockTextures.Prepare(scene) > 0;
        bool useSceneTarget = PlanFrame(scene, clear, scale);

        UploadBuffer(_quadBuffer, quads);
        UploadBuffer(_transformBuffer, transforms.Length > 1 ? transforms : default);
        UploadBuffer(_liquidBuffer, scene.LiquidShapes);
        UploadBuffer(_glassBuffer, _plan.Glasses);

        Texture? mainTexture = useSceneTarget ? _sceneTexture : _targetTexture;
        nint mainTarget = mainTexture?.Targets[0] ?? _backBuffer;
        LastLayers = scene.Layers.Length;
        for (int index = 0; index < _plan.PassCount; index++)
        {
            ref readonly FramePlan.Pass pass = ref _plan.PassAt(index);
            DrawPass(pass, quads, mainTarget, clear, scale);
            if (pass.Backdrop >= 0 && !_plan.SegmentAt(pass.Backdrop).Reused)
            {
                EncodeBackdrop(mainTexture!, pass.Backdrop);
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

    private void DrawPass(
        in FramePlan.Pass pass, ReadOnlySpan<QuadPrimitive> quads, nint mainTarget, ColorF clear, float scale)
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
            _plan.LayerScissor(quads[pass.Area], out int x, out int y, out int width, out int height);
            SetScissor(x, y, x + width, y + height);
            if (pass.Clear && width > 0 && height > 0)
            {
                SetProgram(_clearVertex, _clearPixel, blend: false, Native.TriangleList);
                Draw(3, 1);
            }
        }

        if (pass.End > pass.Start)
        {
            DrawQuads(pass, scale, quads);
        }
    }

    private void DrawQuads(in FramePlan.Pass pass, float scale, ReadOnlySpan<QuadPrimitive> quads = default)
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
            pass.Surface == 0 ? _imageAtlasTexture!.Read : _surfaces![pass.Surface].Read,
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
        var runs = new ImageRuns(quads, pass.Start, pass.End, _hasBlockImages);
        int bound = 0;
        while (runs.MoveNext())
        {
            if (runs.Start > pass.Start)
            {
                globals.FirstQuad = (uint)runs.Start;
                SetConstants(&globals, (uint)sizeof(Globals));
            }

            if (runs.Image != bound)
            {
                bound = runs.Image;
                nint image = bound == 0 ? _imageAtlasTexture!.Read : BlockTextures[bound].Read;
                PixelResources(2, &image, 1);
            }

            Draw(4, (uint)(runs.End - runs.Start));
        }
    }

    public void ForceDeviceLoss() => _lossReason = "forced";

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        ReleaseDeviceResources();
        _lossReason = null;
        CreateDeviceResources(use);
        _needsReconfigure = true;
    }

    public void Dispose() => ReleaseDeviceResources();
}
