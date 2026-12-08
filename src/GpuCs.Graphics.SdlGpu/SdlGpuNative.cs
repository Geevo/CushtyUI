using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Graphics.SdlGpu;

// Thin, hand-written bindings for SDL 3.4.20's SDL_GPU C API (SDL_gpu.h).
// Every struct and signature is blittable (byte for C bool), so LibraryImport emits zero marshalling stubs
// and is 100% NativeAOT-safe.

internal enum SdlGpuPrimitiveType : uint
{
    TriangleList = 0,
    TriangleStrip = 1,
    LineList = 2,
    LineStrip = 3,
    PointList = 4,
}

internal enum SdlGpuLoadOp : uint
{
    Load = 0,
    Clear = 1,
    DontCare = 2,
}

internal enum SdlGpuStoreOp : uint
{
    Store = 0,
    DontCare = 1,
    Resolve = 2,
    ResolveAndStore = 3,
}

internal enum SdlGpuTextureFormat : uint
{
    Invalid = 0,
    A8Unorm = 1,
    R8Unorm = 2,
    R8G8Unorm = 3,
    R8G8B8A8Unorm = 4,
    R16Unorm = 5,
    R16G16Unorm = 6,
    R16G16B16A16Unorm = 7,
    R10G10B10A2Unorm = 8,
    B5G6R5Unorm = 9,
    B5G5R5A1Unorm = 10,
    B4G4R4A4Unorm = 11,
    B8G8R8A8Unorm = 12,
    R16G16B16A16Float = 29,
    R8G8B8A8UnormSrgb = 44,
    B8G8R8A8UnormSrgb = 45,
}

[Flags]
internal enum SdlGpuTextureUsageFlags : uint
{
    Sampler = 1u << 0,
    ColorTarget = 1u << 1,
    DepthStencilTarget = 1u << 2,
    GraphicsStorageRead = 1u << 3,
}

internal enum SdlGpuTextureType : uint
{
    Texture2D = 0,
    Texture2DArray = 1,
    Texture3D = 2,
    Cube = 3,
    CubeArray = 4,
}

internal enum SdlGpuSampleCount : uint
{
    Count1 = 0,
    Count2 = 1,
    Count4 = 2,
    Count8 = 3,
}

[Flags]
internal enum SdlGpuBufferUsageFlags : uint
{
    Vertex = 1u << 0,
    Index = 1u << 1,
    Indirect = 1u << 2,
    GraphicsStorageRead = 1u << 3,
}

internal enum SdlGpuTransferBufferUsage : uint
{
    Upload = 0,
    Download = 1,
}

internal enum SdlGpuShaderStage : uint
{
    Vertex = 0,
    Fragment = 1,
}

[Flags]
internal enum SdlGpuShaderFormat : uint
{
    Invalid = 0,
    Private = 1u << 0,
    SpirV = 1u << 1,
    Dxbc = 1u << 2,
    Dxil = 1u << 3,
    Msl = 1u << 4,
    Metallib = 1u << 5,
}

internal enum SdlGpuFillMode : uint
{
    Fill = 0,
    Line = 1,
}

internal enum SdlGpuCullMode : uint
{
    None = 0,
    Front = 1,
    Back = 2,
}

internal enum SdlGpuFrontFace : uint
{
    CounterClockwise = 0,
    Clockwise = 1,
}

internal enum SdlGpuCompareOp : uint
{
    Invalid = 0,
    Never = 1,
    Less = 2,
    Equal = 3,
    LessOrEqual = 4,
    Greater = 5,
    NotEqual = 6,
    GreaterOrEqual = 7,
    Always = 8,
}

internal enum SdlGpuStencilOp : uint
{
    Invalid = 0,
    Keep = 1,
}

internal enum SdlGpuBlendOp : uint
{
    Invalid = 0,
    Add = 1,
    Subtract = 2,
    ReverseSubtract = 3,
    Min = 4,
    Max = 5,
}

internal enum SdlGpuBlendFactor : uint
{
    Invalid = 0,
    Zero = 1,
    One = 2,
    SrcColor = 3,
    OneMinusSrcColor = 4,
    DstColor = 5,
    OneMinusDstColor = 6,
    SrcAlpha = 7,
    OneMinusSrcAlpha = 8,
    DstAlpha = 9,
    OneMinusDstAlpha = 10,
}

[Flags]
internal enum SdlGpuColorComponentFlags : byte
{
    Red = 1 << 0,
    Green = 1 << 1,
    Blue = 1 << 2,
    Alpha = 1 << 3,
    All = Red | Green | Blue | Alpha,
}

internal enum SdlGpuFilter : uint
{
    Nearest = 0,
    Linear = 1,
}

internal enum SdlGpuSamplerMipmapMode : uint
{
    Nearest = 0,
    Linear = 1,
}

internal enum SdlGpuSamplerAddressMode : uint
{
    Repeat = 0,
    MirroredRepeat = 1,
    ClampToEdge = 2,
}

internal enum SdlGpuPresentMode : uint
{
    Vsync = 0,
    Immediate = 1,
    Mailbox = 2,
}

internal enum SdlGpuSwapchainComposition : uint
{
    Sdr = 0,
    SdrLinear = 1,
    HdrExtendedLinear = 2,
    Hdr10St2084 = 3,
}

internal enum SdlFlipMode : uint
{
    None = 0,
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlFColor
{
    public float R, G, B, A;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlRect
{
    public int X, Y, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuViewport
{
    public float X, Y, Width, Height, MinDepth, MaxDepth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTextureTransferInfo
{
    public nint TransferBuffer;
    public uint Offset;
    public uint PixelsPerRow;
    public uint RowsPerLayer;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTransferBufferLocation
{
    public nint TransferBuffer;
    public uint Offset;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTextureRegion
{
    public nint Texture;
    public uint MipLevel;
    public uint Layer;
    public uint X, Y, Z;
    public uint Width, Height, Depth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuBlitRegion
{
    public nint Texture;
    public uint MipLevel;
    public uint LayerOrDepthPlane;
    public uint X, Y, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuBufferRegion
{
    public nint Buffer;
    public uint Offset;
    public uint Size;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuSamplerCreateInfo
{
    public SdlGpuFilter MinFilter;
    public SdlGpuFilter MagFilter;
    public SdlGpuSamplerMipmapMode MipmapMode;
    public SdlGpuSamplerAddressMode AddressModeU;
    public SdlGpuSamplerAddressMode AddressModeV;
    public SdlGpuSamplerAddressMode AddressModeW;
    public float MipLodBias;
    public float MaxAnisotropy;
    public SdlGpuCompareOp CompareOp;
    public float MinLod;
    public float MaxLod;
    public byte EnableAnisotropy;
    public byte EnableCompare;
    public byte Padding1;
    public byte Padding2;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlGpuVertexInputState
{
    public void* VertexBufferDescriptions;
    public uint NumVertexBuffers;
    public void* VertexAttributes;
    public uint NumVertexAttributes;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuStencilOpState
{
    public SdlGpuStencilOp FailOp;
    public SdlGpuStencilOp PassOp;
    public SdlGpuStencilOp DepthFailOp;
    public SdlGpuCompareOp CompareOp;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuColorTargetBlendState
{
    public SdlGpuBlendFactor SrcColorBlendFactor;
    public SdlGpuBlendFactor DstColorBlendFactor;
    public SdlGpuBlendOp ColorBlendOp;
    public SdlGpuBlendFactor SrcAlphaBlendFactor;
    public SdlGpuBlendFactor DstAlphaBlendFactor;
    public SdlGpuBlendOp AlphaBlendOp;
    public SdlGpuColorComponentFlags ColorWriteMask;
    public byte EnableBlend;
    public byte EnableColorWriteMask;
    public byte Padding1;
    public byte Padding2;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlGpuShaderCreateInfo
{
    public nuint CodeSize;
    public byte* Code;
    public byte* Entrypoint;
    public SdlGpuShaderFormat Format;
    public SdlGpuShaderStage Stage;
    public uint NumSamplers;
    public uint NumStorageTextures;
    public uint NumStorageBuffers;
    public uint NumUniformBuffers;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTextureCreateInfo
{
    public SdlGpuTextureType Type;
    public SdlGpuTextureFormat Format;
    public SdlGpuTextureUsageFlags Usage;
    public uint Width;
    public uint Height;
    public uint LayerCountOrDepth;
    public uint NumLevels;
    public SdlGpuSampleCount SampleCount;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuBufferCreateInfo
{
    public SdlGpuBufferUsageFlags Usage;
    public uint Size;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTransferBufferCreateInfo
{
    public SdlGpuTransferBufferUsage Usage;
    public uint Size;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuRasterizerState
{
    public SdlGpuFillMode FillMode;
    public SdlGpuCullMode CullMode;
    public SdlGpuFrontFace FrontFace;
    public float DepthBiasConstantFactor;
    public float DepthBiasClamp;
    public float DepthBiasSlopeFactor;
    public byte EnableDepthBias;
    public byte EnableDepthClip;
    public byte Padding1;
    public byte Padding2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuMultisampleState
{
    public SdlGpuSampleCount SampleCount;
    public uint SampleMask;
    public byte EnableMask;
    public byte EnableAlphaToCoverage;
    public byte Padding2;
    public byte Padding3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuDepthStencilState
{
    public SdlGpuCompareOp CompareOp;
    public SdlGpuStencilOpState BackStencilState;
    public SdlGpuStencilOpState FrontStencilState;
    public byte CompareMask;
    public byte WriteMask;
    public byte EnableDepthTest;
    public byte EnableDepthWrite;
    public byte EnableStencilTest;
    public byte Padding1;
    public byte Padding2;
    public byte Padding3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuColorTargetDescription
{
    public SdlGpuTextureFormat Format;
    public SdlGpuColorTargetBlendState BlendState;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SdlGpuGraphicsPipelineTargetInfo
{
    public SdlGpuColorTargetDescription* ColorTargetDescriptions;
    public uint NumColorTargets;
    public SdlGpuTextureFormat DepthStencilFormat;
    public byte HasDepthStencilTarget;
    public byte Padding1;
    public byte Padding2;
    public byte Padding3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuGraphicsPipelineCreateInfo
{
    public nint VertexShader;
    public nint FragmentShader;
    public SdlGpuVertexInputState VertexInputState;
    public SdlGpuPrimitiveType PrimitiveType;
    public SdlGpuRasterizerState RasterizerState;
    public SdlGpuMultisampleState MultisampleState;
    public SdlGpuDepthStencilState DepthStencilState;
    public SdlGpuGraphicsPipelineTargetInfo TargetInfo;
    public uint Props;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuColorTargetInfo
{
    public nint Texture;
    public uint MipLevel;
    public uint LayerOrDepthPlane;
    public SdlFColor ClearColor;
    public SdlGpuLoadOp LoadOp;
    public SdlGpuStoreOp StoreOp;
    public nint ResolveTexture;
    public uint ResolveMipLevel;
    public uint ResolveLayer;
    public byte Cycle;
    public byte CycleResolveTexture;
    public byte Padding1;
    public byte Padding2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuBlitInfo
{
    public SdlGpuBlitRegion Source;
    public SdlGpuBlitRegion Destination;
    public SdlGpuLoadOp LoadOp;
    public SdlFColor ClearColor;
    public SdlFlipMode FlipMode;
    public SdlGpuFilter Filter;
    public byte Cycle;
    public byte Padding1;
    public byte Padding2;
    public byte Padding3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SdlGpuTextureSamplerBinding
{
    public nint Texture;
    public nint Sampler;
}

internal static unsafe partial class SdlGpu
{
    private const string Lib = "SDL3";

    static SdlGpu()
    {
        NativeLibrary.SetDllImportResolver(typeof(SdlGpu).Assembly, Resolve);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureResolver()
    {
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib)
        {
            return 0;
        }

        if (Interop.GpuCsNative.TryLoad(out nint bundled))
        {
            return bundled;
        }

        string[] candidates;
        if (OperatingSystem.IsWindows())
        {
            candidates = ["SDL3.dll"];
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidates = ["libSDL3.dylib", "libSDL3.0.dylib"];
        }
        else
        {
            candidates = ["libSDL3.so.0", "libSDL3.so"];
        }

        foreach (string candidate in candidates)
        {
            string local = Path.Combine(AppContext.BaseDirectory, candidate);
            if (File.Exists(local) && NativeLibrary.TryLoad(local, out nint handle))
            {
                return handle;
            }

            if (NativeLibrary.TryLoad(candidate, out handle))
            {
                return handle;
            }
        }

        return 0;
    }

    public static string GetError() => Marshal.PtrToStringUTF8((nint)SDL_GetError()) ?? "unknown SDL error";

    // Core SDL helpers
    public const uint InitVideo = 0x20;

    [LibraryImport(Lib)]
    public static partial uint SDL_WasInit(uint flags);

    [LibraryImport(Lib)]
    public static partial byte SDL_InitSubSystem(uint flags);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetHint(byte* name, byte* value);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetError();

    [LibraryImport(Lib)]
    public static partial uint SDL_CreateProperties();

    [LibraryImport(Lib)]
    public static partial void SDL_DestroyProperties(uint props);

    [LibraryImport(Lib)]
    public static partial uint SDL_GetWindowProperties(nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetNumberProperty(uint props, byte* name, long value);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetBooleanProperty(uint props, byte* name, byte value);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetStringProperty(uint props, byte* name, byte* value);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetStringProperty(uint props, byte* name, byte* defaultValue);

    // Device
    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUDeviceWithProperties(uint props);

    [LibraryImport(Lib)]
    public static partial void SDL_DestroyGPUDevice(nint device);

    [LibraryImport(Lib)]
    public static partial byte* SDL_GetGPUDeviceDriver(nint device);

    [LibraryImport(Lib)]
    public static partial SdlGpuShaderFormat SDL_GetGPUShaderFormats(nint device);

    [LibraryImport(Lib)]
    public static partial uint SDL_GetGPUDeviceProperties(nint device);

    // Shaders & pipelines
    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUShader(nint device, SdlGpuShaderCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUShader(nint device, nint shader);

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUGraphicsPipeline(
        nint device, SdlGpuGraphicsPipelineCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUGraphicsPipeline(nint device, nint pipeline);

    // Buffers, textures, samplers, transfer buffers
    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUBuffer(nint device, SdlGpuBufferCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUBuffer(nint device, nint buffer);

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUTransferBuffer(
        nint device, SdlGpuTransferBufferCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUTransferBuffer(nint device, nint transferBuffer);

    [LibraryImport(Lib)]
    public static partial void* SDL_MapGPUTransferBuffer(nint device, nint transferBuffer, byte cycle);

    [LibraryImport(Lib)]
    public static partial void SDL_UnmapGPUTransferBuffer(nint device, nint transferBuffer);

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUTexture(nint device, SdlGpuTextureCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUTexture(nint device, nint texture);

    [LibraryImport(Lib)]
    public static partial nint SDL_CreateGPUSampler(nint device, SdlGpuSamplerCreateInfo* createInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUSampler(nint device, nint sampler);

    // Command buffers & uniforms
    [LibraryImport(Lib)]
    public static partial nint SDL_AcquireGPUCommandBuffer(nint device);

    [LibraryImport(Lib)]
    public static partial byte SDL_SubmitGPUCommandBuffer(nint commandBuffer);

    [LibraryImport(Lib)]
    public static partial nint SDL_SubmitGPUCommandBufferAndAcquireFence(nint commandBuffer);

    [LibraryImport(Lib)]
    public static partial byte SDL_CancelGPUCommandBuffer(nint commandBuffer);

    [LibraryImport(Lib)]
    public static partial byte SDL_QueryGPUFence(nint device, nint fence);

    [LibraryImport(Lib)]
    public static partial byte SDL_WaitForGPUFences(
        nint device, byte waitAll, nint* fences, uint numFences);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseGPUFence(nint device, nint fence);

    [LibraryImport(Lib)]
    public static partial byte SDL_WaitForGPUIdle(nint device);

    [LibraryImport(Lib)]
    public static partial void SDL_PushGPUVertexUniformData(
        nint commandBuffer, uint slotIndex, void* data, uint length);

    [LibraryImport(Lib)]
    public static partial void SDL_PushGPUFragmentUniformData(
        nint commandBuffer, uint slotIndex, void* data, uint length);

    // Copy pass
    [LibraryImport(Lib)]
    public static partial nint SDL_BeginGPUCopyPass(nint commandBuffer);

    [LibraryImport(Lib)]
    public static partial void SDL_UploadToGPUBuffer(
        nint copyPass, SdlGpuTransferBufferLocation* source, SdlGpuBufferRegion* destination, byte cycle);

    [LibraryImport(Lib)]
    public static partial void SDL_UploadToGPUTexture(
        nint copyPass, SdlGpuTextureTransferInfo* source, SdlGpuTextureRegion* destination, byte cycle);

    [LibraryImport(Lib)]
    public static partial void SDL_DownloadFromGPUTexture(
        nint copyPass, SdlGpuTextureRegion* source, SdlGpuTextureTransferInfo* destination);

    [LibraryImport(Lib)]
    public static partial void SDL_EndGPUCopyPass(nint copyPass);

    // Render pass
    [LibraryImport(Lib)]
    public static partial nint SDL_BeginGPURenderPass(
        nint commandBuffer,
        SdlGpuColorTargetInfo* colorTargetInfos,
        uint numColorTargets,
        void* depthStencilTargetInfo);

    [LibraryImport(Lib)]
    public static partial void SDL_BindGPUGraphicsPipeline(nint renderPass, nint pipeline);

    [LibraryImport(Lib)]
    public static partial void SDL_SetGPUViewport(nint renderPass, SdlGpuViewport* viewport);

    [LibraryImport(Lib)]
    public static partial void SDL_SetGPUScissor(nint renderPass, SdlRect* scissor);

    [LibraryImport(Lib)]
    public static partial void SDL_BindGPUVertexStorageBuffers(
        nint renderPass, uint firstSlot, nint* storageBuffers, uint numBindings);

    [LibraryImport(Lib)]
    public static partial void SDL_BindGPUFragmentSamplers(
        nint renderPass, uint firstSlot, SdlGpuTextureSamplerBinding* textureSamplerBindings, uint numBindings);

    [LibraryImport(Lib)]
    public static partial void SDL_BindGPUFragmentStorageBuffers(
        nint renderPass, uint firstSlot, nint* storageBuffers, uint numBindings);

    [LibraryImport(Lib)]
    public static partial void SDL_DrawGPUPrimitives(
        nint renderPass, uint numVertices, uint numInstances, uint firstVertex, uint firstInstance);

    [LibraryImport(Lib)]
    public static partial void SDL_EndGPURenderPass(nint renderPass);

    // Blit
    [LibraryImport(Lib)]
    public static partial void SDL_BlitGPUTexture(nint commandBuffer, SdlGpuBlitInfo* info);

    // Swapchain
    [LibraryImport(Lib)]
    public static partial byte SDL_ClaimWindowForGPUDevice(nint device, nint window);

    [LibraryImport(Lib)]
    public static partial void SDL_ReleaseWindowFromGPUDevice(nint device, nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_WindowSupportsGPUPresentMode(
        nint device, nint window, SdlGpuPresentMode presentMode);

    [LibraryImport(Lib)]
    public static partial byte SDL_SetGPUSwapchainParameters(
        nint device, nint window, SdlGpuSwapchainComposition swapchainComposition, SdlGpuPresentMode presentMode);

    [LibraryImport(Lib)]
    public static partial SdlGpuTextureFormat SDL_GetGPUSwapchainTextureFormat(nint device, nint window);

    [LibraryImport(Lib)]
    public static partial byte SDL_WaitAndAcquireGPUSwapchainTexture(
        nint commandBuffer, nint window, nint* swapchainTexture, uint* swapchainWidth, uint* swapchainHeight);
}
