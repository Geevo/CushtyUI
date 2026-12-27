using System.Runtime.InteropServices;
using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;

namespace CushtyUI.Graphics.SdlGpu;

/// <summary>
/// SDL3 GPU (<c>SDL_GPU</c>) 2D renderer targeting D3D12 (Windows), Vulkan (Linux/Android), and Metal (macOS/iOS).
/// Thread-affine: create, render, and dispose on the same (render) thread.
/// Steady-state frames perform zero managed allocations.
/// </summary>
internal sealed unsafe partial class SdlGpuRenderer : IRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public float ViewportWidth, ViewportHeight, Scale;
        public uint FirstQuad;
        public float OriginX, OriginY, Pad2, Pad3;
    }

    private struct PendingAtlasUpload
    {
        public nint Texture;
        public AtlasPage Page;
        public int X, Y, Width, Height;
    }

    private const uint DefaultMaxTextureSide = 16384;
    private const int OffscreenFramesInFlight = 2;

    private readonly NativeSurface _native;
    private readonly PresentPacing _pacing;
    private readonly FramePlan _plan = new();
    private nint _window;
    private uint _windowProps;
    private nint _device;
    private SdlGpuShaderFormat _shaderFormat;
    private SdlGpuTextureFormat _format;
    private SdlGpuPresentMode _presentMode;
    private bool _windowClaimed;

    private nint _quadPipeline;
    private nint _nearestSampler;
    private nint _linearSampler;
    private TransferRing? _transfer;

    // GPU storage buffers
    private nint _quadBuffer;
    private uint _quadCapacity;
    private nint _transformBuffer;
    private uint _transformCapacity;

    // Glyph & image atlases
    private nint _atlasTexture;
    private int _atlasSize;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    private nint _colorAtlasTexture;
    private int _colorAtlasSize;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private nint _imageAtlasTexture;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    // Per-frame state
    private uint _width, _height;
    private uint _wantWidth, _wantHeight;
    private bool _needsReconfigure;
    private nint _frameCommandBuffer;
    private nint _swapchainTexture;
    private nint _targetTexture; // Offscreen RGBA8 render target
    private nint _sceneTexture;  // Windowed glass scratch target (swapchain is write-only in SDL_GPU)
    private uint _sceneWidth, _sceneHeight;

    // Offscreen in-flight fence ring (caps queued frames to 2, bounding memory)
    private readonly nint[] _offscreenFences = new nint[OffscreenFramesInFlight];
    private int _offscreenFenceCursor;

    // Reusable download transfer buffer for ReadPixels
    private nint _downloadBuffer;
    private uint _downloadCapacity;

    // Pending atlas uploads for the current frame (max 3: gray, color, image)
    private readonly PendingAtlasUpload[] _pendingUploads = new PendingAtlasUpload[3];
    private int _pendingUploadCount;

    private volatile string? _deviceError;
    private volatile string? _lossReason;

    public string AdapterName { get; private set; } = "unknown";
    public string BackendName { get; private set; } = "unknown";
    public string ProviderName => "SDL_GPU";
    public string PresentModeName => _presentMode.ToString();
    public string SurfaceFormatName => _format.ToString();

    public string? DeviceError => _deviceError;
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;
    public bool IsSoftware { get; private set; }
    public bool IsOffscreen { get; }
    public bool CanBeTransparent { get; private set; }
    public bool Transparent { get; set; }
    public float Origin { get; set; }

    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;
    public bool ResizePending => _needsReconfigure;
    public uint MaxTextureSide => DefaultMaxTextureSide;

    public bool GpuTimingSupported => false;
    public SampleWindow? GpuTimes { get; set; }
    public long AtlasUploadBytes { get; private set; }
    public int QuadBufferGrowths { get; private set; }

    public int FramesUnfinished
    {
        get
        {
            if (!IsOffscreen || _device == 0)
            {
                return 0;
            }

            int unfinished = 0;
            for (int i = 0; i < OffscreenFramesInFlight; i++)
            {
                nint fence = _offscreenFences[i];
                if (fence != 0 && SdlGpu.SDL_QueryGPUFence(_device, fence) == 0)
                {
                    unfinished++;
                }
            }

            return unfinished;
        }
    }

    public SdlGpuRenderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        SdlGpu.EnsureResolver();
        _native = native;
        _window = native.SdlWindow;
        if (_window == 0)
        {
            throw new InvalidOperationException("SdlGpuRenderer requires NativeSurface.SdlWindow (SDL_Window*).");
        }

        _pacing = pacing;
        CreateDeviceResources();
        Resize(pixelWidth, pixelHeight);
    }

    public static SdlGpuRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private static readonly Lock DeviceCreateLock = new();
    private static readonly Stack<nint> FreeOffscreenDevices = new();
    private static int s_offscreenDevicesCreated;

    /// <summary>Offscreen SDL_GPU devices made in this process (reused across disposed offscreen renderers).</summary>
    public static int OffscreenDeviceCount => Volatile.Read(ref s_offscreenDevicesCreated);

    // Whether the renderers hold a share of SDL's video, which SDL counts: once taken it is kept for the process, so
    // a window closing (its own share given back) never stops video under a device being made on another thread.
    private static bool s_videoHeld;

    // Why SDL's own video for the system didn't start, when it fell back to its offscreen one; said again if a device
    // then can't be made.
    private static string? s_videoFallback;

    /// <summary>
    /// Starts SDL's video, which a device needs, if no renderer has yet. On macOS it starts only on the main thread
    /// (off it, SDL falls back to a video with no Metal), so a process that makes renderers on other threads, a
    /// test runner's, calls this on its main thread first.
    /// </summary>
    public static void StartVideo()
    {
        SdlGpu.EnsureResolver();
        lock (DeviceCreateLock)
        {
            EnsureSdlVideoLocked();
        }
    }

    private static void EnsureSdlVideoLocked()
    {
        if (s_videoHeld)
        {
            return;
        }

        if (SdlGpu.SDL_InitSubSystem(SdlGpu.InitVideo) != 0)
        {
            s_videoHeld = true;
            return;
        }

        s_videoFallback = SdlGpu.GetError();

        // Headless Linux/CI with no display server: fall back to SDL's offscreen video driver.
        byte[] hintName = Encoding.UTF8.GetBytes("SDL_VIDEO_DRIVER\0");
        byte[] hintVal = Encoding.UTF8.GetBytes("offscreen\0");
        fixed (byte* namePtr = hintName)
        fixed (byte* valPtr = hintVal)
        {
            SdlGpu.SDL_SetHint(namePtr, valPtr);
        }

        if (SdlGpu.SDL_InitSubSystem(SdlGpu.InitVideo) == 0)
        {
            throw new InvalidOperationException("SDL_InitSubSystem(VIDEO) failed: " + SdlGpu.GetError());
        }

        s_videoHeld = true;
    }

    private static Task<nint>? s_startedDevice;

    /// <summary>
    /// Starts making the D3D12 device a window's renderer will use, on a thread of its own, so the driver starts while
    /// the app loads its fonts and opens its window; the first renderer made takes it. Nothing where SDL won't use
    /// D3D12.
    /// </summary>
    public static Task? StartDevice()
    {
        if (WillUseD3D12() && s_startedDevice == null)
        {
            s_startedDevice = Task.Run(D3D12DeviceHold.Make);
        }

        return s_startedDevice;
    }

    private static bool WillUseD3D12()
    {
        string? driver = Environment.GetEnvironmentVariable("CUSHTY_SDL_GPU_DRIVER");
        return OperatingSystem.IsWindows() && (string.IsNullOrEmpty(driver) || driver == "direct3d12");
    }

    private static nint? TakeStartedDevice()
    {
        Task<nint>? started = Interlocked.Exchange(ref s_startedDevice, null);
        return started?.GetAwaiter().GetResult();
    }

    private static nint CreateGpuDevice()
    {
        lock (DeviceCreateLock)
        {
            EnsureSdlVideoLocked();
            uint props = SdlGpu.SDL_CreateProperties();
            try
            {
                SetBoolProp(props, "SDL.gpu.device.create.shaders.dxil", true);
                SetBoolProp(props, "SDL.gpu.device.create.shaders.spirv", true);
                SetBoolProp(props, "SDL.gpu.device.create.shaders.msl", true);
                bool debug = Environment.GetEnvironmentVariable("CUSHTY_GPU_DEBUG") == "1";
                SetBoolProp(props, "SDL.gpu.device.create.debugmode", debug);
                SetBoolProp(props, "SDL.gpu.device.create.preferlowpower", false);

                string? driverOverride = Environment.GetEnvironmentVariable("CUSHTY_SDL_GPU_DRIVER");
                if (!string.IsNullOrEmpty(driverOverride))
                {
                    SetStringProp(props, "SDL.gpu.device.create.name", driverOverride);
                }

                nint held = TakeStartedDevice() ?? (WillUseD3D12() ? D3D12DeviceHold.Make() : 0);
                nint device = SdlGpu.SDL_CreateGPUDeviceWithProperties(props);
                D3D12DeviceHold.Release(held);
                if (device == 0)
                {
                    throw new InvalidOperationException(NoDevice(SdlGpu.GetError()));
                }

                return device;
            }
            finally
            {
                SdlGpu.SDL_DestroyProperties(props);
            }
        }
    }

    private static string NoDevice(string error)
    {
        string message = "SDL_CreateGPUDeviceWithProperties failed: " + error;
        if (s_videoFallback == null)
        {
            return message;
        }

        string where = OperatingSystem.IsMacOS()
            ? " On macOS it starts only on the main thread: call SdlGpuRenderer.StartVideo() there first."
            : "";
        return $"{message} SDL's video for this system didn't start ({s_videoFallback}), so its offscreen one was"
            + $" used, which may have no GPU backend.{where}";
    }

    private static nint RentOffscreenDevice()
    {
        lock (DeviceCreateLock)
        {
            if (FreeOffscreenDevices.TryPop(out nint reused))
            {
                return reused;
            }
        }

        nint created = CreateGpuDevice();
        Interlocked.Increment(ref s_offscreenDevicesCreated);
        return created;
    }

    private static void ReturnOffscreenDevice(nint device)
    {
        lock (DeviceCreateLock)
        {
            FreeOffscreenDevices.Push(device);
        }
    }

    private SdlGpuRenderer(int pixelWidth, int pixelHeight)
    {
        SdlGpu.EnsureResolver();
        IsOffscreen = true;
        _pacing = PresentPacing.Fifo;
        CreateDeviceResources();
        Resize(pixelWidth, pixelHeight);
    }

    private void CreateDeviceResources()
    {
        _device = IsOffscreen ? RentOffscreenDevice() : CreateGpuDevice();

        BackendName = Marshal.PtrToStringUTF8((nint)SdlGpu.SDL_GetGPUDeviceDriver(_device)) ?? "unknown";
        uint devProps = SdlGpu.SDL_GetGPUDeviceProperties(_device);
        AdapterName = GetStringProp(devProps, "SDL.gpu.device.name") ?? BackendName;
        IsSoftware = AdapterName.Contains("Basic Render Driver", StringComparison.OrdinalIgnoreCase)
            || AdapterName.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
            || AdapterName.Contains("lavapipe", StringComparison.OrdinalIgnoreCase)
            || AdapterName.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase);

        _shaderFormat = SdlGpuShaders.PickFormat(SdlGpu.SDL_GetGPUShaderFormats(_device));

        if (IsOffscreen)
        {
            _format = SdlGpuTextureFormat.R8G8B8A8Unorm;
            _presentMode = SdlGpuPresentMode.Vsync;
        }
        else
        {
            if (SdlGpu.SDL_ClaimWindowForGPUDevice(_device, _window) == 0)
            {
                throw new InvalidOperationException("SDL_ClaimWindowForGPUDevice failed: " + SdlGpu.GetError());
            }

            _windowClaimed = true;
            _windowProps = SdlGpu.SDL_GetWindowProperties(_window);
            _presentMode = PickPresentMode(_pacing);
            if (_presentMode != SdlGpuPresentMode.Vsync)
            {
                SdlGpu.SDL_SetGPUSwapchainParameters(
                    _device, _window, SdlGpuSwapchainComposition.Sdr, _presentMode);
            }

            _format = SdlGpu.SDL_GetGPUSwapchainTextureFormat(_device, _window);
            CanBeTransparent = _native.Kind == NativeSurfaceKind.Wayland;
        }

        CreateSamplers();
        CreateQuadPipeline();
        _transfer = new TransferRing(_device, tightRows: BackendName == "metal");
        CreateLayerBasics();
        CreateBackdropBasics();
        CreateAtlas(1);
        CreateColorAtlas(1);
        CreateImageAtlas(1);
        EnsureTransformCapacity(16);
        EnsureQuadCapacity(256);
    }

    private SdlGpuPresentMode PickPresentMode(PresentPacing pacing)
    {
        SdlGpuPresentMode wanted = pacing switch
        {
            PresentPacing.Mailbox => SdlGpuPresentMode.Mailbox,
            PresentPacing.Immediate => SdlGpuPresentMode.Immediate,
            _ => SdlGpuPresentMode.Vsync,
        };
        if (wanted != SdlGpuPresentMode.Vsync
            && SdlGpu.SDL_WindowSupportsGPUPresentMode(_device, _window, wanted) != 0)
        {
            return wanted;
        }

        return SdlGpuPresentMode.Vsync;
    }

    private void CreateSamplers()
    {
        var nearest = new SdlGpuSamplerCreateInfo
        {
            MinFilter = SdlGpuFilter.Nearest,
            MagFilter = SdlGpuFilter.Nearest,
            MipmapMode = SdlGpuSamplerMipmapMode.Nearest,
            AddressModeU = SdlGpuSamplerAddressMode.ClampToEdge,
            AddressModeV = SdlGpuSamplerAddressMode.ClampToEdge,
            AddressModeW = SdlGpuSamplerAddressMode.ClampToEdge,
            MaxAnisotropy = 1,
            MinLod = 0,
            MaxLod = 32,
        };
        _nearestSampler = SdlGpu.SDL_CreateGPUSampler(_device, &nearest);

        var linear = new SdlGpuSamplerCreateInfo
        {
            MinFilter = SdlGpuFilter.Linear,
            MagFilter = SdlGpuFilter.Linear,
            MipmapMode = SdlGpuSamplerMipmapMode.Nearest,
            AddressModeU = SdlGpuSamplerAddressMode.ClampToEdge,
            AddressModeV = SdlGpuSamplerAddressMode.ClampToEdge,
            AddressModeW = SdlGpuSamplerAddressMode.ClampToEdge,
            MaxAnisotropy = 1,
            MinLod = 0,
            MaxLod = 32,
        };
        _linearSampler = SdlGpu.SDL_CreateGPUSampler(_device, &linear);
    }

    private void CreateQuadPipeline()
    {
        nint vertexShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "quad", SdlGpuShaderStage.Vertex,
            numSamplers: 0, numStorageBuffers: 2, numUniformBuffers: 1);
        nint fragmentShader = SdlGpuShaders.CreateShader(
            _device, _shaderFormat, "quad", SdlGpuShaderStage.Fragment,
            numSamplers: 5, numStorageBuffers: 4, numUniformBuffers: 1);
        try
        {
            var colorTarget = new SdlGpuColorTargetDescription
            {
                Format = _format,
                BlendState = new SdlGpuColorTargetBlendState
                {
                    SrcColorBlendFactor = SdlGpuBlendFactor.One,
                    DstColorBlendFactor = SdlGpuBlendFactor.OneMinusSrcAlpha,
                    ColorBlendOp = SdlGpuBlendOp.Add,
                    SrcAlphaBlendFactor = SdlGpuBlendFactor.One,
                    DstAlphaBlendFactor = SdlGpuBlendFactor.OneMinusSrcAlpha,
                    AlphaBlendOp = SdlGpuBlendOp.Add,
                    ColorWriteMask = SdlGpuColorComponentFlags.All,
                    EnableBlend = 1,
                    EnableColorWriteMask = 0,
                },
            };
            var pipelineInfo = new SdlGpuGraphicsPipelineCreateInfo
            {
                VertexShader = vertexShader,
                FragmentShader = fragmentShader,
                PrimitiveType = SdlGpuPrimitiveType.TriangleStrip,
                RasterizerState = new SdlGpuRasterizerState
                {
                    FillMode = SdlGpuFillMode.Fill,
                    CullMode = SdlGpuCullMode.None,
                    FrontFace = SdlGpuFrontFace.CounterClockwise,
                },
                MultisampleState = new SdlGpuMultisampleState
                {
                    SampleCount = SdlGpuSampleCount.Count1,
                },
                TargetInfo = new SdlGpuGraphicsPipelineTargetInfo
                {
                    ColorTargetDescriptions = &colorTarget,
                    NumColorTargets = 1,
                },
            };
            _quadPipeline = SdlGpu.SDL_CreateGPUGraphicsPipeline(_device, &pipelineInfo);
            if (_quadPipeline == 0)
            {
                throw new InvalidOperationException(
                    "SDL_CreateGPUGraphicsPipeline(quad) failed: " + SdlGpu.GetError());
            }
        }
        finally
        {
            SdlGpu.SDL_ReleaseGPUShader(_device, vertexShader);
            SdlGpu.SDL_ReleaseGPUShader(_device, fragmentShader);
        }
    }

    private nint CreateTexture2D(
        uint width, uint height, uint layers, SdlGpuTextureFormat format, SdlGpuTextureUsageFlags usage)
    {
        var info = new SdlGpuTextureCreateInfo
        {
            Type = layers > 1 ? SdlGpuTextureType.Texture2DArray : SdlGpuTextureType.Texture2D,
            Format = format,
            Usage = usage,
            Width = Math.Max(1u, width),
            Height = Math.Max(1u, height),
            LayerCountOrDepth = Math.Max(1u, layers),
            NumLevels = 1,
            SampleCount = SdlGpuSampleCount.Count1,
        };
        nint texture = SdlGpu.SDL_CreateGPUTexture(_device, &info);
        if (texture == 0)
        {
            throw new InvalidOperationException("SDL_CreateGPUTexture failed: " + SdlGpu.GetError());
        }

        return texture;
    }

    private nint CreateStorageBuffer(uint byteSize)
    {
        var info = new SdlGpuBufferCreateInfo
        {
            Usage = SdlGpuBufferUsageFlags.GraphicsStorageRead,
            Size = Math.Max(16u, byteSize),
        };
        nint buffer = SdlGpu.SDL_CreateGPUBuffer(_device, &info);
        if (buffer == 0)
        {
            throw new InvalidOperationException("SDL_CreateGPUBuffer failed: " + SdlGpu.GetError());
        }

        return buffer;
    }

    private void CreateAtlas(int size)
    {
        ReleaseTexture(ref _atlasTexture);
        _atlasTexture = CreateTexture2D(
            (uint)size, (uint)size, 1, SdlGpuTextureFormat.R8Unorm, SdlGpuTextureUsageFlags.Sampler);
        _atlasSize = size;
    }

    private void CreateColorAtlas(int size)
    {
        ReleaseTexture(ref _colorAtlasTexture);
        _colorAtlasTexture = CreateTexture2D(
            (uint)size, (uint)size, 1, SdlGpuTextureFormat.B8G8R8A8Unorm, SdlGpuTextureUsageFlags.Sampler);
        _colorAtlasSize = size;
    }

    private void CreateImageAtlas(int size)
    {
        ReleaseTexture(ref _imageAtlasTexture);
        _imageAtlasTexture = CreateTexture2D(
            (uint)size, (uint)size, 1, SdlGpuTextureFormat.R8G8B8A8Unorm, SdlGpuTextureUsageFlags.Sampler);
    }

    private void QueueAtlasSync(GlyphCache? cache, ImageCache? images)
    {
        _pendingUploadCount = 0;
        if (cache != null)
        {
            AtlasPage gray = cache.Gray;
            if (!ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion)
            {
                _atlasSource = cache;
                _atlasVersion = gray.Version;
                CreateAtlas(gray.Size);
                gray.TryTakeDirty(out _, out _, out _, out _);
                QueueUpload(_atlasTexture, gray, 0, 0, gray.Size, gray.UsedHeight);
            }
            else if (gray.TryTakeDirty(out int x, out int y, out int width, out int height))
            {
                QueueUpload(_atlasTexture, gray, x, y, width, height);
            }

            AtlasPage? color = cache.Color;
            if (color != null)
            {
                if (!ReferenceEquals(color, _colorAtlasSource) || color.Version != _colorAtlasVersion)
                {
                    _colorAtlasSource = color;
                    _colorAtlasVersion = color.Version;
                    CreateColorAtlas(color.Size);
                    color.TryTakeDirty(out _, out _, out _, out _);
                    QueueUpload(_colorAtlasTexture, color, 0, 0, color.Size, color.UsedHeight);
                }
                else if (color.TryTakeDirty(out int x, out int y, out int width, out int height))
                {
                    QueueUpload(_colorAtlasTexture, color, x, y, width, height);
                }
            }
        }

        AtlasPage? imagePage = images?.Page;
        if (imagePage != null)
        {
            if (!ReferenceEquals(imagePage, _imageAtlasSource) || imagePage.Version != _imageAtlasVersion)
            {
                if (imagePage.UsedHeight > 0 || _imageAtlasSource != null)
                {
                    _imageAtlasSource = imagePage;
                    _imageAtlasVersion = imagePage.Version;
                    CreateImageAtlas(imagePage.Size);
                    imagePage.TryTakeDirty(out _, out _, out _, out _);
                    QueueUpload(_imageAtlasTexture, imagePage, 0, 0, imagePage.Size, imagePage.UsedHeight);
                }
            }
            else if (imagePage.TryTakeDirty(out int x, out int y, out int width, out int height))
            {
                QueueUpload(_imageAtlasTexture, imagePage, x, y, width, height);
            }
        }
    }

    private void QueueUpload(nint texture, AtlasPage page, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        _pendingUploads[_pendingUploadCount++] = new PendingAtlasUpload
        {
            Texture = texture,
            Page = page,
            X = x,
            Y = y,
            Width = width,
            Height = height,
        };
        AtlasUploadBytes += (long)width * height * page.BytesPerPixel;
    }

    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        int before = QuadBufferGrowths;
        EnsureQuadCapacity(quadCapacity);
        QuadBufferGrowths = before;
        QueueAtlasSync(glyphs, images);
        if (_pendingUploadCount == 0)
        {
            return;
        }

        uint totalBytes = PendingAtlasTransferBytes();
        TransferRing transfer = _transfer!;
        transfer.BeginFrame(totalBytes);
        uint* offsets = stackalloc uint[3];
        uint* pitches = stackalloc uint[3];
        for (int i = 0; i < _pendingUploadCount; i++)
        {
            ref PendingAtlasUpload upload = ref _pendingUploads[i];
            offsets[i] = transfer.StageTextureRect(
                upload.Page.Pixels, upload.Page.Size, upload.Page.BytesPerPixel,
                upload.X, upload.Y, upload.Width, upload.Height, out pitches[i]);
        }

        transfer.EndFrame();
        nint cmd = SdlGpu.SDL_AcquireGPUCommandBuffer(_device);
        nint copyPass = SdlGpu.SDL_BeginGPUCopyPass(cmd);
        for (int i = 0; i < _pendingUploadCount; i++)
        {
            RecordAtlasUpload(copyPass, transfer.BufferHandle, in _pendingUploads[i], offsets[i], pitches[i]);
        }

        SdlGpu.SDL_EndGPUCopyPass(copyPass);
        SdlGpu.SDL_SubmitGPUCommandBuffer(cmd);
        _pendingUploadCount = 0;
    }

    private uint PendingAtlasTransferBytes()
    {
        uint total = 0;
        for (int i = 0; i < _pendingUploadCount; i++)
        {
            ref PendingAtlasUpload upload = ref _pendingUploads[i];
            total = TransferRing.AlignUp(total, 512);
            uint rowBytes = _transfer!.RowPitch(upload.Width, upload.Page.BytesPerPixel);
            total += rowBytes * (uint)upload.Height;
        }

        return total;
    }

    private static void RecordAtlasUpload(
        nint copyPass, nint transferBuffer, in PendingAtlasUpload upload, uint offset, uint pixelsPerRow)
    {
        var source = new SdlGpuTextureTransferInfo
        {
            TransferBuffer = transferBuffer,
            Offset = offset,
            PixelsPerRow = pixelsPerRow,
            RowsPerLayer = (uint)upload.Height,
        };
        var dest = new SdlGpuTextureRegion
        {
            Texture = upload.Texture,
            MipLevel = 0,
            Layer = 0,
            X = (uint)upload.X,
            Y = (uint)upload.Y,
            Z = 0,
            Width = (uint)upload.Width,
            Height = (uint)upload.Height,
            Depth = 1,
        };
        SdlGpu.SDL_UploadToGPUTexture(copyPass, &source, &dest, cycle: 0);
    }

    private void EnsureQuadCapacity(int count)
    {
        if ((uint)count <= _quadCapacity)
        {
            return;
        }

        uint capacity = Math.Max(256u, _quadCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_quadCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        ReleaseBuffer(ref _quadBuffer);
        _quadCapacity = capacity;
        _quadBuffer = CreateStorageBuffer(capacity * QuadPrimitive.SizeInBytes);
    }

    private void EnsureTransformCapacity(int count)
    {
        if ((uint)count <= _transformCapacity)
        {
            return;
        }

        uint capacity = Math.Max(16u, _transformCapacity);
        while (capacity < (uint)count)
        {
            capacity *= 2;
        }

        if (_transformCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        ReleaseBuffer(ref _transformBuffer);
        _transformCapacity = capacity;
        _transformBuffer = CreateStorageBuffer(capacity * TransformPrimitive.SizeInBytes);
    }

    private void EnsureSceneTexture()
    {
        uint width = _plan.Room.For(_sceneWidth, _width, MaxTextureSide);
        uint height = _plan.Room.For(_sceneHeight, _height, MaxTextureSide);
        if (_sceneTexture != 0 && _sceneWidth == width && _sceneHeight == height)
        {
            return;
        }

        ReleaseTexture(ref _sceneTexture);
        _sceneWidth = width;
        _sceneHeight = height;
        _sceneTexture = CreateTexture2D(
            width, height, 1, _format,
            SdlGpuTextureUsageFlags.ColorTarget | SdlGpuTextureUsageFlags.Sampler);
    }

    public void Resize(int pixelWidth, int pixelHeight)
    {
        uint width = Math.Min((uint)Math.Max(0, pixelWidth), MaxTextureSide);
        uint height = Math.Min((uint)Math.Max(0, pixelHeight), MaxTextureSide);
        bool alreadyAtSize = width == _width && height == _height;
        if (width == _wantWidth && height == _wantHeight && (_needsReconfigure || alreadyAtSize))
        {
            return;
        }

        _wantWidth = width;
        _wantHeight = height;
        if (_frameCommandBuffer == 0)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private void ConfigureTarget()
    {
        _needsReconfigure = false;
        _width = Math.Min(_wantWidth, MaxTextureSide);
        _height = Math.Min(_wantHeight, MaxTextureSide);
        if (!IsOffscreen)
        {
            if (OperatingSystem.IsWindows() && _windowProps != 0 && _width > 0 && _height > 0)
            {
                fixed (byte* widthKey = "SDL.gpu.d3d12.swapchain.width\0"u8)
                fixed (byte* heightKey = "SDL.gpu.d3d12.swapchain.height\0"u8)
                {
                    SdlGpu.SDL_SetNumberProperty(_windowProps, widthKey, _width);
                    SdlGpu.SDL_SetNumberProperty(_windowProps, heightKey, _height);
                }
            }

            return;
        }

        ReleaseTexture(ref _targetTexture);
        if (_width == 0 || _height == 0)
        {
            return;
        }

        _targetTexture = CreateTexture2D(
            _width, _height, 1, _format,
            SdlGpuTextureUsageFlags.ColorTarget | SdlGpuTextureUsageFlags.Sampler);
    }

    public FrameStatus BeginFrame()
    {
        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_needsReconfigure)
        {
            ConfigureTarget();
        }

        if (IsOffscreen)
        {
            if (_width == 0 || _height == 0 || _targetTexture == 0)
            {
                return FrameStatus.Skipped;
            }

            // Cap in-flight offscreen frames to 2 so fast headless loops don't queue unbounded work.
            nint slotFence = _offscreenFences[_offscreenFenceCursor];
            if (slotFence != 0)
            {
                SdlGpu.SDL_WaitForGPUFences(_device, waitAll: 1, &slotFence, 1);
                SdlGpu.SDL_ReleaseGPUFence(_device, slotFence);
                _offscreenFences[_offscreenFenceCursor] = 0;
            }

            _frameCommandBuffer = SdlGpu.SDL_AcquireGPUCommandBuffer(_device);
            if (_frameCommandBuffer == 0)
            {
                _lossReason = "SDL_AcquireGPUCommandBuffer failed: " + SdlGpu.GetError();
                return FrameStatus.DeviceLost;
            }

            return FrameStatus.Presented;
        }

        if (_width == 0 || _height == 0)
        {
            return FrameStatus.Skipped;
        }

        nint cmd = SdlGpu.SDL_AcquireGPUCommandBuffer(_device);
        if (cmd == 0)
        {
            _lossReason = "SDL_AcquireGPUCommandBuffer failed: " + SdlGpu.GetError();
            return FrameStatus.DeviceLost;
        }

        nint swapchain = 0;
        uint swapWidth = 0, swapHeight = 0;
        if (SdlGpu.SDL_WaitAndAcquireGPUSwapchainTexture(cmd, _window, &swapchain, &swapWidth, &swapHeight) == 0)
        {
            SdlGpu.SDL_CancelGPUCommandBuffer(cmd);
            _lossReason = "SDL_WaitAndAcquireGPUSwapchainTexture failed: " + SdlGpu.GetError();
            return FrameStatus.DeviceLost;
        }

        if (swapchain == 0 || swapWidth == 0 || swapHeight == 0)
        {
            SdlGpu.SDL_SubmitGPUCommandBuffer(cmd);
            return FrameStatus.Skipped;
        }

        _width = swapWidth;
        _height = swapHeight;
        _frameCommandBuffer = cmd;
        _swapchainTexture = swapchain;
        return FrameStatus.Presented;
    }

    // Changes when a glyph or an image may have moved in its atlas.
    private ulong AtlasVersions =>
        ((ulong)(uint)_atlasVersion << 40) ^ ((ulong)(uint)_colorAtlasVersion << 20) ^ (uint)_imageAtlasVersion;

    // True when the main target must be a texture of its own, as a blur reads it and a swapchain's can't be read.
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
        if (_frameCommandBuffer == 0)
        {
            return;
        }

        nint cmd = _frameCommandBuffer;
        nint swapchain = _swapchainTexture;
        _frameCommandBuffer = 0;
        _swapchainTexture = 0;

        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        ReadOnlySpan<LiquidShape> liquids = scene.LiquidShapes;

        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        if (liquids.Length > 0)
        {
            EnsureLiquidCapacity(liquids.Length);
        }

        QueueAtlasSync(glyphs, images);

        // Planned before the glass is staged, which the plan tells its backdrop layers.
        bool useSceneTarget = PlanFrame(scene, clear, scale);
        Upload(cmd, quads, transforms, liquids, _plan.Glasses);

        nint mainTarget = MainTarget(swapchain, useSceneTarget);
        LastLayers = scene.Layers.Length;
        EncodePasses(cmd, mainTarget, useSceneTarget, quads, clear, scale);
        if (useSceneTarget)
        {
            CopyToSwapchain(cmd, swapchain);
        }

        Submit(cmd, beforePresent);
    }

    // Stages every buffer and atlas upload of the frame in one map of the transfer ring and copies them in one pass.
    private void Upload(
        nint cmd,
        ReadOnlySpan<QuadPrimitive> quads,
        ReadOnlySpan<TransformPrimitive> transforms,
        ReadOnlySpan<LiquidShape> liquids,
        ReadOnlySpan<GlassPrimitive> glasses)
    {
        uint quadsBytes = (uint)(quads.Length * QuadPrimitive.SizeInBytes);
        uint transformsBytes = transforms.Length > 1 ? (uint)(transforms.Length * TransformPrimitive.SizeInBytes) : 0;
        uint liquidsBytes = (uint)(liquids.Length * LiquidShape.SizeInBytes);
        uint glassesBytes = (uint)(glasses.Length * GlassPrimitive.SizeInBytes);
        bool nothing = quadsBytes == 0 && transformsBytes == 0 && liquidsBytes == 0 && glassesBytes == 0;
        if (nothing && _pendingUploadCount == 0)
        {
            return;
        }

        uint totalTransferBytes =
            TransferRing.AlignUp(quadsBytes, 16)
            + TransferRing.AlignUp(transformsBytes, 16)
            + TransferRing.AlignUp(liquidsBytes, 16)
            + TransferRing.AlignUp(glassesBytes, 16)
            + PendingAtlasTransferBytes()
            + 512;
        TransferRing transfer = _transfer!;
        transfer.BeginFrame(totalTransferBytes);
        uint quadsOffset = Stage(transfer, quads, quadsBytes);
        uint transformsOffset = Stage(transfer, transforms, transformsBytes);
        uint liquidsOffset = Stage(transfer, liquids, liquidsBytes);
        uint glassesOffset = Stage(transfer, glasses, glassesBytes);

        uint* atlasOffsets = stackalloc uint[3];
        uint* atlasPitches = stackalloc uint[3];
        for (int i = 0; i < _pendingUploadCount; i++)
        {
            ref PendingAtlasUpload upload = ref _pendingUploads[i];
            atlasOffsets[i] = transfer.StageTextureRect(
                upload.Page.Pixels, upload.Page.Size, upload.Page.BytesPerPixel,
                upload.X, upload.Y, upload.Width, upload.Height, out atlasPitches[i]);
        }

        transfer.EndFrame();

        nint copyPass = SdlGpu.SDL_BeginGPUCopyPass(cmd);
        nint transferHandle = transfer.BufferHandle;
        UploadBuffer(copyPass, transferHandle, quadsOffset, _quadBuffer, quadsBytes);
        UploadBuffer(copyPass, transferHandle, transformsOffset, _transformBuffer, transformsBytes);
        UploadBuffer(copyPass, transferHandle, liquidsOffset, _liquidBuffer, liquidsBytes);
        UploadBuffer(copyPass, transferHandle, glassesOffset, _glassBuffer, glassesBytes);
        for (int i = 0; i < _pendingUploadCount; i++)
        {
            RecordAtlasUpload(copyPass, transferHandle, in _pendingUploads[i], atlasOffsets[i], atlasPitches[i]);
        }

        SdlGpu.SDL_EndGPUCopyPass(copyPass);
        _pendingUploadCount = 0;
    }

    // Where in the transfer ring the items were put; nothing is staged for none.
    private static uint Stage<T>(TransferRing transfer, ReadOnlySpan<T> items, uint bytes)
        where T : unmanaged
    {
        if (bytes == 0)
        {
            return 0;
        }

        fixed (T* data = items)
        {
            return transfer.StageBytes(data, bytes);
        }
    }

    // Main target for depth 0: offscreen _targetTexture, windowed _sceneTexture (when glass is present),
    // or the swapchain texture directly (zero-copy fast path when there is no glass).
    private nint MainTarget(nint swapchain, bool useSceneTarget)
    {
        if (IsOffscreen)
        {
            return _targetTexture;
        }

        if (useSceneTarget)
        {
            return _sceneTexture;
        }

        return swapchain;
    }

    // What every pass of a frame draws with: its buffers, atlases and target, bound alike in each.
    private ref struct PassInputs
    {
        public nint Command;
        public nint MainTarget;
        public bool UseSceneTarget;
        public float Scale;
        public ReadOnlySpan<QuadPrimitive> Quads;
        public SdlFColor ClearColor;
        public SdlGpuViewport* Viewport;
        public nint* VertexBuffers;
        public nint* FragmentBuffers;
        public SdlGpuTextureSamplerBinding* Samplers;
    }

    // The frame plan's passes in order: each draws its run of quads into the main target or a layer, and a backdrop
    // the glass after it reads is blurred once its pass is done.
    private void EncodePasses(
        nint cmd, nint mainTarget, bool useSceneTarget, ReadOnlySpan<QuadPrimitive> quads, ColorF clear, float scale)
    {
        var viewport = new SdlGpuViewport
        {
            X = 0,
            Y = 0,
            Width = _width,
            Height = _height,
            MinDepth = 0,
            MaxDepth = 1,
        };

        nint* vertexBuffers = stackalloc nint[2];
        vertexBuffers[0] = _quadBuffer;
        vertexBuffers[1] = _transformBuffer;

        nint* fragmentBuffers = stackalloc nint[4];
        fragmentBuffers[0] = _quadBuffer;
        fragmentBuffers[1] = _transformBuffer;
        fragmentBuffers[2] = _glassBuffer;
        fragmentBuffers[3] = _liquidBuffer;

        SdlGpuTextureSamplerBinding* samplers = stackalloc SdlGpuTextureSamplerBinding[5];
        samplers[0] = new SdlGpuTextureSamplerBinding { Texture = _atlasTexture, Sampler = _nearestSampler };
        samplers[1] = new SdlGpuTextureSamplerBinding { Texture = _colorAtlasTexture, Sampler = _nearestSampler };
        samplers[2] = new SdlGpuTextureSamplerBinding { Texture = _imageAtlasTexture, Sampler = _nearestSampler };
        samplers[3] = new SdlGpuTextureSamplerBinding { Texture = _backdropTexture, Sampler = _linearSampler };

        var inputs = new PassInputs
        {
            Command = cmd,
            MainTarget = mainTarget,
            UseSceneTarget = useSceneTarget,
            Scale = scale,
            Quads = quads,
            // Premultiplied, as everything drawn is.
            ClearColor = new SdlFColor
            {
                R = clear.R * clear.A,
                G = clear.G * clear.A,
                B = clear.B * clear.A,
                A = clear.A,
            },
            Viewport = &viewport,
            VertexBuffers = vertexBuffers,
            FragmentBuffers = fragmentBuffers,
            Samplers = samplers,
        };

        int passes = _plan.PassCount;
        for (int passIndex = 0; passIndex < passes; passIndex++)
        {
            ref readonly FramePlan.Pass planned = ref _plan.PassAt(passIndex);
            bool last = passIndex == passes - 1;
            // A pass with nothing to draw or clear is no render pass, but its backdrop is still made.
            if (planned.Clear || planned.End > planned.Start || last || passIndex == 0)
            {
                EncodePass(in inputs, in planned);
            }

            if (planned.Backdrop >= 0 && !_plan.SegmentAt(planned.Backdrop).Reused)
            {
                EncodeBackdrop(cmd, mainTarget, planned.Backdrop);
            }
        }
    }

    private void EncodePass(in PassInputs inputs, in FramePlan.Pass planned)
    {
        bool clearMain = planned.Target == 0 && planned.Clear;
        var colorTarget = new SdlGpuColorTargetInfo
        {
            Texture = planned.Target == 0 ? inputs.MainTarget : _layerTextures[planned.Target],
            MipLevel = 0,
            LayerOrDepthPlane = 0,
            ClearColor = inputs.ClearColor,
            LoadOp = clearMain ? SdlGpuLoadOp.Clear : SdlGpuLoadOp.Load,
            StoreOp = SdlGpuStoreOp.Store,
            Cycle = clearMain && inputs.UseSceneTarget ? (byte)1 : (byte)0,
        };

        nint renderPass = SdlGpu.SDL_BeginGPURenderPass(inputs.Command, &colorTarget, 1, null);
        SdlGpu.SDL_SetGPUViewport(renderPass, inputs.Viewport);

        // A layer is drawn within its area only, cleared first when the plan says so.
        if (planned.Target > 0)
        {
            _plan.LayerScissor(
                inputs.Quads[planned.Area], out int sx, out int sy, out int scissorWidth, out int scissorHeight);
            var scissor = new SdlRect { X = sx, Y = sy, Width = scissorWidth, Height = scissorHeight };
            SdlGpu.SDL_SetGPUScissor(renderPass, &scissor);
            if (planned.Clear && scissorWidth > 0 && scissorHeight > 0)
            {
                SdlGpu.SDL_BindGPUGraphicsPipeline(renderPass, _clearPipeline);
                SdlGpu.SDL_DrawGPUPrimitives(renderPass, 3, 1, 0, 0);
            }
        }

        if (planned.End > planned.Start)
        {
            var globals = new Globals
            {
                ViewportWidth = _width,
                ViewportHeight = _height,
                Scale = inputs.Scale,
                FirstQuad = (uint)planned.Start,
                OriginX = Origin,
                OriginY = Origin,
            };
            SdlGpu.SDL_PushGPUVertexUniformData(inputs.Command, 0, &globals, (uint)sizeof(Globals));
            SdlGpu.SDL_PushGPUFragmentUniformData(inputs.Command, 0, &globals, (uint)sizeof(Globals));

            SdlGpu.SDL_BindGPUGraphicsPipeline(renderPass, _quadPipeline);
            SdlGpu.SDL_BindGPUVertexStorageBuffers(renderPass, 0, inputs.VertexBuffers, 2);
            inputs.Samplers[4] = new SdlGpuTextureSamplerBinding
            {
                Texture = LayerSource(planned.Target),
                Sampler = _nearestSampler,
            };
            SdlGpu.SDL_BindGPUFragmentSamplers(renderPass, 0, inputs.Samplers, 5);
            SdlGpu.SDL_BindGPUFragmentStorageBuffers(renderPass, 0, inputs.FragmentBuffers, 4);
            SdlGpu.SDL_DrawGPUPrimitives(renderPass, 4, (uint)(planned.End - planned.Start), 0, 0);
        }

        SdlGpu.SDL_EndGPURenderPass(renderPass);
    }

    // A frame drawn into a texture of its own, as glass blurred it, is copied to the window's.
    private void CopyToSwapchain(nint cmd, nint swapchain)
    {
        var blit = new SdlGpuBlitInfo
        {
            Source = new SdlGpuBlitRegion
            {
                Texture = _sceneTexture,
                X = 0,
                Y = 0,
                Width = _width,
                Height = _height,
            },
            Destination = new SdlGpuBlitRegion
            {
                Texture = swapchain,
                X = 0,
                Y = 0,
                Width = _width,
                Height = _height,
            },
            LoadOp = SdlGpuLoadOp.DontCare,
            FlipMode = SdlFlipMode.None,
            Filter = SdlGpuFilter.Nearest,
        };
        SdlGpu.SDL_BlitGPUTexture(cmd, &blit);
    }

    // Offscreen, a frame is fenced so a read waits for it; on screen, it is presented.
    private void Submit(nint cmd, Action? beforePresent)
    {
        if (IsOffscreen)
        {
            nint fence = SdlGpu.SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
            if (fence == 0)
            {
                _lossReason = "SDL_SubmitGPUCommandBufferAndAcquireFence failed: " + SdlGpu.GetError();
                return;
            }

            _offscreenFences[_offscreenFenceCursor] = fence;
            _offscreenFenceCursor = (_offscreenFenceCursor + 1) % OffscreenFramesInFlight;
            return;
        }

        beforePresent?.Invoke();
        if (SdlGpu.SDL_SubmitGPUCommandBuffer(cmd) == 0)
        {
            _lossReason = "SDL_SubmitGPUCommandBuffer failed: " + SdlGpu.GetError();
        }
    }

    private static void UploadBuffer(nint copyPass, nint transferBuffer, uint offset, nint gpuBuffer, uint size)
    {
        if (size == 0)
        {
            return;
        }

        var source = new SdlGpuTransferBufferLocation { TransferBuffer = transferBuffer, Offset = offset };
        var dest = new SdlGpuBufferRegion { Buffer = gpuBuffer, Offset = 0, Size = size };
        SdlGpu.SDL_UploadToGPUBuffer(copyPass, &source, &dest, cycle: 1);
    }

    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if (_targetTexture == 0)
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int width = (int)_width;
        int height = (int)_height;
        int tightRowBytes = width * 4;
        if (rgba.Length < tightRowBytes * height)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        uint alignedRowBytes = TransferRing.AlignUp((uint)tightRowBytes, 256);
        uint pixelsPerRow = alignedRowBytes / 4;
        uint needed = alignedRowBytes * (uint)height;
        if (_downloadBuffer == 0 || _downloadCapacity < needed)
        {
            if (_downloadBuffer != 0)
            {
                SdlGpu.SDL_ReleaseGPUTransferBuffer(_device, _downloadBuffer);
                _downloadBuffer = 0;
            }

            var info = new SdlGpuTransferBufferCreateInfo
            {
                Usage = SdlGpuTransferBufferUsage.Download,
                Size = needed,
            };
            _downloadBuffer = SdlGpu.SDL_CreateGPUTransferBuffer(_device, &info);
            if (_downloadBuffer == 0)
            {
                throw new InvalidOperationException(
                    "SDL_CreateGPUTransferBuffer(Download) failed: " + SdlGpu.GetError());
            }

            _downloadCapacity = needed;
        }

        nint cmd = SdlGpu.SDL_AcquireGPUCommandBuffer(_device);
        nint copyPass = SdlGpu.SDL_BeginGPUCopyPass(cmd);
        var source = new SdlGpuTextureRegion
        {
            Texture = _targetTexture,
            MipLevel = 0,
            Layer = 0,
            X = 0,
            Y = 0,
            Z = 0,
            Width = (uint)width,
            Height = (uint)height,
            Depth = 1,
        };
        var dest = new SdlGpuTextureTransferInfo
        {
            TransferBuffer = _downloadBuffer,
            Offset = 0,
            PixelsPerRow = pixelsPerRow,
            RowsPerLayer = (uint)height,
        };
        SdlGpu.SDL_DownloadFromGPUTexture(copyPass, &source, &dest);
        SdlGpu.SDL_EndGPUCopyPass(copyPass);

        nint fence = SdlGpu.SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        if (fence == 0)
        {
            throw new InvalidOperationException("GPU readback submit failed: " + SdlGpu.GetError());
        }

        try
        {
            if (SdlGpu.SDL_WaitForGPUFences(_device, waitAll: 1, &fence, 1) == 0)
            {
                throw new InvalidOperationException("GPU readback wait failed: " + SdlGpu.GetError());
            }
        }
        finally
        {
            SdlGpu.SDL_ReleaseGPUFence(_device, fence);
        }

        byte* mapped = (byte*)SdlGpu.SDL_MapGPUTransferBuffer(_device, _downloadBuffer, cycle: 0);
        if (mapped == null)
        {
            throw new InvalidOperationException("GPU readback map failed: " + SdlGpu.GetError());
        }

        try
        {
            for (int y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>(mapped + (y * alignedRowBytes), tightRowBytes)
                    .CopyTo(rgba.Slice(y * tightRowBytes, tightRowBytes));
            }
        }
        finally
        {
            SdlGpu.SDL_UnmapGPUTransferBuffer(_device, _downloadBuffer);
        }
    }

    public void ForceDeviceLoss()
    {
        if (_device != 0)
        {
            _lossReason = "forced";
        }
    }

    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        ReleaseDeviceResources();
        _lossReason = null;
        _deviceError = null;
        CreateDeviceResources();
        _needsReconfigure = true;
    }

    private void ReleaseBuffer(ref nint handle)
    {
        if (handle != 0 && _device != 0)
        {
            SdlGpu.SDL_ReleaseGPUBuffer(_device, handle);
            handle = 0;
        }
    }

    private void ReleaseTexture(ref nint handle)
    {
        if (handle != 0 && _device != 0)
        {
            SdlGpu.SDL_ReleaseGPUTexture(_device, handle);
            handle = 0;
        }
    }

    private void ReleaseDeviceResources()
    {
        if (_device == 0)
        {
            return;
        }

        if (_frameCommandBuffer != 0)
        {
            if (_swapchainTexture != 0)
            {
                SdlGpu.SDL_SubmitGPUCommandBuffer(_frameCommandBuffer);
            }
            else
            {
                SdlGpu.SDL_CancelGPUCommandBuffer(_frameCommandBuffer);
            }

            _frameCommandBuffer = 0;
            _swapchainTexture = 0;
        }

        SdlGpu.SDL_WaitForGPUIdle(_device);

        for (int i = 0; i < OffscreenFramesInFlight; i++)
        {
            if (_offscreenFences[i] != 0)
            {
                SdlGpu.SDL_ReleaseGPUFence(_device, _offscreenFences[i]);
                _offscreenFences[i] = 0;
            }
        }

        if (_downloadBuffer != 0)
        {
            SdlGpu.SDL_ReleaseGPUTransferBuffer(_device, _downloadBuffer);
            _downloadBuffer = 0;
            _downloadCapacity = 0;
        }

        ReleaseTexture(ref _targetTexture);
        ReleaseTexture(ref _sceneTexture);
        _sceneWidth = _sceneHeight = 0;
        ReleaseBackdrop();
        ReleaseLayers();
        ReleaseBuffer(ref _quadBuffer);
        _quadCapacity = 0;
        ReleaseBuffer(ref _transformBuffer);
        _transformCapacity = 0;
        ReleaseTexture(ref _atlasTexture);
        _atlasSize = 0;
        _atlasVersion = -1;
        _atlasSource = null;
        ReleaseTexture(ref _colorAtlasTexture);
        _colorAtlasSize = 0;
        _colorAtlasVersion = -1;
        _colorAtlasSource = null;
        ReleaseTexture(ref _imageAtlasTexture);
        _imageAtlasVersion = -1;
        _imageAtlasSource = null;

        _transfer?.Dispose();
        _transfer = null;

        if (_quadPipeline != 0)
        {
            SdlGpu.SDL_ReleaseGPUGraphicsPipeline(_device, _quadPipeline);
            _quadPipeline = 0;
        }

        if (_nearestSampler != 0)
        {
            SdlGpu.SDL_ReleaseGPUSampler(_device, _nearestSampler);
            _nearestSampler = 0;
        }

        if (_linearSampler != 0)
        {
            SdlGpu.SDL_ReleaseGPUSampler(_device, _linearSampler);
            _linearSampler = 0;
        }

        if (_windowClaimed && _window != 0)
        {
            SdlGpu.SDL_ReleaseWindowFromGPUDevice(_device, _window);
            _windowClaimed = false;
        }

        if (IsOffscreen && _lossReason == null)
        {
            ReturnOffscreenDevice(_device);
        }
        else
        {
            SdlGpu.SDL_DestroyGPUDevice(_device);
        }

        _device = 0;
    }

    public void Dispose()
    {
        ReleaseDeviceResources();
        _window = 0;
    }

    private static void SetBoolProp(uint props, string name, bool value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* ptr = utf8)
        {
            SdlGpu.SDL_SetBooleanProperty(props, ptr, value ? (byte)1 : (byte)0);
        }
    }

    private static void SetStringProp(uint props, string name, string value)
    {
        byte[] nameUtf8 = Encoding.UTF8.GetBytes(name + "\0");
        byte[] valUtf8 = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* namePtr = nameUtf8)
        fixed (byte* valPtr = valUtf8)
        {
            SdlGpu.SDL_SetStringProperty(props, namePtr, valPtr);
        }
    }

    private static string? GetStringProp(uint props, string name)
    {
        if (props == 0)
        {
            return null;
        }

        byte[] nameUtf8 = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* namePtr = nameUtf8)
        {
            byte* result = SdlGpu.SDL_GetStringProperty(props, namePtr, null);
            return result != null ? Marshal.PtrToStringUTF8((nint)result) : null;
        }
    }
}
