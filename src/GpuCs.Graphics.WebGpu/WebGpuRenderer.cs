using System.Runtime.InteropServices;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using WebGpuSharp;
using WebGpuSharp.FFI;
using WebGpuSharp.Marshalling;
using Buffer = WebGpuSharp.Buffer;

namespace GpuCs.Graphics.WebGpu;

public enum PresentPacing
{
    /// <summary>Vsync-locked FIFO. Always supported; paces the render loop to the display refresh.</summary>
    Fifo,
    /// <summary>Lowest latency without tearing when supported (falls back to Fifo).</summary>
    Mailbox,
    /// <summary>No vsync (benchmarking only; may tear).</summary>
    Immediate,
}

public enum FrameStatus
{
    Presented, Skipped, SurfaceReconfigured, DeviceLost
}

/// <summary>
/// Dawn/WebGPU 2D renderer. Thread-affine: create, render and dispose on the same (render) thread.
/// Setup uses WebGPUSharp's managed API; the per-frame path uses raw handles only, so a
/// steady-state frame performs no managed allocations.
/// WebGPUSharp types never appear in this class's public surface.
/// </summary>
public sealed unsafe partial class WebGpuRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public float ViewportWidth, ViewportHeight, Scale, Pad;
        public float OriginX, OriginY, Pad2, Pad3;
    }

    private Instance? _instance;
    private readonly NativeSurface _native;
    private AdapterHandle _adapter;
    private TextureHandle _atlasTexture;
    private TextureViewHandle _atlasView;
    private BindGroupLayoutHandle _bindGroupLayout;
    private int _atlasSize;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    // Colour (emoji) page: a 1×1 placeholder until the cache has one.
    private TextureHandle _colorAtlasTexture;
    private TextureViewHandle _colorAtlasView;
    private int _colorAtlasSize;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private TextureHandle _imageAtlasTexture;
    private TextureViewHandle _imageAtlasView;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    // Raw handles we hold our own reference on; released explicitly in Dispose.
    private SurfaceHandle _surface;
    private DeviceHandle _device;
    private QueueHandle _queue;
    private RenderPipelineHandle _pipeline;
    private BufferHandle _globalsBuffer;
    private BufferHandle _quadBuffer;
    private BindGroupHandle _bindGroup;

    private TextureFormat _format;
    private PresentMode _presentMode;
    private CompositeAlphaMode _alphaMode;

    /// <summary>
    /// Whether the surface can be composited over what's behind the window (premultiplied alpha), so a window can
    /// draw its own shadow in a transparent margin round it.
    /// </summary>
    public bool CanBeTransparent { get; private set; }

    /// <summary>
    /// The surface is composited with its alpha (premultiplied), so what isn't drawn shows what's behind the window.
    /// Only where <see cref="CanBeTransparent"/>; takes effect at the next frame.
    /// </summary>
    public bool Transparent
    {
        get => _alphaMode == CompositeAlphaMode.Premultiplied;
        set
        {
            CompositeAlphaMode mode = value && CanBeTransparent
                ? CompositeAlphaMode.Premultiplied
                : CompositeAlphaMode.Auto;
            if (mode == _alphaMode)
            {
                return;
            }

            _alphaMode = mode;
            _needsReconfigure = true;
        }
    }

    /// <summary>
    /// Physical px between the surface's top left and the scene's origin: the margin a window with its own frame
    /// draws its shadow in. The scene's negative coordinates land in it.
    /// </summary>
    public float Origin { get; set; }
    private ulong _quadCapacity;
    private BufferHandle _transformBuffer;
    private ulong _transformCapacity;
    private uint _width, _height;
    private bool _configured;
    private bool _needsReconfigure;
    private TextureHandle _frameTexture;
    private readonly InstanceHandle _instanceHandle;
    private volatile string? _deviceError;
    private volatile string? _lossReason;

    // Lets the native error / device-lost callbacks find this renderer; freed in Dispose.
    private GCHandle _self;

    public string AdapterName { get; private set; }
    public string BackendName { get; private set; }
    public string PresentModeName => _presentMode.ToString();
    public string SurfaceFormatName => _format.ToString();

    /// <summary>First uncaptured device error, if any (validation errors, OOM, device loss).</summary>
    public string? DeviceError => _deviceError;

    /// <summary>
    /// Set when Dawn reports the device lost (driver reset, GPU removed or hung, or <see cref="ForceDeviceLoss"/>).
    /// A lost device can't be revived: dispose this renderer and create a new one on the same native surface.
    /// Errors reported after the loss are consequences of it and are not recorded in <see cref="DeviceError"/>.
    /// </summary>
    public bool DeviceLost => _lossReason != null;
    public string? DeviceLossReason => _lossReason;

    [DllImport("webgpu_dawn", EntryPoint = "wgpuDeviceForceLoss")]
    private static extern void DeviceForceLoss(DeviceHandle device, DeviceLostReason reason, StringViewFFI message);

    /// <summary>
    /// Testing: makes Dawn lose the device exactly as a driver reset would (Dawn's <c>wgpuDeviceForceLoss</c>).
    /// <see cref="DeviceLost"/> becomes true once the callback is delivered, at the next <see cref="BeginFrame"/>.
    /// </summary>
    public void ForceDeviceLoss()
    {
        if ((nuint)_device == 0)
        {
            return;
        }

        byte* reason = stackalloc byte[] { (byte)'f', (byte)'o', (byte)'r', (byte)'c', (byte)'e', (byte)'d', 0 };
        DeviceForceLoss(_device, DeviceLostReason.Unknown, StringViewFFI.CreateNullTerminated(reason));
    }

    public WebGpuRenderer(
        NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        DawnRuntime.EnsureLoaded();
        _instance = DawnInstances.Rent();
        _native = native;
        _instanceHandle = WebGPUMarshal.GetHandle(_instance);

        // Every per-window and per-device object is made through the C API, so this renderer holds the
        // only references and releasing one frees it now. WebGPUSharp's managed wrappers release their
        // native references late (through a handle store, after finalization): with them, each device
        // replacement leaked about 580 KB of native memory and the old Surface outlived its release.
        _surface = CreateSurface(_instanceHandle, native);
        if ((nuint)_surface == 0)
        {
            throw new InvalidOperationException($"Failed to create {native.Kind} surface.");
        }

        _self = GCHandle.Alloc(this);
        _pacing = pacing;
        CreateDeviceResources();
        AdapterName = _adapterName;
        BackendName = _backendName;

        Resize(pixelWidth, pixelHeight);
    }

    private readonly PresentPacing _pacing;
    private string _adapterName = "unknown", _backendName = "unknown";

    // Offscreen mode: no surface; frames render into _targetH (RGBA8Unorm) and ReadPixels copies them out.
    private TextureHandle _targetTexture;

    // Offscreen frames have no swapchain to hold the CPU back, so a fast app could queue frames far ahead of a slow
    // GPU (lavapipe), each holding its uploads until it runs: one test reached 7 GB. BeginFrame waits while this
    // many are unfinished. The count is native memory, never freed, as _slotState is: a cancelled callback may still
    // arrive while the instance is torn down.
    private const int OffscreenFramesInFlight = 2;
    private readonly int* _offscreenInFlight;

    /// <summary>True for a renderer made by <see cref="CreateOffscreen"/>.</summary>
    public bool IsOffscreen { get; }

    /// <summary>Offscreen: frames submitted that the GPU hasn't finished, as last seen. Never more than two.</summary>
    public int FramesUnfinished => IsOffscreen ? Volatile.Read(ref *_offscreenInFlight) : 0;

    /// <summary>
    /// A renderer with no window: frames render into an RGBA8Unorm texture of the given size, and
    /// <see cref="ReadPixels"/> copies the last one out. For tests and headless hosts. The adapter is
    /// whatever Dawn picks without a surface (on Vulkan, <c>VK_DRIVER_FILES</c> selects the driver, e.g.
    /// lavapipe for software rendering).
    /// </summary>
    /// <summary>
    /// Dawn instances made in this process. None is destroyed: a disposed renderer's goes to the next one.
    /// </summary>
    public static int DawnInstanceCount => DawnInstances.Created;

    public static WebGpuRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private WebGpuRenderer(int pixelWidth, int pixelHeight)
    {
        DawnRuntime.EnsureLoaded();
        _instance = DawnInstances.Rent();
        _instanceHandle = WebGPUMarshal.GetHandle(_instance);
        IsOffscreen = true;
        _offscreenInFlight = (int*)NativeMemory.AllocZeroed(1, sizeof(int));
        _self = GCHandle.Alloc(this);
        _pacing = PresentPacing.Fifo;
        CreateDeviceResources();
        AdapterName = _adapterName;
        BackendName = _backendName;
        Resize(pixelWidth, pixelHeight);
    }

    /// <summary>
    /// Everything that belongs to a device: adapter, device, queue, pipeline, buffers, atlas, timing.
    /// The instance and the surface outlive devices: a window gets one surface for its lifetime (a
    /// second Vulkan surface on the same Wayland surface is a protocol error that kills the connection).
    /// </summary>
    private void CreateDeviceResources(AdapterUse use = AdapterUse.Display)
    {
        _adapter = ChooseAdapter(use);
        AdapterInfoFFI info = default;
        WebGPU_FFI.AdapterGetInfo(_adapter, &info);
        string device = System.Text.Encoding.UTF8.GetString(info.Device.AsSpan());
        _adapterName = device.Length > 0 ? device : System.Text.Encoding.UTF8.GetString(info.Description.AsSpan());
        if (_adapterName.Length == 0)
        {
            _adapterName = "unknown";
        }

        _backendName = info.BackendType.ToString();
        IsSoftware = info.AdapterType == AdapterType.CPU;
        if (IsSoftware)
        {
            string why = use == AdapterUse.Software ? "chosen after repeated device losses" : "there being no GPU one";
            Console.Error.WriteLine($"[gpu-cs] warning: rendering on a CPU adapter, {why}.");
        }

        WebGPU_FFI.AdapterInfoFreeMembers(info);

        // GPU timing is optional: request timestamp queries only where the adapter has them.
        bool wantTiming = WebGPU_FFI.AdapterHasFeature(_adapter, FeatureName.TimestampQuery)
            && Environment.GetEnvironmentVariable("GPUCS_GPU_TIMING") != "0";
        _device = CreateDevice(_instanceHandle, _adapter, wantTiming, out _maxTextureSide);

        if (IsOffscreen)
        {
            _format = TextureFormat.RGBA8Unorm;
            _presentMode = PresentMode.Fifo;
            _surfaceCopySource = true;
        }
        else
        {
            SurfaceCapabilitiesFFI capabilities = default;
            Status status = WebGPU_FFI.SurfaceGetCapabilities(_surface, _adapter, &capabilities);
            if (status != Status.Success || capabilities.FormatCount == 0)
            {
                throw new InvalidOperationException("Surface has no capabilities for this adapter.");
            }

            _format = PickFormat(new ReadOnlySpan<TextureFormat>(capabilities.Formats, (int)capabilities.FormatCount));
            _presentMode = PickPresentMode(
                new ReadOnlySpan<PresentMode>(capabilities.PresentModes, (int)capabilities.PresentModeCount), _pacing);
            // Glass copies what is under it out of the frame; without CopySrc it draws its tint only.
            _surfaceCopySource = (capabilities.Usages & TextureUsage.CopySrc) != 0;
            for (int i = 0; i < (int)capabilities.AlphaModeCount; i++)
            {
                if (capabilities.AlphaModes[i] == CompositeAlphaMode.Premultiplied)
                {
                    CanBeTransparent = true;
                }
            }

            WebGPU_FFI.SurfaceCapabilitiesFreeMembers(capabilities);
        }

        _alphaMode = CompositeAlphaMode.Auto;

        _queue = WebGPU_FFI.DeviceGetQueue(_device);
        if (wantTiming && WebGPU_FFI.DeviceHasFeature(_device, FeatureName.TimestampQuery))
        {
            CreateTiming();
        }

        CreatePipeline();
        var globals = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Uniform | BufferUsage.CopyDst,
            Size = (ulong)sizeof(Globals),
        };
        _globalsBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &globals);
        CreateLayerBasics();
        CreateBackdropBasics();
        CreateAtlas(1);
        CreateColorAtlas(1);
        CreateImageAtlas(1);
        EnsureTransformCapacity(16);
        EnsureQuadCapacity(256);
    }

    private void ReleaseDeviceResources()
    {
        // Callers release the surface first (ReleaseSurface).
        ReleaseTarget();
        ReleaseQuadResources();
        _quadCapacity = 0;
        ReleaseBackdrop();
        ReleaseLayers();
        if ((nuint)_transformBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_transformBuffer);
            _transformBuffer.Release();
            _transformBuffer = default;
        }

        _transformCapacity = 0;
        ReleaseAtlas();
        _atlasSize = 0;
        _atlasVersion = -1;
        _atlasSource = null;
        ReleaseColorAtlas();
        _colorAtlasSize = 0;
        _colorAtlasVersion = -1;
        _colorAtlasSource = null;
        ReleaseImageAtlas();
        _imageAtlasVersion = -1;
        _imageAtlasSource = null;
        ReleaseTiming();
        if ((nuint)_globalsBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_globalsBuffer);
            _globalsBuffer.Release();
            _globalsBuffer = default;
        }

        if ((nuint)_pipeline != 0)
        {
            _pipeline.Release();
            _pipeline = default;
        }

        if ((nuint)_queue != 0)
        {
            WebGPU_FFI.QueueRelease(_queue);
            _queue = default;
        }

        if ((nuint)_device != 0)
        {
            WebGPU_FFI.DeviceDestroy(_device);
            _device.Release();
            _device = default;
        }

        WebGPU_FFI.InstanceProcessEvents(_instanceHandle); // deliver the device-lost callback while _self is valid
        if ((nuint)_bindGroupLayout != 0)
        {
            WebGPU_FFI.BindGroupLayoutRelease(_bindGroupLayout);
            _bindGroupLayout = default;
        }

        if ((nuint)_adapter != 0)
        {
            WebGPU_FFI.AdapterRelease(_adapter);
            _adapter = default;
        }
    }

    /// <summary>
    /// Replaces a lost device: requests a new adapter and device for the same surface and recreates
    /// every GPU resource. The atlas is re-uploaded in full by the next <see cref="Prepare"/> or frame,
    /// and the surface is reconfigured at the current size before the next frame. Throws when no
    /// device can be had yet (the driver is still resetting), or with <see cref="AdapterUse.GpuOnly"/> only a
    /// CPU one (the GPU isn't awake yet after a resume); the caller retries.
    /// </summary>
    public void RecreateDevice(AdapterUse use = AdapterUse.GpuOnly)
    {
        // Order matters. Dawn's Surface keeps its last swapchain (and that swapchain's VkSurfaceKHR)
        // even after Unconfigure, for reuse by the next Configure. Configuring it with another device
        // makes a second VkSurfaceKHR on the same window while the first is still alive, and on Wayland
        // NVIDIA's WSI then fails with "Surface already has a wp_surface_tearing_control_v1", a protocol
        // error that closes the display connection. So drop the Surface first, while the old device can
        // still run the deleter that frees its swapchain, then the device, then make a new Surface.
        ReleaseSurface();
        ReleaseDeviceResources();
        WebGPU_FFI.InstanceProcessEvents(_instanceHandle);
        _lossReason = null;
        _deviceError = null;
        if (!IsOffscreen)
        {
            _surface = CreateSurface(_instanceHandle, _native);
            if ((nuint)_surface == 0)
            {
                throw new InvalidOperationException($"Failed to recreate the {_native.Kind} surface.");
            }
        }

        CreateDeviceResources(IsSoftware && use == AdapterUse.GpuOnly ? AdapterUse.Display : use);
        AdapterName = _adapterName;
        BackendName = _backendName;
        _needsReconfigure = true;
    }


    /// <summary>
    /// Creates the device through the C API rather than WebGPUSharp's managed descriptor, which has
    /// no way to chain Dawn toggles. The one toggle we change: Dawn rounds timestamp queries to
    /// 2^16 ns (~65 µs) by default as a browser fingerprinting defence, which makes sub-millisecond
    /// pass times meaningless; a native app has no such concern, so it's disabled.
    /// </summary>
    private DeviceHandle CreateDevice(
        InstanceHandle instance, AdapterHandle adapter, bool timestamps, out uint maxTextureSide)
    {
        // Without required limits a device gets WebGPU's defaults, 8,192 px a side for a 2D texture, so a
        // window across three 4K screens failed validation where the GPU takes 32,768. Ask for what the
        // adapter has, leaving every other limit at its default.
        Limits supported = default;
        WebGPU_FFI.AdapterGetLimits(adapter, &supported);
        maxTextureSide = Math.Max(DefaultMaxTextureSide, supported.MaxTextureDimension2D);
        Limits required = new();
        required.MaxTextureDimension2D = maxTextureSide;

        // "timestamp_quantization", null-terminated.
        byte* quantization = stackalloc byte[]
        {
            (byte)'t', (byte)'i', (byte)'m', (byte)'e', (byte)'s', (byte)'t', (byte)'a', (byte)'m', (byte)'p',
            (byte)'_', (byte)'q', (byte)'u', (byte)'a', (byte)'n', (byte)'t', (byte)'i', (byte)'z', (byte)'a',
            (byte)'t', (byte)'i', (byte)'o', (byte)'n', 0,
        };
        byte** disabled = stackalloc byte*[1];
        disabled[0] = quantization;
        var toggles = new DawnTogglesDescriptorFFI
        {
            Chain = new ChainedStruct { SType = SType.DawnTogglesDescriptor },
            DisabledToggleCount = 1,
            DisabledToggles = disabled,
        };
        FeatureName feature = FeatureName.TimestampQuery;
        byte* label = stackalloc byte[] { (byte)'g', (byte)'p', (byte)'u', (byte)'-', (byte)'c', (byte)'s', 0 };
        void* self = (void*)GCHandle.ToIntPtr(_self);
        var descriptor = new DeviceDescriptorFFI
        {
            NextInChain = timestamps ? &toggles.Chain : null,
            Label = StringViewFFI.CreateNullTerminated(label),
            RequiredFeatureCount = timestamps ? 1u : 0u,
            RequiredFeatures = timestamps ? &feature : null,
            RequiredLimits = &required,
            DeviceLostCallbackInfo = new DeviceLostCallbackInfoFFI
            {
                // Delivered from InstanceProcessEvents, so never after Dispose frees the GCHandle.
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnDeviceLost,
                Userdata1 = self,
            },
            UncapturedErrorCallbackInfo = new UncapturedErrorCallbackInfoFFI
            {
                Callback = &OnUncapturedError,
                Userdata1 = self,
            },
        };
        // The callback's state is native memory: given up on, the request may still finish at a later
        // InstanceProcessEvents, writing where this frame's stack was. Freed when it has, kept when it hasn't.
        var request = (DeviceRequest*)NativeMemory.AllocZeroed((nuint)sizeof(DeviceRequest));
        var info = new RequestDeviceCallbackInfoFFI
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnDeviceRequested,
            Userdata1 = request,
        };
        WebGPU_FFI.AdapterRequestDevice(adapter, &descriptor, info);
        for (int i = 0; i < 10_000 && Volatile.Read(ref request->Done) == 0; i++)
        {
            WebGPU_FFI.InstanceProcessEvents(instance);
            if (Volatile.Read(ref request->Done) == 0)
            {
                Thread.Sleep(1);
            }
        }

        if (Volatile.Read(ref request->Done) == 0)
        {
            throw new TimeoutException("wgpuAdapterRequestDevice did not finish in 10 s.");
        }

        DeviceRequest done = *request;
        NativeMemory.Free(request);
        if (done.Status != RequestDeviceStatus.Success || (nuint)done.Device == 0)
        {
            throw new InvalidOperationException($"wgpuAdapterRequestDevice failed ({done.Status}).");
        }

        return done.Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DawnTogglesDescriptorFFI
    {
        public ChainedStruct Chain;
        public nuint EnabledToggleCount;
        public byte** EnabledToggles;
        public nuint DisabledToggleCount;
        public byte** DisabledToggles;
    }

    private struct DeviceRequest
    {
        public int Done;
        public RequestDeviceStatus Status;
        public DeviceHandle Device;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnDeviceRequested(
        RequestDeviceStatus status, DeviceHandle device, StringViewFFI message, void* request, void* unused)
    {
        var deviceRequest = (DeviceRequest*)request;
        deviceRequest->Status = status;
        deviceRequest->Device = device;
        deviceRequest->Done = 1;
        if (status != RequestDeviceStatus.Success)
        {
            Console.Error.WriteLine(
                $"[gpu-cs] device request failed: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnUncapturedError(
        DeviceHandle* device, ErrorType type, StringViewFFI message, void* self, void* unused)
    {
        if (GCHandle.FromIntPtr((nint)self).Target is WebGpuRenderer renderer && renderer._lossReason == null)
        {
            renderer._deviceError ??= $"{type}: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}";
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnDeviceLost(
        DeviceHandle* device, DeviceLostReason reason, StringViewFFI message, void* self, void* unused)
    {
        if (reason is DeviceLostReason.Destroyed or DeviceLostReason.CallbackCancelled)
        {
            return;
        }

        if (GCHandle.FromIntPtr((nint)self).Target is WebGpuRenderer renderer)
        {
            renderer._lossReason ??= $"{reason}: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}";
        }
    }

    private static SurfaceHandle CreateSurface(InstanceHandle instance, NativeSurface native)
    {
        switch (native.Kind)
        {
            case NativeSurfaceKind.Wayland:
                {
                    var source = new SurfaceSourceWaylandSurfaceFFI
                    {
                        Chain = new ChainedStruct { SType = SType.SurfaceSourceWaylandSurface },
                        Display = (void*)native.Display,
                        Surface = (void*)native.Window,
                    };
                    return Create(instance, &source.Chain);
                }
            case NativeSurfaceKind.Xlib:
                {
                    var source = new SurfaceSourceXlibWindowFFI
                    {
                        Chain = new ChainedStruct { SType = SType.SurfaceSourceXlibWindow },
                        Display = (void*)native.Display,
                        Window = (ulong)native.Window,
                    };
                    return Create(instance, &source.Chain);
                }
            case NativeSurfaceKind.Win32:
                {
                    var source = new SurfaceSourceWindowsHWNDFFI
                    {
                        Chain = new ChainedStruct { SType = SType.SurfaceSourceWindowsHWND },
                        Hinstance = (void*)native.Display,
                        Hwnd = (void*)native.Window,
                    };
                    return Create(instance, &source.Chain);
                }
            case NativeSurfaceKind.MetalLayer:
                {
                    var source = new SurfaceSourceMetalLayerFFI
                    {
                        Chain = new ChainedStruct { SType = SType.SurfaceSourceMetalLayer },
                        Layer = (void*)native.Window,
                    };
                    return Create(instance, &source.Chain);
                }
            default:
                return default;
        }

        static SurfaceHandle Create(InstanceHandle instance, ChainedStruct* source)
        {
            var descriptor = new SurfaceDescriptorFFI { NextInChain = source };
            return WebGPU_FFI.InstanceCreateSurface(instance, &descriptor);
        }
    }

    private static TextureFormat PickFormat(ReadOnlySpan<TextureFormat> formats)
    {
        // Non-sRGB target: colours are authored and blended in sRGB space, matching browsers/CSS.
        foreach (TextureFormat format in formats)
        {
            if (format is TextureFormat.BGRA8Unorm or TextureFormat.RGBA8Unorm)
            {
                return format;
            }
        }

        return formats[0];
    }

    private static PresentMode PickPresentMode(ReadOnlySpan<PresentMode> modes, PresentPacing pacing)
    {
        PresentMode wanted = pacing switch
        {
            PresentPacing.Mailbox => PresentMode.Mailbox,
            PresentPacing.Immediate => PresentMode.Immediate,
            _ => PresentMode.Fifo,
        };
        return modes.Contains(wanted) ? wanted : PresentMode.Fifo;
    }

    private void CreatePipeline()
    {
        byte[] code = System.Text.Encoding.UTF8.GetBytes(QuadShader.Source);
        ShaderModuleHandle module;
        fixed (byte* codeBytes = code)
        {
            var wgsl = new ShaderSourceWGSLFFI
            {
                Chain = new ChainedStruct { SType = SType.ShaderSourceWGSL },
                Code = new StringViewFFI { Data = codeBytes, Length = (nuint)code.Length },
            };
            var descriptor = new ShaderModuleDescriptorFFI { NextInChain = &wgsl.Chain };
            module = WebGPU_FFI.DeviceCreateShaderModule(_device, &descriptor);
        }

        // Premultiplied alpha "over".
        var blend = new BlendState
        {
            Color = new BlendComponent
            {
                SrcFactor = BlendFactor.One,
                DstFactor = BlendFactor.OneMinusSrcAlpha,
                Operation = BlendOperation.Add,
            },
            Alpha = new BlendComponent
            {
                SrcFactor = BlendFactor.One,
                DstFactor = BlendFactor.OneMinusSrcAlpha,
                Operation = BlendOperation.Add,
            },
        };
        var target = new ColorTargetStateFFI { Format = _format, Blend = &blend, WriteMask = ColorWriteMask.All };
        byte* vertexEntry = stackalloc byte[]
        {
            (byte)'v', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0,
        };
        byte* fragmentEntry = stackalloc byte[]
        {
            (byte)'f', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0,
        };
        var fragment = new FragmentStateFFI
        {
            Module = module,
            EntryPoint = StringViewFFI.CreateNullTerminated(fragmentEntry),
            TargetCount = 1,
            Targets = &target,
        };
        var pipeline = new RenderPipelineDescriptorFFI
        {
            Vertex = new VertexStateFFI
            {
                Module = module,
                EntryPoint = StringViewFFI.CreateNullTerminated(vertexEntry),
            },
            Primitive = new PrimitiveState
            {
                Topology = PrimitiveTopology.TriangleStrip,
                FrontFace = FrontFace.CCW,
                CullMode = CullMode.None,
            },
            Multisample = new MultisampleState { Count = 1, Mask = 0xFFFFFFFF },
            Fragment = &fragment,
        };
        _pipeline = WebGPU_FFI.DeviceCreateRenderPipeline(_device, &pipeline);
        _bindGroupLayout = WebGPU_FFI.RenderPipelineGetBindGroupLayout(_pipeline, 0);
        WebGPU_FFI.ShaderModuleRelease(module);
    }

    private void CreateAtlas(int size)
    {
        ReleaseAtlas();
        var descriptor = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.R8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _atlasTexture = WebGPU_FFI.DeviceCreateTexture(_device, &descriptor);
        _atlasView = WebGPU_FFI.TextureCreateView(_atlasTexture, null);
        _atlasSize = size;
    }

    private void CreateColorAtlas(int size)
    {
        ReleaseColorAtlas();
        var descriptor = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.BGRA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _colorAtlasTexture = WebGPU_FFI.DeviceCreateTexture(_device, &descriptor);
        _colorAtlasView = WebGPU_FFI.TextureCreateView(_colorAtlasTexture, null);
        _colorAtlasSize = size;
    }

    private void CreateImageAtlas(int size)
    {
        ReleaseImageAtlas();
        var descriptor = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _imageAtlasTexture = WebGPU_FFI.DeviceCreateTexture(_device, &descriptor);
        _imageAtlasView = WebGPU_FFI.TextureCreateView(_imageAtlasTexture, null);
    }

    private void ReleaseImageAtlas()
    {
        if ((nuint)_imageAtlasView != 0)
        {
            WebGPU_FFI.TextureViewRelease(_imageAtlasView);
            _imageAtlasView = default;
        }

        if ((nuint)_imageAtlasTexture != 0)
        {
            WebGPU_FFI.TextureDestroy(_imageAtlasTexture);
            _imageAtlasTexture.Release();
            _imageAtlasTexture = default;
        }
    }

    /// <summary>
    /// Mirrors the image atlas page like the glyph pages: recreate and upload the used rows after growth or a clear,
    /// else the dirty rect.
    /// </summary>
    private void SyncImages(ImageCache? images)
    {
        AtlasPage? page = images?.Page;
        if (page == null)
        {
            return;
        }

        if (!ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion)
        {
            if (page.UsedHeight == 0 && _imageAtlasSource == null)
            {
                return; // nothing drawn yet: keep the 1×1 texture
            }

            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            CreateImageAtlas(page.Size);
            RebuildBindGroup();
            page.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_imageAtlasTexture, page, 0, 0, page.Size, page.UsedHeight);
            return;
        }

        if (page.TryTakeDirty(out int x, out int y, out int width, out int height))
        {
            UploadPage(_imageAtlasTexture, page, x, y, width, height);
        }
    }

    private void ReleaseColorAtlas()
    {
        if ((nuint)_colorAtlasView != 0)
        {
            WebGPU_FFI.TextureViewRelease(_colorAtlasView);
            _colorAtlasView = default;
        }

        if ((nuint)_colorAtlasTexture != 0)
        {
            WebGPU_FFI.TextureDestroy(_colorAtlasTexture);
            _colorAtlasTexture.Release();
            _colorAtlasTexture = default;
        }
    }

    private void ReleaseAtlas()
    {
        if ((nuint)_atlasView != 0)
        {
            WebGPU_FFI.TextureViewRelease(_atlasView);
            _atlasView = default;
        }

        if ((nuint)_atlasTexture != 0)
        {
            WebGPU_FFI.TextureDestroy(_atlasTexture);
            _atlasTexture.Release();
            _atlasTexture = default;
        }
    }

    /// <summary>
    /// Mirrors the glyph cache into the GPU atlases. After growth, a clear or device loss the texture is
    /// recreated (zeroed by the GPU) and only the page's used rows are uploaded; otherwise the dirty rect.
    /// A full 2048² colour page is 16 MiB, mostly zeros right after a clear.
    /// </summary>
    private void SyncAtlas(GlyphCache? cache)
    {
        if (cache == null)
        {
            return;
        }

        AtlasPage gray = cache.Gray;
        if (!ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion)
        {
            _atlasSource = cache;
            _atlasVersion = gray.Version;
            CreateAtlas(gray.Size);
            RebuildBindGroup();
            gray.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_atlasTexture, gray, 0, 0, gray.Size, gray.UsedHeight);
        }
        else if (gray.TryTakeDirty(out int x, out int y, out int width, out int height))
        {
            UploadPage(_atlasTexture, gray, x, y, width, height);
        }

        SyncPage(cache.Color);
    }

    private void SyncPage(AtlasPage? page)
    {
        if (page == null)
        {
            return;
        }

        if (!ReferenceEquals(page, _colorAtlasSource) || page.Version != _colorAtlasVersion)
        {
            _colorAtlasSource = page;
            _colorAtlasVersion = page.Version;
            CreateColorAtlas(page.Size);
            RebuildBindGroup();
            page.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_colorAtlasTexture, page, 0, 0, page.Size, page.UsedHeight);
            return;
        }

        if (page.TryTakeDirty(out int x, out int y, out int width, out int height))
        {
            UploadPage(_colorAtlasTexture, page, x, y, width, height);
        }
    }

    /// <summary>Glyph atlas texels uploaded so far, in bytes (diagnostics).</summary>
    public long AtlasUploadBytes { get; private set; }

    private void UploadPage(TextureHandle texture, AtlasPage page, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var destination = new TexelCopyTextureInfoFFI
        {
            Texture = texture,
            MipLevel = 0,
            Origin = new Origin3D { X = (uint)x, Y = (uint)y, Z = 0 },
            Aspect = TextureAspect.All,
        };
        int bytesPerPixel = page.BytesPerPixel;
        int rowBytes = page.Size * bytesPerPixel;
        var layout = new TexelCopyBufferLayout
        {
            Offset = 0,
            BytesPerRow = (uint)rowBytes,
            RowsPerImage = (uint)height,
        };
        var extent = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
        int start = ((y * page.Size) + x) * bytesPerPixel;
        AtlasUploadBytes += (long)width * height * bytesPerPixel;
        fixed (byte* pixels = &page.Pixels[start])
        {
            WebGPU_FFI.QueueWriteTexture(
                _queue,
                &destination,
                pixels,
                (nuint)(((height - 1) * rowBytes) + (width * bytesPerPixel)),
                &layout,
                &extent);
        }
    }

    /// <summary>
    /// Sizes the quad buffer and uploads the whole glyph atlas ahead of the first frame, so a renderer
    /// created to replace a lost one doesn't grow (and allocate) inside measured frames.
    /// </summary>
    public void Prepare(int quadCapacity, GlyphCache? glyphs, ImageCache? images = null)
    {
        int before = QuadBufferGrowths;
        EnsureQuadCapacity(quadCapacity);
        QuadBufferGrowths = before;
        SyncAtlas(glyphs);
        SyncImages(images);
    }

    /// <summary>Times the GPU quad buffer was replaced by a larger one (not counting the first).</summary>
    public int QuadBufferGrowths { get; private set; }

    private void EnsureQuadCapacity(int count)
    {
        if ((ulong)count <= _quadCapacity)
        {
            return;
        }

        ulong capacity = Math.Max(256, _quadCapacity);
        while (capacity < (ulong)count)
        {
            capacity *= 2;
        }

        // Growth is rare (amortised doubling); it allocates, steady state does not.
        if (_quadCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        ReleaseQuadResources();
        _quadCapacity = capacity;
        var descriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Storage | BufferUsage.CopyDst,
            Size = capacity * QuadPrimitive.SizeInBytes,
        };
        _quadBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &descriptor);
        RebuildBindGroup();
    }

    private void EnsureTransformCapacity(int count)
    {
        if ((ulong)count <= _transformCapacity)
        {
            return;
        }

        ulong capacity = Math.Max(16, _transformCapacity);
        while (capacity < (ulong)count)
        {
            capacity *= 2;
        }

        if (_transformCapacity > 0)
        {
            QuadBufferGrowths++;
        }

        if ((nuint)_bindGroup != 0)
        {
            _bindGroup.Release();
            _bindGroup = default;
        }

        if ((nuint)_transformBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_transformBuffer);
            _transformBuffer.Release();
            _transformBuffer = default;
        }

        _transformCapacity = capacity;
        var descriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.Storage | BufferUsage.CopyDst,
            Size = capacity * TransformPrimitive.SizeInBytes,
        };
        _transformBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &descriptor);
        RebuildBindGroup();
    }

    private void RebuildBindGroup()
    {
        bool buffersMissing = (nuint)_quadBuffer == 0 || (nuint)_transformBuffer == 0
            || (nuint)_glassBuffer == 0 || (nuint)_liquidBuffer == 0;
        if (buffersMissing || (nuint)_backdropView == 0 || (nuint)_noLayerView == 0)
        {
            return;
        }

        if ((nuint)_bindGroup != 0)
        {
            _bindGroup.Release();
            _bindGroup = default;
        }

        ReleaseLayerBindGroups();
        _bindGroup = CreateQuadBindGroup(LayerSource(0));
        for (int layerDepth = 1; layerDepth <= _layerDepths; layerDepth++)
        {
            _layerBindGroups[layerDepth] = CreateQuadBindGroup(LayerSource(layerDepth));
        }
    }

    private BindGroupHandle CreateQuadBindGroup(TextureViewHandle layer)
    {
        BindGroupEntryFFI* entries = stackalloc BindGroupEntryFFI[11];
        entries[0] = new BindGroupEntryFFI { Binding = 0, Buffer = _globalsBuffer, Size = (ulong)sizeof(Globals) };
        entries[1] = new BindGroupEntryFFI
        {
            Binding = 1,
            Buffer = _quadBuffer,
            Size = _quadCapacity * QuadPrimitive.SizeInBytes,
        };
        entries[2] = new BindGroupEntryFFI { Binding = 2, TextureView = _atlasView };
        entries[3] = new BindGroupEntryFFI { Binding = 3, TextureView = _colorAtlasView };
        entries[4] = new BindGroupEntryFFI { Binding = 4, TextureView = _imageAtlasView };
        entries[5] = new BindGroupEntryFFI
        {
            Binding = 5,
            Buffer = _transformBuffer,
            Size = _transformCapacity * TransformPrimitive.SizeInBytes,
        };
        entries[6] = new BindGroupEntryFFI { Binding = 6, TextureView = _backdropView };
        entries[7] = new BindGroupEntryFFI { Binding = 7, Sampler = _sampler };
        entries[8] = new BindGroupEntryFFI
        {
            Binding = 8,
            Buffer = _glassBuffer,
            Size = _glassCapacity * GlassPrimitive.SizeInBytes,
        };
        entries[9] = new BindGroupEntryFFI
        {
            Binding = 9,
            Buffer = _liquidBuffer,
            Size = _liquidCapacity * LiquidShape.SizeInBytes,
        };
        entries[10] = new BindGroupEntryFFI { Binding = 10, TextureView = layer };
        var descriptor = new BindGroupDescriptorFFI { Layout = _bindGroupLayout, EntryCount = 11, Entries = entries };
        return WebGPU_FFI.DeviceCreateBindGroup(_device, &descriptor);
    }

    private void ReleaseQuadResources()
    {
        if ((nuint)_bindGroup != 0)
        {
            _bindGroup.Release();
            _bindGroup = default;
        }

        ReleaseLayerBindGroups();
        if ((nuint)_quadBuffer != 0)
        {
            WebGPU_FFI.BufferDestroy(_quadBuffer);
            _quadBuffer.Release();
            _quadBuffer = default;
        }
    }

    // ---- GPU timing ---------------------------------------------------------------------------
    // Each timed frame writes a timestamp at the start and end of its render pass into its own
    // pair of queries, resolves them, and copies them into that slot's readback buffer, which is
    // then mapped asynchronously. Callbacks only fire inside InstanceProcessEvents (called at the
    // start of each frame), so results arrive a frame or two late and nothing blocks. When every
    // slot is still in flight the frame simply isn't timed. All of it runs on raw handles, so a
    // steady-state frame still allocates nothing.
    private const int TimingSlots = 4;
    private const uint ResolveStride = 256; // resolve destination offsets must be 256-aligned
    private const int SlotFree = 0;
    private const int SlotPending = 1;
    private const int SlotMapped = 2;
    private const int SlotFailed = 3;
    private QuerySetHandle _querySet;
    private BufferHandle _resolveBuffer;
    private readonly BufferHandle[] _readbackBuffers = new BufferHandle[TimingSlots];
    // Written by the map callback through a raw pointer. Native memory, deliberately never freed:
    // Dawn may still deliver a cancelled callback while the instance is torn down, after this
    // object is gone, and 16 bytes per renderer is a fair price for never writing freed memory.
    private int* _slotState;
    private int _nextSlot;

    /// <summary>True when the device supports timestamp queries and GPU pass times are being measured.</summary>
    public bool GpuTimingSupported => (nuint)_querySet != 0;

    /// <summary>Receives the GPU duration of each timed render pass, in microseconds (when supported).</summary>
    public Diagnostics.SampleWindow? GpuTimes { get; set; }

    private void CreateTiming()
    {
        var querySetDescriptor = new QuerySetDescriptorFFI { Type = QueryType.Timestamp, Count = 2 * TimingSlots };
        _querySet = WebGPU_FFI.DeviceCreateQuerySet(_device, &querySetDescriptor);
        if ((nuint)_querySet == 0)
        {
            return;
        }

        var resolveDescriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.QueryResolve | BufferUsage.CopySrc,
            Size = ResolveStride * TimingSlots,
        };
        _resolveBuffer = WebGPU_FFI.DeviceCreateBuffer(_device, &resolveDescriptor);
        for (int i = 0; i < TimingSlots; i++)
        {
            var readbackDescriptor = new BufferDescriptorFFI
            {
                Usage = BufferUsage.MapRead | BufferUsage.CopyDst,
                Size = 16,
            };
            _readbackBuffers[i] = WebGPU_FFI.DeviceCreateBuffer(_device, &readbackDescriptor);
        }

        _slotState = (int*)NativeMemory.AllocZeroed(TimingSlots, sizeof(int));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnTimingMapped(MapAsyncStatus status, StringViewFFI message, void* state, void* unused)
        => *(int*)state = status == MapAsyncStatus.Success ? SlotMapped : SlotFailed;

    /// <summary>Delivers finished map callbacks and records the pass times they carry.</summary>
    private void HarvestTiming()
    {
        WebGPU_FFI.InstanceProcessEvents(_instanceHandle);
        for (int i = 0; i < TimingSlots; i++)
        {
            int state = Volatile.Read(ref _slotState[i]);
            if (state == SlotMapped)
            {
                ulong* timestamps = (ulong*)WebGPU_FFI.BufferGetConstMappedRange(_readbackBuffers[i], 0, 16);
                // Timestamps are nanoseconds; a reset or reordered pair (end < begin) is discarded.
                if (timestamps != null && timestamps[1] > timestamps[0])
                {
                    GpuTimes?.Add((timestamps[1] - timestamps[0]) / 1e3);
                }

                WebGPU_FFI.BufferUnmap(_readbackBuffers[i]);
                _slotState[i] = SlotFree;
            }
            else if (state == SlotFailed)
            {
                _slotState[i] = SlotFree;
            }
        }
    }

    private int TakeTimingSlot()
    {
        for (int offset = 0; offset < TimingSlots; offset++)
        {
            int slot = (_nextSlot + offset) % TimingSlots;
            if (_slotState[slot] != SlotFree)
            {
                continue;
            }

            _nextSlot = (slot + 1) % TimingSlots;
            return slot;
        }

        return -1;
    }

    private void ReleaseTiming()
    {
        if ((nuint)_querySet == 0)
        {
            return;
        }

        for (int i = 0; i < TimingSlots; i++)
        {
            WebGPU_FFI.BufferDestroy(_readbackBuffers[i]);
            WebGPU_FFI.BufferRelease(_readbackBuffers[i]);
            _readbackBuffers[i] = default;
        }

        WebGPU_FFI.BufferDestroy(_resolveBuffer);
        WebGPU_FFI.BufferRelease(_resolveBuffer);
        _resolveBuffer = default;
        WebGPU_FFI.QuerySetDestroy(_querySet);
        WebGPU_FFI.QuerySetRelease(_querySet);
        _querySet = default;
        WebGPU_FFI.InstanceProcessEvents(_instanceHandle); // flush the cancelled map callbacks now
    }

    /// <summary>
    /// Records the new drawable size; the surface is reconfigured before the next frame. A frame already acquired keeps
    /// the size it was acquired at: a resize that arrives between acquiring and drawing (the render loop drains late
    /// commands then) would otherwise size the backdrop copies for a surface that isn't that big yet.
    /// </summary>
    public void Resize(int pixelWidth, int pixelHeight)
    {
        // A window past the device's longest texture side is drawn as far as that side goes, not refused.
        uint width = Math.Min((uint)Math.Max(0, pixelWidth), _maxTextureSide);
        uint height = Math.Min((uint)Math.Max(0, pixelHeight), _maxTextureSide);
        bool configuredAtSize = _configured && width == _width && height == _height;
        if (width == _wantWidth && height == _wantHeight && (_needsReconfigure || configuredAtSize))
        {
            return;
        }

        _wantWidth = width;
        _wantHeight = height;
        if ((nuint)_frameTexture == 0)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private uint _wantWidth, _wantHeight;

    /// <summary>
    /// A size has been asked for that the surface isn't configured at yet: the next frame is drawn at it, and a frame
    /// already acquired when it came was drawn at the size before.
    /// </summary>
    public bool ResizePending => _needsReconfigure;

    /// <summary>WebGPU's default for a 2D texture's side, what every adapter gives.</summary>
    private const uint DefaultMaxTextureSide = 8192;

    /// <summary>The longest side of a 2D texture the device takes, the adapter's own.</summary>
    internal uint MaxTextureSide => _maxTextureSide;

    private uint _maxTextureSide = DefaultMaxTextureSide;

    private void Configure()
    {
        _needsReconfigure = false;
        _width = Math.Min(_wantWidth, _maxTextureSide); // a device after a loss may take less
        _height = Math.Min(_wantHeight, _maxTextureSide);
        if (IsOffscreen)
        {
            ReleaseTarget();
            if (_width == 0 || _height == 0)
            {
                return;
            }

            var descriptor = new TextureDescriptorFFI
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                Dimension = TextureDimension.D2,
                Size = new Extent3D { Width = _width, Height = _height, DepthOrArrayLayers = 1 },
                Format = _format,
                MipLevelCount = 1,
                SampleCount = 1,
            };
            _targetTexture = WebGPU_FFI.DeviceCreateTexture(_device, &descriptor);
            _configured = true;
            return;
        }

        if (_width == 0 || _height == 0)
        {
            if (_configured)
            {
                _surface.Unconfigure();
                _configured = false;
            }

            return;
        }

        var config = new SurfaceConfigurationFFI
        {
            Device = _device,
            Format = _format,
            Usage = TextureUsage.RenderAttachment | (_surfaceCopySource ? TextureUsage.CopySrc : 0),
            Width = _width,
            Height = _height,
            AlphaMode = _alphaMode,
            PresentMode = _presentMode,
        };
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        _surface.Configure(&config);
        _configured = true;
        if (Diagnostics.ResizeTrace.Enabled)
        {
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Diagnostics.ResizeTrace.Log("render", $"surface configured {_width}x{_height} in {elapsed:F2} ms");
        }
    }

    /// <summary>
    /// Acquires the next drawable. With FIFO this is where the thread waits for a free swapchain
    /// image, so callers should sample the animation clock *after* this returns.
    /// </summary>
    public FrameStatus BeginFrame()
    {
        // Delivers a pending device-lost callback (and finished timing maps). Cheap when nothing is queued.
        WebGPU_FFI.InstanceProcessEvents(_instanceHandle);
        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        if (_needsReconfigure)
        {
            Configure();
        }

        if (!_configured)
        {
            return FrameStatus.Skipped;
        }

        if (IsOffscreen)
        {
            while (Volatile.Read(ref *_offscreenInFlight) >= OffscreenFramesInFlight && _lossReason == null)
            {
                Thread.Yield();
                WebGPU_FFI.InstanceProcessEvents(_instanceHandle);
            }

            _frameTexture = _targetTexture;
            return FrameStatus.Presented;
        }

        SurfaceTextureFFI surfaceTexture = default;
        _surface.GetCurrentTexture(&surfaceTexture);
        switch (surfaceTexture.Status)
        {
            case SurfaceGetCurrentTextureStatus.SuccessOptimal:
                _frameTexture = surfaceTexture.Texture;
                return FrameStatus.Presented;
            case SurfaceGetCurrentTextureStatus.SuccessSuboptimal:
                _frameTexture = surfaceTexture.Texture;
                _needsReconfigure = true; // e.g. size changed under us; fix after this frame
                return FrameStatus.Presented;
            case SurfaceGetCurrentTextureStatus.Timeout:
                if ((nuint)surfaceTexture.Texture != 0)
                {
                    surfaceTexture.Texture.Release();
                }

                return FrameStatus.Skipped;
            default: // Outdated, Lost, Error
                if ((nuint)surfaceTexture.Texture != 0)
                {
                    surfaceTexture.Texture.Release();
                }

                Configure();
                return FrameStatus.SurfaceReconfigured;
        }
    }

    /// <summary>Encodes the scene into the acquired drawable, submits and presents. Allocation-free.</summary>
    public void EndFrame(
        Scene.Scene scene, ColorF clear, float scale, GlyphCache? glyphs = null, ImageCache? images = null,
        Action? beforePresent = null)
    {
        if ((nuint)_frameTexture == 0)
        {
            return;
        }

        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        SyncAtlas(glyphs);
        SyncImages(images);
        int slot = -1;
        if ((nuint)_querySet != 0)
        {
            HarvestTiming();
            slot = TakeTimingSlot();
        }

        var globals = new Globals
        {
            ViewportWidth = _width,
            ViewportHeight = _height,
            Scale = scale,
            OriginX = Origin,
            OriginY = Origin,
        };
        WebGPU_FFI.QueueWriteBuffer(_queue, _globalsBuffer, 0, &globals, (nuint)sizeof(Globals));
        if (quads.Length > 0)
        {
            fixed (QuadPrimitive* quadData = quads)
            {
                WebGPU_FFI.QueueWriteBuffer(
                    _queue, _quadBuffer, 0, quadData, (nuint)(quads.Length * QuadPrimitive.SizeInBytes));
            }

            // Index 0 (no transform) is never read; upload only when something is transformed.
            if (transforms.Length > 1)
            {
                fixed (TransformPrimitive* transformData = transforms)
                {
                    WebGPU_FFI.QueueWriteBuffer(
                        _queue,
                        _transformBuffer,
                        0,
                        transformData,
                        (nuint)(transforms.Length * TransformPrimitive.SizeInBytes));
                }
            }
        }

        ReadOnlySpan<LiquidShape> liquids = scene.LiquidShapes;
        if (liquids.Length > 0)
        {
            EnsureLiquidCapacity(liquids.Length);
            fixed (LiquidShape* liquidData = liquids)
            {
                WebGPU_FFI.QueueWriteBuffer(
                    _queue, _liquidBuffer, 0, liquidData, (nuint)(liquids.Length * LiquidShape.SizeInBytes));
            }
        }

        // Glass: plan where the frame splits and which backdrops need blurring (see WebGpuRenderer.Backdrop.cs).
        ReadOnlySpan<GlassPrimitive> glasses = scene.Glasses;
        int segments = 0;
        LastBackdropBlurs = 0;
        if (glasses.Length > 0 && quads.Length > 0)
        {
            EnsureGlassCapacity(glasses.Length);
            glasses.CopyTo(_glassUpload);
            for (int i = 0; i < glasses.Length; i++)
            {
                _glassUpload[i].Look.Z = -1;
            }

            if (_surfaceCopySource)
            {
                EnsureBackdropTextures();
                segments = PlanBackdrops(quads, transforms, glasses);
                for (int segmentIndex = 0; segmentIndex < segments; segmentIndex++)
                {
                    ref Segment segment = ref _segments[segmentIndex];
                    Regions regions = RegionsOf(segment, scale);
                    ulong hash = BackdropHash(quads, transforms, liquids, segment, regions, scale, clear);
                    segment.Reused = _layerValid[segment.Layer] && _layerHash[segment.Layer] == hash;
                    _layerHash[segment.Layer] = hash;
                    _layerValid[segment.Layer] = true;
                    if (!segment.Reused)
                    {
                        PrepareBlur(segmentIndex, regions);
                        LastBackdropBlurs++;
                    }
                }

                if (LastBackdropBlurs > 0)
                {
                    fixed (BlurPass* blurPassData = _blurPasses)
                    {
                        WebGPU_FFI.QueueWriteBuffer(
                            _queue,
                            _blurPassBuffer,
                            0,
                            blurPassData,
                            (nuint)(segments * PassesPerSegment * sizeof(BlurPass)));
                    }
                }
            }

            fixed (GlassPrimitive* glassData = _glassUpload)
            {
                WebGPU_FFI.QueueWriteBuffer(
                    _queue, _glassBuffer, 0, glassData, (nuint)(glasses.Length * GlassPrimitive.SizeInBytes));
            }
        }

        LastBackdropSegments = segments;

        TextureViewHandle view = _frameTexture.CreateView((TextureViewDescriptorFFI*)null);
        CommandEncoderHandle encoder = WebGPU_FFI.DeviceCreateCommandEncoder(_device, null);

        // One pass without glass or layers. With glass, a pass before each segment's first glass quad, and its
        // backdrop between; with layers, a pass into each layer's texture and one going on after it (Layers.cs).
        ReadOnlySpan<LayerSpan> layers = scene.Layers;
        int passes = PlanPasses(quads, layers, segments);
        LastLayers = layers.Length;
        LastPasses = passes;
        for (int passIndex = 0; passIndex < passes; passIndex++)
        {
            ref Pass planned = ref _passes[passIndex];
            bool last = passIndex == passes - 1;
            // A pass going on with nothing to draw and nothing to clear does nothing.
            if (!planned.Clear && planned.End <= planned.Start && !last && passIndex > 0)
            {
                if (planned.Backdrop >= 0 && !_segments[planned.Backdrop].Reused)
                {
                    EncodeBackdrop(encoder, planned.Backdrop, RegionsOf(_segments[planned.Backdrop], scale));
                }

                continue;
            }

            var color = new RenderPassColorAttachmentFFI
            {
                View = planned.Target == 0 ? view : _layerViews[planned.Target],
                LoadOp = planned.Target == 0 && planned.Clear ? LoadOp.Clear : LoadOp.Load,
                StoreOp = StoreOp.Store,
                DepthSlice = uint.MaxValue,
                // Clear colour is premultiplied like everything else.
                ClearValue = new Color(clear.R * clear.A, clear.G * clear.A, clear.B * clear.A, clear.A),
            };
            var passDesc = new RenderPassDescriptorFFI { ColorAttachmentCount = 1, ColorAttachments = &color };
            var timestamps = new PassTimestampWritesFFI
            {
                QuerySet = _querySet,
                BeginningOfPassWriteIndex = passIndex == 0 ? (uint)(2 * slot) : uint.MaxValue,
                EndOfPassWriteIndex = last ? (uint)((2 * slot) + 1) : uint.MaxValue,
            };
            if (slot >= 0 && (passIndex == 0 || last))
            {
                passDesc.TimestampWrites = &timestamps;
            }

            RenderPassEncoderHandle pass = WebGPU_FFI.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (planned.Target > 0)
            {
                // A layer's texture may be bigger than the window: drawn as on the window's own.
                WebGPU_FFI.RenderPassEncoderSetViewport(pass, 0, 0, _width, _height, 0, 1);
                // Only the layer's own area: cleared to nothing, then drawn into.
                LayerScissor(
                    quads[planned.Area],
                    scale,
                    out uint sx,
                    out uint sy,
                    out uint scissorWidth,
                    out uint scissorHeight);
                WebGPU_FFI.RenderPassEncoderSetScissorRect(pass, sx, sy, scissorWidth, scissorHeight);
                if (planned.Clear && scissorWidth > 0 && scissorHeight > 0)
                {
                    WebGPU_FFI.RenderPassEncoderSetPipeline(pass, _clearPipeline);
                    WebGPU_FFI.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
                }
            }

            if (planned.End > planned.Start)
            {
                WebGPU_FFI.RenderPassEncoderSetPipeline(pass, _pipeline);
                WebGPU_FFI.RenderPassEncoderSetBindGroup(pass, 0, BindGroupAt(planned.Target), 0, null);
                // One instanced draw for every quad in the pass.
                WebGPU_FFI.RenderPassEncoderDraw(pass, 4, (uint)(planned.End - planned.Start), 0, (uint)planned.Start);
            }

            WebGPU_FFI.RenderPassEncoderEnd(pass);
            WebGPU_FFI.RenderPassEncoderRelease(pass);
            if (planned.Backdrop >= 0 && !_segments[planned.Backdrop].Reused)
            {
                EncodeBackdrop(encoder, planned.Backdrop, RegionsOf(_segments[planned.Backdrop], scale));
            }
        }

        if (slot >= 0)
        {
            WebGPU_FFI.CommandEncoderResolveQuerySet(
                encoder, _querySet, (uint)(2 * slot), 2, _resolveBuffer, (ulong)(slot * ResolveStride));
            WebGPU_FFI.CommandEncoderCopyBufferToBuffer(
                encoder, _resolveBuffer, (ulong)(slot * ResolveStride), _readbackBuffers[slot], 0, 16);
        }

        CommandBufferHandle commands = WebGPU_FFI.CommandEncoderFinish(encoder, null);
        WebGPU_FFI.QueueSubmit(_queue, 1, &commands);
        WebGPU_FFI.CommandBufferRelease(commands);
        WebGPU_FFI.CommandEncoderRelease(encoder);
        WebGPU_FFI.TextureViewRelease(view);
        if (slot >= 0)
        {
            _slotState[slot] = SlotPending;
            var info = new BufferMapCallbackInfoFFI
            {
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnTimingMapped,
                Userdata1 = &_slotState[slot],
            };
            WebGPU_FFI.BufferMapAsync(_readbackBuffers[slot], MapMode.Read, 0, 16, info);
        }

        if (IsOffscreen)
        {
            _frameTexture = default; // _targetH keeps the frame for ReadPixels
            (*_offscreenInFlight)++;
            var done = new QueueWorkDoneCallbackInfoFFI
            {
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnOffscreenFrameDone,
                Userdata1 = _offscreenInFlight,
            };
            WebGPU_FFI.QueueOnSubmittedWorkDone(_queue, done);
            return;
        }

        beforePresent?.Invoke(); // the frame's work is with the GPU: a wait here costs it nothing
        _surface.Present();
        _frameTexture.Release();
        _frameTexture = default;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnOffscreenFrameDone(
        QueueWorkDoneStatus status, StringViewFFI message, void* count, void* unused)
        => (*(int*)count)--; // done, failed or cancelled, the frame no longer waits on the GPU

    private void ReleaseTarget()
    {
        if ((nuint)_targetTexture == 0)
        {
            return;
        }

        WebGPU_FFI.TextureDestroy(_targetTexture);
        WebGPU_FFI.TextureRelease(_targetTexture);
        _targetTexture = default;
        _configured = false;
    }

    private struct ReadbackState
    {
        public int Done; public MapAsyncStatus Status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnReadbackMapped(MapAsyncStatus status, StringViewFFI message, void* state, void* unused)
    {
        var readback = (ReadbackState*)state;
        readback->Status = status;
        readback->Done = 1;
    }

    /// <summary>
    /// Offscreen only: copies the last rendered frame into <paramref name="rgba"/> (width × height × 4 bytes,
    /// rows top to bottom, premultiplied RGBA as rendered). Waits for the GPU. Allocates a staging buffer per
    /// call: for tests, not per frame.
    /// </summary>
    public void ReadPixels(Span<byte> rgba)
    {
        if (!IsOffscreen)
        {
            throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        }

        if ((nuint)_targetTexture == 0)
        {
            throw new InvalidOperationException("Nothing has been rendered.");
        }

        int width = (int)_width, height = (int)_height;
        if (rgba.Length < width * height * 4)
        {
            throw new ArgumentException("Buffer too small.", nameof(rgba));
        }

        uint stride = (uint)(((width * 4) + 255) & ~255); // copies need 256-byte row alignment
        ulong size = stride * (ulong)height;
        var readbackDescriptor = new BufferDescriptorFFI
        {
            Usage = BufferUsage.MapRead | BufferUsage.CopyDst,
            Size = size,
        };
        BufferHandle staging = WebGPU_FFI.DeviceCreateBuffer(_device, &readbackDescriptor);
        try
        {
            CommandEncoderHandle encoder = WebGPU_FFI.DeviceCreateCommandEncoder(_device, null);
            var source = new TexelCopyTextureInfoFFI
            {
                Texture = _targetTexture,
                MipLevel = 0,
                Aspect = TextureAspect.All,
            };
            var destination = new TexelCopyBufferInfoFFI
            {
                Layout = new TexelCopyBufferLayout { Offset = 0, BytesPerRow = stride, RowsPerImage = (uint)height },
                Buffer = staging,
            };
            var extent = new Extent3D { Width = (uint)width, Height = (uint)height, DepthOrArrayLayers = 1 };
            WebGPU_FFI.CommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &extent);
            CommandBufferHandle commands = WebGPU_FFI.CommandEncoderFinish(encoder, null);
            WebGPU_FFI.QueueSubmit(_queue, 1, &commands);
            WebGPU_FFI.CommandBufferRelease(commands);
            WebGPU_FFI.CommandEncoderRelease(encoder);

            // Native memory: on a timeout the buffer is destroyed below and its callback still comes, aborted, at a
            // later InstanceProcessEvents. Freed once it has come, kept if it hasn't.
            var state = (ReadbackState*)NativeMemory.AllocZeroed((nuint)sizeof(ReadbackState));
            var info = new BufferMapCallbackInfoFFI
            {
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnReadbackMapped,
                Userdata1 = state,
            };
            WebGPU_FFI.BufferMapAsync(staging, MapMode.Read, 0, (nuint)size, info);
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (30 * System.Diagnostics.Stopwatch.Frequency);
            while (Volatile.Read(ref state->Done) == 0)
            {
                WebGPU_FFI.InstanceProcessEvents(_instanceHandle);
                if (Volatile.Read(ref state->Done) != 0)
                {
                    break;
                }

                if (System.Diagnostics.Stopwatch.GetTimestamp() > deadline)
                {
                    throw new TimeoutException("GPU readback did not finish in 30 s.");
                }

                Thread.Yield();
            }

            MapAsyncStatus status = state->Status;
            NativeMemory.Free(state);
            if (status != MapAsyncStatus.Success)
            {
                throw new InvalidOperationException($"GPU readback failed ({status}).");
            }

            byte* mapped = (byte*)WebGPU_FFI.BufferGetConstMappedRange(staging, 0, (nuint)size);
            for (int y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>(mapped + (y * stride), width * 4).CopyTo(rgba.Slice(y * width * 4, width * 4));
            }

            WebGPU_FFI.BufferUnmap(staging);
        }
        finally
        {
            WebGPU_FFI.BufferDestroy(staging);
            WebGPU_FFI.BufferRelease(staging);
        }
    }

    /// <summary>Drawable size in pixels (offscreen: the target's size).</summary>
    public int PixelWidth => (int)_width;
    public int PixelHeight => (int)_height;

    /// <summary>
    /// Releases the surface before its device is destroyed: the Surface's destructor detaches its last
    /// swapchain, which hands that swapchain's Vulkan objects to the device's deleter.
    /// </summary>
    private void ReleaseSurface()
    {
        if ((nuint)_frameTexture != 0)
        {
            _frameTexture.Release();
            _frameTexture = default;
        }

        if (_configured && !IsOffscreen)
        {
            _surface.Unconfigure();
        }

        _configured = false;
        if ((nuint)_surface != 0)
        {
            _surface.Release();
            _surface = default;
        }
    }

    public void Dispose()
    {
        if ((nuint)_device != 0 || (nuint)_surface != 0)
        {
            ReleaseSurface();
            ReleaseDeviceResources();
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        if (_instance != null)
        {
            DawnInstances.Return(_instance);
        }

        _instance = null;
    }
}

/// <summary>
/// Dawn instances are never destroyed: a closed window's goes back here for the next window. On NVIDIA's
/// Wayland driver (620.70 seen) destroying a Vulkan instance clears the driver's libwayland function table
/// for the whole process, so every window still open crashed on its next acquire (a call through null in
/// <c>wl_display_dispatch_queue_pending</c>), or the next window crashed as it opened. The number alive is
/// the most windows ever open at once.
/// </summary>
internal static class DawnInstances
{
    private static readonly Stack<Instance> FreeInstances = new();
    private static readonly List<Instance> LiveInstances = []; // holds them all, so none is ever finalized

    public static Instance Rent()
    {
        lock (FreeInstances)
        {
            if (FreeInstances.TryPop(out Instance? reused))
            {
                return reused;
            }

            Instance made = WebGPU.CreateInstance() ?? throw new InvalidOperationException(
                "wgpuCreateInstance failed (Dawn not loadable?).");
            LiveInstances.Add(made);
            return made;
        }
    }

    /// <summary>Its devices and surfaces are released and their callbacks delivered.</summary>
    public static void Return(Instance instance)
    {
        lock (FreeInstances)
        {
            FreeInstances.Push(instance);
        }
    }

    public static int Created
    {
        get
        {
            lock (FreeInstances)
            {
                return LiveInstances.Count;
            }
        }
    }
}
