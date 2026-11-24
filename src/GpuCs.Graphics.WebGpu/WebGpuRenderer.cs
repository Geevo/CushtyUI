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

public enum FrameStatus { Presented, Skipped, SurfaceReconfigured, DeviceLost }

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
        public float ViewportW, ViewportH, Scale, Pad;
        public float OriginX, OriginY, Pad2, Pad3;
    }

    private Instance? _instance;
    private readonly NativeSurface _native;
    private AdapterHandle _adapterH;
    private TextureHandle _atlasH;
    private TextureViewHandle _atlasViewH;
    private BindGroupLayoutHandle _bindGroupLayoutH;
    private int _atlasSize;
    private int _atlasVersion = -1;
    private GlyphCache? _atlasSource;
    // Colour (emoji) page: a 1×1 placeholder until the cache has one.
    private TextureHandle _colorAtlasH;
    private TextureViewHandle _colorAtlasViewH;
    private int _colorAtlasSize;
    private int _colorAtlasVersion = -1;
    private AtlasPage? _colorAtlasSource;
    private TextureHandle _imageAtlasH;
    private TextureViewHandle _imageAtlasViewH;
    private int _imageAtlasVersion = -1;
    private AtlasPage? _imageAtlasSource;

    // Raw handles we hold our own reference on; released explicitly in Dispose.
    private SurfaceHandle _surfaceH;
    private DeviceHandle _deviceH;
    private QueueHandle _queueH;
    private RenderPipelineHandle _pipelineH;
    private BufferHandle _globalsH;
    private BufferHandle _quadH;
    private BindGroupHandle _bindGroupH;

    private TextureFormat _format;
    private PresentMode _presentMode;
    private CompositeAlphaMode _alphaMode;
    private bool _canBlend;
    private float _origin;

    /// <summary>
    /// Whether the surface can be composited over what's behind the window (premultiplied alpha), so a window can
    /// draw its own shadow in a transparent margin round it.
    /// </summary>
    public bool CanBeTransparent => _canBlend;

    /// <summary>
    /// The surface is composited with its alpha (premultiplied), so what isn't drawn shows what's behind the window.
    /// Only where <see cref="CanBeTransparent"/>; takes effect at the next frame.
    /// </summary>
    public bool Transparent
    {
        get => _alphaMode == CompositeAlphaMode.Premultiplied;
        set
        {
            CompositeAlphaMode mode = value && _canBlend ? CompositeAlphaMode.Premultiplied : CompositeAlphaMode.Auto;
            if (mode == _alphaMode) return;
            _alphaMode = mode;
            _needsReconfigure = true;
        }
    }

    /// <summary>
    /// Physical px between the surface's top left and the scene's origin: the margin a window with its own frame
    /// draws its shadow in. The scene's negative coordinates land in it.
    /// </summary>
    public float Origin { get => _origin; set => _origin = value; }
    private ulong _quadCapacity;
    private BufferHandle _transformH;
    private ulong _transformCapacity;
    private uint _width, _height;
    private bool _configured;
    private bool _needsReconfigure;
    private TextureHandle _frameTexture;
    private InstanceHandle _instanceH;
    private volatile string? _deviceError;
    private volatile string? _lossReason;

    // Lets the native error / device-lost callbacks find this renderer; freed in Dispose.
    private GCHandle _self;

    public string AdapterName { get; }
    public string BackendName { get; }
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
        if ((nuint)_deviceH == 0) return;
        byte* msg = stackalloc byte[] { (byte)'f', (byte)'o', (byte)'r', (byte)'c', (byte)'e', (byte)'d', 0 };
        DeviceForceLoss(_deviceH, DeviceLostReason.Unknown, StringViewFFI.CreateNullTerminated(msg));
    }

    public WebGpuRenderer(NativeSurface native, int pixelWidth, int pixelHeight, PresentPacing pacing = PresentPacing.Fifo)
    {
        DawnRuntime.EnsureLoaded();
        _instance = DawnInstances.Rent();
        _native = native;
        _instanceH = WebGPUMarshal.GetHandle(_instance);

        // Every per-window and per-device object is made through the C API, so this renderer holds the
        // only references and releasing one frees it now. WebGPUSharp's managed wrappers release their
        // native references late (through a handle store, after finalization): with them, each device
        // replacement leaked about 580 KB of native memory and the old Surface outlived its release.
        _surfaceH = CreateSurface(_instanceH, native);
        if ((nuint)_surfaceH == 0) throw new InvalidOperationException($"Failed to create {native.Kind} surface.");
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
    private readonly bool _offscreen;
    private TextureHandle _targetH;

    // Offscreen frames have no swapchain to hold the CPU back, so a fast app could queue frames far ahead of a slow
    // GPU (lavapipe), each holding its uploads until it runs: one test reached 7 GB. BeginFrame waits while this
    // many are unfinished. The count is native memory, never freed, as _slotState is: a cancelled callback may still
    // arrive while the instance is torn down.
    private const int OffscreenFramesInFlight = 2;
    private int* _offscreenInFlight;

    /// <summary>True for a renderer made by <see cref="CreateOffscreen"/>.</summary>
    public bool IsOffscreen => _offscreen;

    /// <summary>Offscreen: frames submitted that the GPU hasn't finished, as last seen. Never more than two.</summary>
    public int FramesUnfinished => _offscreen ? Volatile.Read(ref *_offscreenInFlight) : 0;

    /// <summary>
    /// A renderer with no window: frames render into an RGBA8Unorm texture of the given size, and
    /// <see cref="ReadPixels"/> copies the last one out. For tests and headless hosts. The adapter is
    /// whatever Dawn picks without a surface (on Vulkan, <c>VK_DRIVER_FILES</c> selects the driver, e.g.
    /// lavapipe for software rendering).
    /// </summary>
    /// <summary>Dawn instances made in this process. None is destroyed: a disposed renderer's goes to the next one.</summary>
    public static int DawnInstanceCount => DawnInstances.Created;

    public static WebGpuRenderer CreateOffscreen(int pixelWidth, int pixelHeight) => new(pixelWidth, pixelHeight);

    private WebGpuRenderer(int pixelWidth, int pixelHeight)
    {
        DawnRuntime.EnsureLoaded();
        _instance = DawnInstances.Rent();
        _instanceH = WebGPUMarshal.GetHandle(_instance);
        _offscreen = true;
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
    private void CreateDeviceResources()
    {
        _adapterH = RequestAdapter(_instanceH, _surfaceH);
        AdapterInfoFFI info = default;
        WebGPU_FFI.AdapterGetInfo(_adapterH, &info);
        string device = System.Text.Encoding.UTF8.GetString(info.Device.AsSpan());
        _adapterName = device.Length > 0 ? device : System.Text.Encoding.UTF8.GetString(info.Description.AsSpan());
        if (_adapterName.Length == 0) _adapterName = "unknown";
        _backendName = info.BackendType.ToString();
        if (info.AdapterType == AdapterType.CPU)
            Console.Error.WriteLine("[gpu-cs] warning: Dawn selected a CPU adapter (software rendering).");
        WebGPU_FFI.AdapterInfoFreeMembers(info);

        // GPU timing is optional: request timestamp queries only where the adapter has them.
        bool wantTiming = WebGPU_FFI.AdapterHasFeature(_adapterH, FeatureName.TimestampQuery)
            && Environment.GetEnvironmentVariable("GPUCS_GPU_TIMING") != "0";
        _deviceH = CreateDevice(_instanceH, _adapterH, wantTiming);

        if (_offscreen)
        {
            _format = TextureFormat.RGBA8Unorm;
            _presentMode = PresentMode.Fifo;
            _surfaceCopySrc = true;
        }
        else
        {
            SurfaceCapabilitiesFFI caps = default;
            if (WebGPU_FFI.SurfaceGetCapabilities(_surfaceH, _adapterH, &caps) != Status.Success || caps.FormatCount == 0)
                throw new InvalidOperationException("Surface has no capabilities for this adapter.");
            _format = PickFormat(new ReadOnlySpan<TextureFormat>(caps.Formats, (int)caps.FormatCount));
            _presentMode = PickPresentMode(new ReadOnlySpan<PresentMode>(caps.PresentModes, (int)caps.PresentModeCount), _pacing);
            // Glass copies what is under it out of the frame; without CopySrc it draws its tint only.
            _surfaceCopySrc = (caps.Usages & TextureUsage.CopySrc) != 0;
            for (int i = 0; i < (int)caps.AlphaModeCount; i++)
                if (caps.AlphaModes[i] == CompositeAlphaMode.Premultiplied) _canBlend = true;
            WebGPU_FFI.SurfaceCapabilitiesFreeMembers(caps);
        }
        _alphaMode = CompositeAlphaMode.Auto;

        _queueH = WebGPU_FFI.DeviceGetQueue(_deviceH);
        if (wantTiming && WebGPU_FFI.DeviceHasFeature(_deviceH, FeatureName.TimestampQuery)) CreateTiming();

        CreatePipeline();
        var globals = new BufferDescriptorFFI { Usage = BufferUsage.Uniform | BufferUsage.CopyDst, Size = (ulong)sizeof(Globals) };
        _globalsH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &globals);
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
        if ((nuint)_transformH != 0) { WebGPU_FFI.BufferDestroy(_transformH); _transformH.Release(); _transformH = default; }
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
        if ((nuint)_globalsH != 0) { WebGPU_FFI.BufferDestroy(_globalsH); _globalsH.Release(); _globalsH = default; }
        if ((nuint)_pipelineH != 0) { _pipelineH.Release(); _pipelineH = default; }
        if ((nuint)_queueH != 0) { WebGPU_FFI.QueueRelease(_queueH); _queueH = default; }
        if ((nuint)_deviceH != 0)
        {
            WebGPU_FFI.DeviceDestroy(_deviceH);
            _deviceH.Release();
            _deviceH = default;
        }
        WebGPU_FFI.InstanceProcessEvents(_instanceH); // deliver the device-lost callback while _self is valid
        if ((nuint)_bindGroupLayoutH != 0) { WebGPU_FFI.BindGroupLayoutRelease(_bindGroupLayoutH); _bindGroupLayoutH = default; }
        if ((nuint)_adapterH != 0) { WebGPU_FFI.AdapterRelease(_adapterH); _adapterH = default; }
    }

    /// <summary>
    /// Replaces a lost device: requests a new adapter and device for the same surface and recreates
    /// every GPU resource. The atlas is re-uploaded in full by the next <see cref="Prepare"/> or frame,
    /// and the surface is reconfigured at the current size before the next frame. Throws when no
    /// device can be had yet (the driver is still resetting); the caller retries.
    /// </summary>
    public void RecreateDevice()
    {
        // Order matters. Dawn's Surface keeps its last swapchain (and that swapchain's VkSurfaceKHR)
        // even after Unconfigure, for reuse by the next Configure. Configuring it with another device
        // makes a second VkSurfaceKHR on the same window while the first is still alive, and on Wayland
        // NVIDIA's WSI then fails with "Surface already has a wp_surface_tearing_control_v1", a protocol
        // error that closes the display connection. So drop the Surface first, while the old device can
        // still run the deleter that frees its swapchain, then the device, then make a new Surface.
        ReleaseSurface();
        ReleaseDeviceResources();
        WebGPU_FFI.InstanceProcessEvents(_instanceH);
        _lossReason = null;
        _deviceError = null;
        if (!_offscreen)
        {
            _surfaceH = CreateSurface(_instanceH, _native);
            if ((nuint)_surfaceH == 0) throw new InvalidOperationException($"Failed to recreate the {_native.Kind} surface.");
        }
        CreateDeviceResources();
        _needsReconfigure = true;
    }


    /// <summary>
    /// Creates the device through the C API rather than WebGPUSharp's managed descriptor, which has
    /// no way to chain Dawn toggles. The one toggle we change: Dawn rounds timestamp queries to
    /// 2^16 ns (~65 µs) by default as a browser fingerprinting defence, which makes sub-millisecond
    /// pass times meaningless; a native app has no such concern, so it's disabled.
    /// </summary>
    private DeviceHandle CreateDevice(InstanceHandle instanceH, AdapterHandle adapter, bool timestamps)
    {
        byte* quantization = stackalloc byte[] { (byte)'t', (byte)'i', (byte)'m', (byte)'e', (byte)'s', (byte)'t', (byte)'a', (byte)'m', (byte)'p', (byte)'_',
            (byte)'q', (byte)'u', (byte)'a', (byte)'n', (byte)'t', (byte)'i', (byte)'z', (byte)'a', (byte)'t', (byte)'i', (byte)'o', (byte)'n', 0 };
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
        var desc = new DeviceDescriptorFFI
        {
            NextInChain = timestamps ? &toggles.Chain : null,
            Label = StringViewFFI.CreateNullTerminated(label),
            RequiredFeatureCount = timestamps ? 1u : 0u,
            RequiredFeatures = timestamps ? &feature : null,
            DeviceLostCallbackInfo = new DeviceLostCallbackInfoFFI
            {
                // Delivered from InstanceProcessEvents, so never after Dispose frees the GCHandle.
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnDeviceLost,
                Userdata1 = self,
            },
            UncapturedErrorCallbackInfo = new UncapturedErrorCallbackInfoFFI { Callback = &OnUncapturedError, Userdata1 = self },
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
        WebGPU_FFI.AdapterRequestDevice(adapter, &desc, info);
        for (int i = 0; i < 10_000 && Volatile.Read(ref request->Done) == 0; i++)
        {
            WebGPU_FFI.InstanceProcessEvents(instanceH);
            if (Volatile.Read(ref request->Done) == 0) Thread.Sleep(1);
        }
        if (Volatile.Read(ref request->Done) == 0)
            throw new TimeoutException("wgpuAdapterRequestDevice did not finish in 10 s.");
        DeviceRequest done = *request;
        NativeMemory.Free(request);
        if (done.Status != RequestDeviceStatus.Success || (nuint)done.Device == 0)
            throw new InvalidOperationException($"wgpuAdapterRequestDevice failed ({done.Status}).");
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
    private static void OnDeviceRequested(RequestDeviceStatus status, DeviceHandle device, StringViewFFI message, void* request, void* unused)
    {
        var r = (DeviceRequest*)request;
        r->Status = status;
        r->Device = device;
        r->Done = 1;
        if (status != RequestDeviceStatus.Success)
            Console.Error.WriteLine($"[gpu-cs] device request failed: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnUncapturedError(DeviceHandle* device, ErrorType type, StringViewFFI message, void* self, void* unused)
    {
        if (GCHandle.FromIntPtr((nint)self).Target is WebGpuRenderer r && r._lossReason == null)
            r._deviceError ??= $"{type}: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}";
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnDeviceLost(DeviceHandle* device, DeviceLostReason reason, StringViewFFI message, void* self, void* unused)
    {
        if (reason == DeviceLostReason.Destroyed || reason == DeviceLostReason.CallbackCancelled) return;
        if (GCHandle.FromIntPtr((nint)self).Target is WebGpuRenderer r)
            r._lossReason ??= $"{reason}: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}";
    }

    private static SurfaceHandle CreateSurface(InstanceHandle instance, NativeSurface native)
    {
        switch (native.Kind)
        {
            case NativeSurfaceKind.Wayland:
            {
                var src = new SurfaceSourceWaylandSurfaceFFI
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceWaylandSurface },
                    Display = (void*)native.Display,
                    Surface = (void*)native.Window,
                };
                return Create(instance, &src.Chain);
            }
            case NativeSurfaceKind.Xlib:
            {
                var src = new SurfaceSourceXlibWindowFFI
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceXlibWindow },
                    Display = (void*)native.Display,
                    Window = (ulong)native.Window,
                };
                return Create(instance, &src.Chain);
            }
            case NativeSurfaceKind.Win32:
            {
                var src = new SurfaceSourceWindowsHWNDFFI
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceWindowsHWND },
                    Hinstance = (void*)native.Display,
                    Hwnd = (void*)native.Window,
                };
                return Create(instance, &src.Chain);
            }
            case NativeSurfaceKind.MetalLayer:
            {
                var src = new SurfaceSourceMetalLayerFFI
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceSourceMetalLayer },
                    Layer = (void*)native.Window,
                };
                return Create(instance, &src.Chain);
            }
            default:
                return default;
        }

        static SurfaceHandle Create(InstanceHandle instance, ChainedStruct* source)
        {
            var desc = new SurfaceDescriptorFFI { NextInChain = source };
            return WebGPU_FFI.InstanceCreateSurface(instance, &desc);
        }
    }

    private struct AdapterRequest
    {
        public int Done;
        public RequestAdapterStatus Status;
        public AdapterHandle Adapter;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnAdapterRequested(RequestAdapterStatus status, AdapterHandle adapter, StringViewFFI message, void* request, void* unused)
    {
        var r = (AdapterRequest*)request;
        r->Status = status;
        r->Adapter = adapter;
        r->Done = 1;
        if (status != RequestAdapterStatus.Success)
            Console.Error.WriteLine($"[gpu-cs] adapter request failed: {System.Text.Encoding.UTF8.GetString(message.AsSpan())}");
    }

    private static AdapterHandle RequestAdapter(InstanceHandle instance, SurfaceHandle surface)
    {
        var options = new RequestAdapterOptionsFFI { CompatibleSurface = surface, PowerPreference = PowerPreference.HighPerformance };
        // Native memory, as for the device: kept if the request is given up on, as it may still finish.
        var request = (AdapterRequest*)NativeMemory.AllocZeroed((nuint)sizeof(AdapterRequest));
        var info = new RequestAdapterCallbackInfoFFI
        {
            Mode = CallbackMode.AllowProcessEvents,
            Callback = &OnAdapterRequested,
            Userdata1 = request,
        };
        WebGPU_FFI.InstanceRequestAdapter(instance, &options, info);
        for (int i = 0; i < 10_000 && Volatile.Read(ref request->Done) == 0; i++)
        {
            WebGPU_FFI.InstanceProcessEvents(instance);
            if (Volatile.Read(ref request->Done) == 0) Thread.Sleep(1);
        }
        if (Volatile.Read(ref request->Done) == 0)
            throw new TimeoutException("wgpuInstanceRequestAdapter did not finish in 10 s.");
        AdapterRequest done = *request;
        NativeMemory.Free(request);
        if (done.Status != RequestAdapterStatus.Success || (nuint)done.Adapter == 0)
            throw new InvalidOperationException($"wgpuInstanceRequestAdapter failed ({done.Status}).");
        return done.Adapter;
    }

    private static TextureFormat PickFormat(ReadOnlySpan<TextureFormat> formats)
    {
        // Non-sRGB target: colours are authored and blended in sRGB space, matching browsers/CSS.
        foreach (TextureFormat f in formats)
            if (f is TextureFormat.BGRA8Unorm or TextureFormat.RGBA8Unorm) return f;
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
        fixed (byte* c = code)
        {
            var wgsl = new ShaderSourceWGSLFFI { Chain = new ChainedStruct { SType = SType.ShaderSourceWGSL }, Code = new StringViewFFI { Data = c, Length = (nuint)code.Length } };
            var desc = new ShaderModuleDescriptorFFI { NextInChain = &wgsl.Chain };
            module = WebGPU_FFI.DeviceCreateShaderModule(_deviceH, &desc);
        }
        // Premultiplied alpha "over".
        var blend = new BlendState
        {
            Color = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
            Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
        };
        var target = new ColorTargetStateFFI { Format = _format, Blend = &blend, WriteMask = ColorWriteMask.All };
        byte* vsMain = stackalloc byte[] { (byte)'v', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
        byte* fsMain = stackalloc byte[] { (byte)'f', (byte)'s', (byte)'_', (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
        var fragment = new FragmentStateFFI { Module = module, EntryPoint = StringViewFFI.CreateNullTerminated(fsMain), TargetCount = 1, Targets = &target };
        var pipeline = new RenderPipelineDescriptorFFI
        {
            Vertex = new VertexStateFFI { Module = module, EntryPoint = StringViewFFI.CreateNullTerminated(vsMain) },
            Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleStrip, FrontFace = FrontFace.CCW, CullMode = CullMode.None },
            Multisample = new MultisampleState { Count = 1, Mask = 0xFFFFFFFF },
            Fragment = &fragment,
        };
        _pipelineH = WebGPU_FFI.DeviceCreateRenderPipeline(_deviceH, &pipeline);
        _bindGroupLayoutH = WebGPU_FFI.RenderPipelineGetBindGroupLayout(_pipelineH, 0);
        WebGPU_FFI.ShaderModuleRelease(module);
    }

    private void CreateAtlas(int size)
    {
        ReleaseAtlas();
        var desc = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.R8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _atlasH = WebGPU_FFI.DeviceCreateTexture(_deviceH, &desc);
        _atlasViewH = WebGPU_FFI.TextureCreateView(_atlasH, null);
        _atlasSize = size;
    }

    private void CreateColorAtlas(int size)
    {
        ReleaseColorAtlas();
        var desc = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.BGRA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _colorAtlasH = WebGPU_FFI.DeviceCreateTexture(_deviceH, &desc);
        _colorAtlasViewH = WebGPU_FFI.TextureCreateView(_colorAtlasH, null);
        _colorAtlasSize = size;
    }

    private void CreateImageAtlas(int size)
    {
        ReleaseImageAtlas();
        var desc = new TextureDescriptorFFI
        {
            Usage = TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.D2,
            Size = new Extent3D { Width = (uint)size, Height = (uint)size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        _imageAtlasH = WebGPU_FFI.DeviceCreateTexture(_deviceH, &desc);
        _imageAtlasViewH = WebGPU_FFI.TextureCreateView(_imageAtlasH, null);
    }

    private void ReleaseImageAtlas()
    {
        if ((nuint)_imageAtlasViewH != 0) { WebGPU_FFI.TextureViewRelease(_imageAtlasViewH); _imageAtlasViewH = default; }
        if ((nuint)_imageAtlasH != 0) { WebGPU_FFI.TextureDestroy(_imageAtlasH); _imageAtlasH.Release(); _imageAtlasH = default; }
    }

    /// <summary>Mirrors the image atlas page like the glyph pages: recreate and upload the used rows after growth or a clear, else the dirty rect.</summary>
    private void SyncImages(ImageCache? images)
    {
        AtlasPage? page = images?.Page;
        if (page == null) return;
        if (!ReferenceEquals(page, _imageAtlasSource) || page.Version != _imageAtlasVersion)
        {
            if (page.UsedHeight == 0 && _imageAtlasSource == null) return; // nothing drawn yet: keep the 1×1 texture
            _imageAtlasSource = page;
            _imageAtlasVersion = page.Version;
            CreateImageAtlas(page.Size);
            RebuildBindGroup();
            page.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_imageAtlasH, page, 0, 0, page.Size, page.UsedHeight);
            return;
        }
        if (page.TryTakeDirty(out int x, out int y, out int w, out int h))
            UploadPage(_imageAtlasH, page, x, y, w, h);
    }

    private void ReleaseColorAtlas()
    {
        if ((nuint)_colorAtlasViewH != 0) { WebGPU_FFI.TextureViewRelease(_colorAtlasViewH); _colorAtlasViewH = default; }
        if ((nuint)_colorAtlasH != 0) { WebGPU_FFI.TextureDestroy(_colorAtlasH); _colorAtlasH.Release(); _colorAtlasH = default; }
    }

    private void ReleaseAtlas()
    {
        if ((nuint)_atlasViewH != 0) { WebGPU_FFI.TextureViewRelease(_atlasViewH); _atlasViewH = default; }
        if ((nuint)_atlasH != 0) { WebGPU_FFI.TextureDestroy(_atlasH); _atlasH.Release(); _atlasH = default; }
    }

    /// <summary>
    /// Mirrors the glyph cache into the GPU atlases. After growth, a clear or device loss the texture is
    /// recreated (zeroed by the GPU) and only the page's used rows are uploaded; otherwise the dirty rect.
    /// A full 2048² colour page is 16 MiB, mostly zeros right after a clear.
    /// </summary>
    private void SyncAtlas(GlyphCache? cache)
    {
        if (cache == null) return;
        AtlasPage gray = cache.Gray;
        if (!ReferenceEquals(cache, _atlasSource) || gray.Version != _atlasVersion)
        {
            _atlasSource = cache;
            _atlasVersion = gray.Version;
            CreateAtlas(gray.Size);
            RebuildBindGroup();
            gray.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_atlasH, gray, 0, 0, gray.Size, gray.UsedHeight);
        }
        else if (gray.TryTakeDirty(out int x, out int y, out int w, out int h))
        {
            UploadPage(_atlasH, gray, x, y, w, h);
        }
        SyncPage(cache.Color);
    }

    private void SyncPage(AtlasPage? page)
    {
        if (page == null) return;
        if (!ReferenceEquals(page, _colorAtlasSource) || page.Version != _colorAtlasVersion)
        {
            _colorAtlasSource = page;
            _colorAtlasVersion = page.Version;
            CreateColorAtlas(page.Size);
            RebuildBindGroup();
            page.TryTakeDirty(out _, out _, out _, out _);
            UploadPage(_colorAtlasH, page, 0, 0, page.Size, page.UsedHeight);
            return;
        }
        if (page.TryTakeDirty(out int x, out int y, out int w, out int h))
            UploadPage(_colorAtlasH, page, x, y, w, h);
    }

    /// <summary>Glyph atlas texels uploaded so far, in bytes (diagnostics).</summary>
    public long AtlasUploadBytes { get; private set; }

    private void UploadPage(TextureHandle texture, AtlasPage page, int x, int y, int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        var dst = new TexelCopyTextureInfoFFI
        {
            Texture = texture,
            MipLevel = 0,
            Origin = new Origin3D { X = (uint)x, Y = (uint)y, Z = 0 },
            Aspect = TextureAspect.All,
        };
        int bpp = page.BytesPerPixel;
        int rowBytes = page.Size * bpp;
        var layout = new TexelCopyBufferLayout { Offset = 0, BytesPerRow = (uint)rowBytes, RowsPerImage = (uint)h };
        var extent = new Extent3D { Width = (uint)w, Height = (uint)h, DepthOrArrayLayers = 1 };
        int start = (y * page.Size + x) * bpp;
        AtlasUploadBytes += (long)w * h * bpp;
        fixed (byte* p = &page.Pixels[start])
            WebGPU_FFI.QueueWriteTexture(_queueH, &dst, p, (nuint)((h - 1) * rowBytes + w * bpp), &layout, &extent);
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
        if ((ulong)count <= _quadCapacity) return;
        ulong capacity = Math.Max(256, _quadCapacity);
        while (capacity < (ulong)count) capacity *= 2;

        // Growth is rare (amortised doubling); it allocates, steady state does not.
        if (_quadCapacity > 0) QuadBufferGrowths++;
        ReleaseQuadResources();
        _quadCapacity = capacity;
        var desc = new BufferDescriptorFFI { Usage = BufferUsage.Storage | BufferUsage.CopyDst, Size = capacity * QuadPrimitive.SizeInBytes };
        _quadH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &desc);
        RebuildBindGroup();
    }

    private void EnsureTransformCapacity(int count)
    {
        if ((ulong)count <= _transformCapacity) return;
        ulong capacity = Math.Max(16, _transformCapacity);
        while (capacity < (ulong)count) capacity *= 2;
        if (_transformCapacity > 0) QuadBufferGrowths++;
        if ((nuint)_bindGroupH != 0) { _bindGroupH.Release(); _bindGroupH = default; }
        if ((nuint)_transformH != 0) { WebGPU_FFI.BufferDestroy(_transformH); _transformH.Release(); _transformH = default; }
        _transformCapacity = capacity;
        var desc = new BufferDescriptorFFI { Usage = BufferUsage.Storage | BufferUsage.CopyDst, Size = capacity * TransformPrimitive.SizeInBytes };
        _transformH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &desc);
        RebuildBindGroup();
    }

    private void RebuildBindGroup()
    {
        if ((nuint)_quadH == 0 || (nuint)_transformH == 0 || (nuint)_glassH == 0 || (nuint)_liquidH == 0 || (nuint)_backdropViewH == 0
            || (nuint)_noLayerViewH == 0) return;
        if ((nuint)_bindGroupH != 0) { _bindGroupH.Release(); _bindGroupH = default; }
        ReleaseLayerBindGroups();
        _bindGroupH = CreateQuadBindGroup(LayerSource(0));
        for (int d = 1; d <= _layerDepths; d++) _layerBindH[d] = CreateQuadBindGroup(LayerSource(d));
    }

    private BindGroupHandle CreateQuadBindGroup(TextureViewHandle layer)
    {
        BindGroupEntryFFI* entries = stackalloc BindGroupEntryFFI[11];
        entries[0] = new BindGroupEntryFFI { Binding = 0, Buffer = _globalsH, Size = (ulong)sizeof(Globals) };
        entries[1] = new BindGroupEntryFFI { Binding = 1, Buffer = _quadH, Size = _quadCapacity * QuadPrimitive.SizeInBytes };
        entries[2] = new BindGroupEntryFFI { Binding = 2, TextureView = _atlasViewH };
        entries[3] = new BindGroupEntryFFI { Binding = 3, TextureView = _colorAtlasViewH };
        entries[4] = new BindGroupEntryFFI { Binding = 4, TextureView = _imageAtlasViewH };
        entries[5] = new BindGroupEntryFFI { Binding = 5, Buffer = _transformH, Size = _transformCapacity * TransformPrimitive.SizeInBytes };
        entries[6] = new BindGroupEntryFFI { Binding = 6, TextureView = _backdropViewH };
        entries[7] = new BindGroupEntryFFI { Binding = 7, Sampler = _samplerH };
        entries[8] = new BindGroupEntryFFI { Binding = 8, Buffer = _glassH, Size = _glassCapacity * GlassPrimitive.SizeInBytes };
        entries[9] = new BindGroupEntryFFI { Binding = 9, Buffer = _liquidH, Size = _liquidCapacity * LiquidShape.SizeInBytes };
        entries[10] = new BindGroupEntryFFI { Binding = 10, TextureView = layer };
        var desc = new BindGroupDescriptorFFI { Layout = _bindGroupLayoutH, EntryCount = 11, Entries = entries };
        return WebGPU_FFI.DeviceCreateBindGroup(_deviceH, &desc);
    }

    private void ReleaseQuadResources()
    {
        if ((nuint)_bindGroupH != 0) { _bindGroupH.Release(); _bindGroupH = default; }
        ReleaseLayerBindGroups();
        if ((nuint)_quadH != 0) { WebGPU_FFI.BufferDestroy(_quadH); _quadH.Release(); _quadH = default; }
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
    private const int SlotFree = 0, SlotPending = 1, SlotMapped = 2, SlotFailed = 3;
    private QuerySetHandle _querySetH;
    private BufferHandle _resolveH;
    private readonly BufferHandle[] _readbackH = new BufferHandle[TimingSlots];
    // Written by the map callback through a raw pointer. Native memory, deliberately never freed:
    // Dawn may still deliver a cancelled callback while the instance is torn down, after this
    // object is gone, and 16 bytes per renderer is a fair price for never writing freed memory.
    private int* _slotState;
    private int _nextSlot;

    /// <summary>True when the device supports timestamp queries and GPU pass times are being measured.</summary>
    public bool GpuTimingSupported => (nuint)_querySetH != 0;

    /// <summary>Receives the GPU duration of each timed render pass, in microseconds (when supported).</summary>
    public GpuCs.Diagnostics.SampleWindow? GpuTimes { get; set; }

    private void CreateTiming()
    {
        var qdesc = new QuerySetDescriptorFFI { Type = QueryType.Timestamp, Count = 2 * TimingSlots };
        _querySetH = WebGPU_FFI.DeviceCreateQuerySet(_deviceH, &qdesc);
        if ((nuint)_querySetH == 0) return;
        var rdesc = new BufferDescriptorFFI { Usage = BufferUsage.QueryResolve | BufferUsage.CopySrc, Size = ResolveStride * TimingSlots };
        _resolveH = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &rdesc);
        for (int i = 0; i < TimingSlots; i++)
        {
            var bdesc = new BufferDescriptorFFI { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 16 };
            _readbackH[i] = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &bdesc);
        }
        _slotState = (int*)NativeMemory.AllocZeroed(TimingSlots, sizeof(int));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnTimingMapped(MapAsyncStatus status, StringViewFFI message, void* state, void* unused)
        => *(int*)state = status == MapAsyncStatus.Success ? SlotMapped : SlotFailed;

    /// <summary>Delivers finished map callbacks and records the pass times they carry.</summary>
    private void HarvestTiming()
    {
        WebGPU_FFI.InstanceProcessEvents(_instanceH);
        for (int i = 0; i < TimingSlots; i++)
        {
            int state = Volatile.Read(ref _slotState[i]);
            if (state == SlotMapped)
            {
                var t = (ulong*)WebGPU_FFI.BufferGetConstMappedRange(_readbackH[i], 0, 16);
                // Timestamps are nanoseconds; a reset or reordered pair (end < begin) is discarded.
                if (t != null && t[1] > t[0]) GpuTimes?.Add((t[1] - t[0]) / 1e3);
                WebGPU_FFI.BufferUnmap(_readbackH[i]);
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
        for (int k = 0; k < TimingSlots; k++)
        {
            int i = (_nextSlot + k) % TimingSlots;
            if (_slotState[i] != SlotFree) continue;
            _nextSlot = (i + 1) % TimingSlots;
            return i;
        }
        return -1;
    }

    private void ReleaseTiming()
    {
        if ((nuint)_querySetH == 0) return;
        for (int i = 0; i < TimingSlots; i++)
        {
            WebGPU_FFI.BufferDestroy(_readbackH[i]);
            WebGPU_FFI.BufferRelease(_readbackH[i]);
            _readbackH[i] = default;
        }
        WebGPU_FFI.BufferDestroy(_resolveH);
        WebGPU_FFI.BufferRelease(_resolveH);
        _resolveH = default;
        WebGPU_FFI.QuerySetDestroy(_querySetH);
        WebGPU_FFI.QuerySetRelease(_querySetH);
        _querySetH = default;
        WebGPU_FFI.InstanceProcessEvents(_instanceH); // flush the cancelled map callbacks now
    }

    /// <summary>
    /// Records the new drawable size; the surface is reconfigured before the next frame. A frame already acquired keeps
    /// the size it was acquired at: a resize that arrives between acquiring and drawing (the render loop drains late
    /// commands then) would otherwise size the backdrop copies for a surface that isn't that big yet.
    /// </summary>
    public void Resize(int pixelWidth, int pixelHeight)
    {
        uint w = (uint)Math.Max(0, pixelWidth), h = (uint)Math.Max(0, pixelHeight);
        if (w == _wantWidth && h == _wantHeight && (_needsReconfigure || _configured && w == _width && h == _height)) return;
        _wantWidth = w;
        _wantHeight = h;
        if ((nuint)_frameTexture == 0)
        {
            _width = w;
            _height = h;
        }
        _needsReconfigure = true;
    }

    private uint _wantWidth, _wantHeight;

    private void Configure()
    {
        _needsReconfigure = false;
        _width = _wantWidth;
        _height = _wantHeight;
        if (_offscreen)
        {
            ReleaseTarget();
            if (_width == 0 || _height == 0) return;
            var desc = new TextureDescriptorFFI
            {
                Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                Dimension = TextureDimension.D2,
                Size = new Extent3D { Width = _width, Height = _height, DepthOrArrayLayers = 1 },
                Format = _format,
                MipLevelCount = 1,
                SampleCount = 1,
            };
            _targetH = WebGPU_FFI.DeviceCreateTexture(_deviceH, &desc);
            _configured = true;
            return;
        }
        if (_width == 0 || _height == 0)
        {
            if (_configured) { _surfaceH.Unconfigure(); _configured = false; }
            return;
        }
        var config = new SurfaceConfigurationFFI
        {
            Device = _deviceH,
            Format = _format,
            Usage = TextureUsage.RenderAttachment | (_surfaceCopySrc ? TextureUsage.CopySrc : 0),
            Width = _width,
            Height = _height,
            AlphaMode = _alphaMode,
            PresentMode = _presentMode,
        };
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _surfaceH.Configure(&config);
        _configured = true;
        if (GpuCs.Diagnostics.ResizeTrace.Enabled)
            GpuCs.Diagnostics.ResizeTrace.Log("render", $"surface configured {_width}x{_height} in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F2} ms");
    }

    /// <summary>
    /// Acquires the next drawable. With FIFO this is where the thread waits for a free swapchain
    /// image, so callers should sample the animation clock *after* this returns.
    /// </summary>
    public FrameStatus BeginFrame()
    {
        // Delivers a pending device-lost callback (and finished timing maps). Cheap when nothing is queued.
        WebGPU_FFI.InstanceProcessEvents(_instanceH);
        if (_lossReason != null) return FrameStatus.DeviceLost;
        if (_needsReconfigure) Configure();
        if (!_configured) return FrameStatus.Skipped;
        if (_offscreen)
        {
            while (Volatile.Read(ref *_offscreenInFlight) >= OffscreenFramesInFlight && _lossReason == null)
            {
                Thread.Yield();
                WebGPU_FFI.InstanceProcessEvents(_instanceH);
            }
            _frameTexture = _targetH;
            return FrameStatus.Presented;
        }

        SurfaceTextureFFI st = default;
        _surfaceH.GetCurrentTexture(&st);
        switch (st.Status)
        {
            case SurfaceGetCurrentTextureStatus.SuccessOptimal:
                _frameTexture = st.Texture;
                return FrameStatus.Presented;
            case SurfaceGetCurrentTextureStatus.SuccessSuboptimal:
                _frameTexture = st.Texture;
                _needsReconfigure = true; // e.g. size changed under us; fix after this frame
                return FrameStatus.Presented;
            case SurfaceGetCurrentTextureStatus.Timeout:
                if ((nuint)st.Texture != 0) st.Texture.Release();
                return FrameStatus.Skipped;
            default: // Outdated, Lost, Error
                if ((nuint)st.Texture != 0) st.Texture.Release();
                Configure();
                return FrameStatus.SurfaceReconfigured;
        }
    }

    /// <summary>Encodes the scene into the acquired drawable, submits and presents. Allocation-free.</summary>
    public void EndFrame(global::GpuCs.Scene.Scene scene, ColorF clear, float scale, GlyphCache? glyphs = null, ImageCache? images = null)
    {
        if ((nuint)_frameTexture == 0) return;
        ReadOnlySpan<QuadPrimitive> quads = scene.Quads;
        ReadOnlySpan<TransformPrimitive> transforms = scene.Transforms;
        EnsureQuadCapacity(quads.Length);
        EnsureTransformCapacity(transforms.Length);
        SyncAtlas(glyphs);
        SyncImages(images);
        int slot = -1;
        if ((nuint)_querySetH != 0)
        {
            HarvestTiming();
            slot = TakeTimingSlot();
        }

        var globals = new Globals { ViewportW = _width, ViewportH = _height, Scale = scale, OriginX = _origin, OriginY = _origin };
        WebGPU_FFI.QueueWriteBuffer(_queueH, _globalsH, 0, &globals, (nuint)sizeof(Globals));
        if (quads.Length > 0)
        {
            fixed (QuadPrimitive* p = quads)
                WebGPU_FFI.QueueWriteBuffer(_queueH, _quadH, 0, p, (nuint)(quads.Length * QuadPrimitive.SizeInBytes));
            // Index 0 (no transform) is never read; upload only when something is transformed.
            if (transforms.Length > 1)
                fixed (TransformPrimitive* t = transforms)
                    WebGPU_FFI.QueueWriteBuffer(_queueH, _transformH, 0, t, (nuint)(transforms.Length * TransformPrimitive.SizeInBytes));
        }

        ReadOnlySpan<LiquidShape> liquids = scene.LiquidShapes;
        if (liquids.Length > 0)
        {
            EnsureLiquidCapacity(liquids.Length);
            fixed (LiquidShape* lp = liquids)
                WebGPU_FFI.QueueWriteBuffer(_queueH, _liquidH, 0, lp, (nuint)(liquids.Length * LiquidShape.SizeInBytes));
        }

        // Glass: plan where the frame splits and which backdrops need blurring (see WebGpuRenderer.Backdrop.cs).
        ReadOnlySpan<GlassPrimitive> glasses = scene.Glasses;
        int segments = 0;
        LastBackdropBlurs = 0;
        if (glasses.Length > 0 && quads.Length > 0)
        {
            EnsureGlassCapacity(glasses.Length);
            glasses.CopyTo(_glassUpload);
            for (int i = 0; i < glasses.Length; i++) _glassUpload[i].Look.Z = -1;
            if (_surfaceCopySrc)
            {
                EnsureBackdropTextures();
                segments = PlanBackdrops(quads, transforms, glasses);
                for (int k = 0; k < segments; k++)
                {
                    ref Segment seg = ref _segments[k];
                    Regions r = RegionsOf(seg, scale);
                    ulong hash = BackdropHash(quads, transforms, liquids, seg, r, scale, clear);
                    seg.Reused = _layerValid[seg.Layer] && _layerHash[seg.Layer] == hash;
                    _layerHash[seg.Layer] = hash;
                    _layerValid[seg.Layer] = true;
                    if (!seg.Reused) { PrepareBlur(k, r); LastBackdropBlurs++; }
                }
                if (LastBackdropBlurs > 0)
                    fixed (BlurPass* bp = _blurPasses)
                        WebGPU_FFI.QueueWriteBuffer(_queueH, _blurPassH, 0, bp, (nuint)(segments * PassesPerSegment * sizeof(BlurPass)));
            }
            fixed (GlassPrimitive* gp = _glassUpload)
                WebGPU_FFI.QueueWriteBuffer(_queueH, _glassH, 0, gp, (nuint)(glasses.Length * GlassPrimitive.SizeInBytes));
        }
        LastBackdropSegments = segments;

        TextureViewHandle view = _frameTexture.CreateView((TextureViewDescriptorFFI*)null);
        CommandEncoderHandle encoder = WebGPU_FFI.DeviceCreateCommandEncoder(_deviceH, null);

        // One pass without glass or layers. With glass, a pass before each segment's first glass quad, and its
        // backdrop between; with layers, a pass into each layer's texture and one going on after it (Layers.cs).
        ReadOnlySpan<LayerSpan> layers = scene.Layers;
        int passes = PlanPasses(quads, layers, segments);
        LastLayers = layers.Length;
        LastPasses = passes;
        for (int k = 0; k < passes; k++)
        {
            ref Pass p = ref _passes[k];
            bool last = k == passes - 1;
            // A pass going on with nothing to draw and nothing to clear does nothing.
            if (!p.Clear && p.End <= p.Start && !last && k > 0)
            {
                if (p.Backdrop >= 0 && !_segments[p.Backdrop].Reused) EncodeBackdrop(encoder, p.Backdrop, RegionsOf(_segments[p.Backdrop], scale));
                continue;
            }
            var color = new RenderPassColorAttachmentFFI
            {
                View = p.Target == 0 ? view : _layerTexViewH[p.Target],
                LoadOp = p.Target == 0 && p.Clear ? LoadOp.Clear : LoadOp.Load,
                StoreOp = StoreOp.Store,
                DepthSlice = uint.MaxValue,
                // Clear colour is premultiplied like everything else.
                ClearValue = new Color(clear.R * clear.A, clear.G * clear.A, clear.B * clear.A, clear.A),
            };
            var passDesc = new RenderPassDescriptorFFI { ColorAttachmentCount = 1, ColorAttachments = &color };
            var timestamps = new PassTimestampWritesFFI
            {
                QuerySet = _querySetH,
                BeginningOfPassWriteIndex = k == 0 ? (uint)(2 * slot) : uint.MaxValue,
                EndOfPassWriteIndex = last ? (uint)(2 * slot + 1) : uint.MaxValue,
            };
            if (slot >= 0 && (k == 0 || last)) passDesc.TimestampWrites = &timestamps;
            RenderPassEncoderHandle pass = WebGPU_FFI.CommandEncoderBeginRenderPass(encoder, &passDesc);
            if (p.Target > 0)
            {
                // Only the layer's own area: cleared to nothing, then drawn into.
                LayerScissor(quads[p.Area], scale, out uint sx, out uint sy, out uint sw, out uint sh);
                WebGPU_FFI.RenderPassEncoderSetScissorRect(pass, sx, sy, sw, sh);
                if (p.Clear && sw > 0 && sh > 0)
                {
                    WebGPU_FFI.RenderPassEncoderSetPipeline(pass, _clearPipelineH);
                    WebGPU_FFI.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
                }
            }
            if (p.End > p.Start)
            {
                WebGPU_FFI.RenderPassEncoderSetPipeline(pass, _pipelineH);
                WebGPU_FFI.RenderPassEncoderSetBindGroup(pass, 0, BindGroupAt(p.Target), 0, null);
                // One instanced draw for every quad in the pass.
                WebGPU_FFI.RenderPassEncoderDraw(pass, 4, (uint)(p.End - p.Start), 0, (uint)p.Start);
            }
            WebGPU_FFI.RenderPassEncoderEnd(pass);
            WebGPU_FFI.RenderPassEncoderRelease(pass);
            if (p.Backdrop >= 0 && !_segments[p.Backdrop].Reused) EncodeBackdrop(encoder, p.Backdrop, RegionsOf(_segments[p.Backdrop], scale));
        }
        if (slot >= 0)
        {
            WebGPU_FFI.CommandEncoderResolveQuerySet(encoder, _querySetH, (uint)(2 * slot), 2, _resolveH, (ulong)(slot * ResolveStride));
            WebGPU_FFI.CommandEncoderCopyBufferToBuffer(encoder, _resolveH, (ulong)(slot * ResolveStride), _readbackH[slot], 0, 16);
        }

        CommandBufferHandle commands = WebGPU_FFI.CommandEncoderFinish(encoder, null);
        WebGPU_FFI.QueueSubmit(_queueH, 1, &commands);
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
            WebGPU_FFI.BufferMapAsync(_readbackH[slot], MapMode.Read, 0, 16, info);
        }

        if (_offscreen)
        {
            _frameTexture = default; // _targetH keeps the frame for ReadPixels
            (*_offscreenInFlight)++;
            var done = new QueueWorkDoneCallbackInfoFFI
            {
                Mode = CallbackMode.AllowProcessEvents,
                Callback = &OnOffscreenFrameDone,
                Userdata1 = _offscreenInFlight,
            };
            WebGPU_FFI.QueueOnSubmittedWorkDone(_queueH, done);
            return;
        }
        _surfaceH.Present();
        _frameTexture.Release();
        _frameTexture = default;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnOffscreenFrameDone(QueueWorkDoneStatus status, StringViewFFI message, void* count, void* unused)
        => (*(int*)count)--; // done, failed or cancelled, the frame no longer waits on the GPU

    private void ReleaseTarget()
    {
        if ((nuint)_targetH == 0) return;
        WebGPU_FFI.TextureDestroy(_targetH);
        WebGPU_FFI.TextureRelease(_targetH);
        _targetH = default;
        _configured = false;
    }

    private struct ReadbackState { public int Done; public MapAsyncStatus Status; }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnReadbackMapped(MapAsyncStatus status, StringViewFFI message, void* state, void* unused)
    {
        var s = (ReadbackState*)state;
        s->Status = status;
        s->Done = 1;
    }

    /// <summary>
    /// Offscreen only: copies the last rendered frame into <paramref name="rgba"/> (width × height × 4 bytes,
    /// rows top to bottom, premultiplied RGBA as rendered). Waits for the GPU. Allocates a staging buffer per
    /// call: for tests, not per frame.
    /// </summary>
    public void ReadPixels(Span<byte> rgba)
    {
        if (!_offscreen) throw new InvalidOperationException("ReadPixels needs an offscreen renderer.");
        if ((nuint)_targetH == 0) throw new InvalidOperationException("Nothing has been rendered.");
        int w = (int)_width, h = (int)_height;
        if (rgba.Length < w * h * 4) throw new ArgumentException("Buffer too small.", nameof(rgba));
        uint stride = (uint)((w * 4 + 255) & ~255); // copies need 256-byte row alignment
        ulong size = (ulong)stride * (ulong)h;
        var bdesc = new BufferDescriptorFFI { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = size };
        BufferHandle staging = WebGPU_FFI.DeviceCreateBuffer(_deviceH, &bdesc);
        try
        {
            CommandEncoderHandle encoder = WebGPU_FFI.DeviceCreateCommandEncoder(_deviceH, null);
            var src = new TexelCopyTextureInfoFFI { Texture = _targetH, MipLevel = 0, Aspect = TextureAspect.All };
            var dst = new TexelCopyBufferInfoFFI
            {
                Layout = new TexelCopyBufferLayout { Offset = 0, BytesPerRow = stride, RowsPerImage = (uint)h },
                Buffer = staging,
            };
            var extent = new Extent3D { Width = (uint)w, Height = (uint)h, DepthOrArrayLayers = 1 };
            WebGPU_FFI.CommandEncoderCopyTextureToBuffer(encoder, &src, &dst, &extent);
            CommandBufferHandle commands = WebGPU_FFI.CommandEncoderFinish(encoder, null);
            WebGPU_FFI.QueueSubmit(_queueH, 1, &commands);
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
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + 30 * System.Diagnostics.Stopwatch.Frequency;
            while (Volatile.Read(ref state->Done) == 0)
            {
                WebGPU_FFI.InstanceProcessEvents(_instanceH);
                if (Volatile.Read(ref state->Done) != 0) break;
                if (System.Diagnostics.Stopwatch.GetTimestamp() > deadline)
                    throw new TimeoutException("GPU readback did not finish in 30 s.");
                Thread.Yield();
            }
            MapAsyncStatus status = state->Status;
            NativeMemory.Free(state);
            if (status != MapAsyncStatus.Success)
                throw new InvalidOperationException($"GPU readback failed ({status}).");
            var mapped = (byte*)WebGPU_FFI.BufferGetConstMappedRange(staging, 0, (nuint)size);
            for (int y = 0; y < h; y++)
                new ReadOnlySpan<byte>(mapped + (long)y * stride, w * 4).CopyTo(rgba.Slice(y * w * 4, w * 4));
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
        if ((nuint)_frameTexture != 0) { _frameTexture.Release(); _frameTexture = default; }
        if (_configured && !_offscreen) _surfaceH.Unconfigure();
        _configured = false;
        if ((nuint)_surfaceH != 0) { _surfaceH.Release(); _surfaceH = default; }
    }

    public void Dispose()
    {
        if ((nuint)_deviceH != 0 || (nuint)_surfaceH != 0)
        {
            ReleaseSurface();
            ReleaseDeviceResources();
        }
        if (_self.IsAllocated) _self.Free();
        if (_instance != null) DawnInstances.Return(_instance);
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
    private static readonly Stack<Instance> s_free = new();
    private static readonly List<Instance> s_all = new(); // holds them all, so none is ever finalized

    public static Instance Rent()
    {
        lock (s_free)
        {
            if (s_free.TryPop(out Instance? reused)) return reused;
            Instance made = WebGPU.CreateInstance() ?? throw new InvalidOperationException("wgpuCreateInstance failed (Dawn not loadable?).");
            s_all.Add(made);
            return made;
        }
    }

    /// <summary>Its devices and surfaces are released and their callbacks delivered.</summary>
    public static void Return(Instance instance)
    {
        lock (s_free) s_free.Push(instance);
    }

    public static int Created { get { lock (s_free) return s_all.Count; } }
}
