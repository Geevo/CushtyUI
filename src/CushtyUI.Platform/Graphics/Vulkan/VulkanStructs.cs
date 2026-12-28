using System.Runtime.InteropServices;

namespace CushtyUI.Graphics.Vulkan;

// Vulkan's structures as vulkan.h lays them out, with the fields the renderer never sets named by what they are.
// Each that starts with a type makes itself with it: new SubmitInfo() is ready to fill in.

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ExtensionProperties
{
    public fixed byte Name[256];
    public uint Version;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct LayerProperties
{
    public fixed byte Name[256];
    public uint SpecVersion, ImplementationVersion;
    public fixed byte Description[256];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ApplicationInfo()
{
    public int Type = 0;
    public void* Next;
    public byte* Name;
    public uint Version;
    public byte* Engine;
    public uint EngineVersion;
    public uint ApiVersion;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct InstanceInfo()
{
    public int Type = 1;
    public void* Next;
    public uint Flags;
    public ApplicationInfo* Application;
    public uint LayerCount;
    public byte** Layers;
    public uint ExtensionCount;
    public byte** Extensions;
}

// The first of its limits are the only ones read; the rest keep its size.
[StructLayout(LayoutKind.Explicit, Size = 824)]
internal unsafe struct PhysicalDeviceProperties
{
    [FieldOffset(0)]
    public uint ApiVersion;

    [FieldOffset(16)]
    public int DeviceType;

    [FieldOffset(20)]
    public fixed byte Name[256];

    [FieldOffset(300)]
    public uint MaxImageSide;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PhysicalDeviceMemory
{
    public uint TypeCount;
    public fixed uint Types[32 * 2]; // each its properties, then its heap
    public uint HeapCount;
    public fixed ulong Heaps[16 * 2];
}

[StructLayout(LayoutKind.Sequential)]
internal struct QueueFamily
{
    public uint Flags, Count, TimestampBits, GranularityX, GranularityY, GranularityZ;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DeviceQueueInfo()
{
    public int Type = 2;
    public void* Next;
    public uint Flags, Family, Count;
    public float* Priorities;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DeviceInfo()
{
    public int Type = 3;
    public void* Next;
    public uint Flags;
    public uint QueueInfoCount;
    public DeviceQueueInfo* QueueInfos;
    public uint LayerCount;
    public byte** Layers;
    public uint ExtensionCount;
    public byte** Extensions;
    public PhysicalDeviceFeatures* Features;
}

/// <summary>VkPhysicalDeviceFeatures: 55 switches of four bytes, of which one matters here.</summary>
[StructLayout(LayoutKind.Explicit, Size = 55 * sizeof(uint))]
internal struct PhysicalDeviceFeatures
{
    [FieldOffset(22 * sizeof(uint))]
    public uint TextureCompressionBc;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SubmitInfo()
{
    public int Type = 4;
    public void* Next;
    public uint WaitCount;
    public ulong* Waits;
    public uint* WaitStages;
    public uint CommandCount;
    public nint* Commands;
    public uint SignalCount;
    public ulong* Signals;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MemoryInfo()
{
    public int Type = 5;
    public void* Next;
    public ulong Size;
    public uint MemoryType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MemoryRequirements
{
    public ulong Size, Alignment;
    public uint TypeBits;
}

/// <summary>A fence's (type 8) or a semaphore's (type 9), which say nothing but their flags.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FlagsInfo
{
    public const int Fence = 8;
    public const int Semaphore = 9;

    public int Type;
    public void* Next;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BufferInfo()
{
    public int Type = 12;
    public void* Next;
    public uint Flags;
    public ulong Size;
    public uint Usage;
    public int Sharing;
    public uint FamilyCount;
    public uint* Families;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ImageInfo()
{
    public int Type = 14;
    public void* Next;
    public uint Flags;
    public int Dimension = 1; // 2D
    public int Format;
    public uint Width, Height;
    public uint Depth = 1;
    public uint MipLevels = 1;
    public uint Layers = 1;
    public int Samples = 1;
    public int Tiling;
    public uint Usage;
    public int Sharing;
    public uint FamilyCount;
    public uint* Families;
    public int Layout;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ImageRange()
{
    public uint Aspect = Vk.AspectColor;
    public uint FirstMip;
    public uint MipCount = 1;
    public uint FirstLayer;
    public uint LayerCount = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ImageViewInfo()
{
    public const int Plain = 1;
    public const int Array = 5;

    public int Type = 15;
    public void* Next;
    public uint Flags;
    public ulong Image;
    public int Dimension = Plain;
    public int Format;
    public int R, G, B, A; // as they are
    public ImageRange Range = new();
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ShaderInfo()
{
    public int Type = 16;
    public void* Next;
    public uint Flags;
    public nuint Size;
    public byte* Code;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ShaderStage()
{
    public int Type = 18;
    public void* Next;
    public uint Flags;
    public uint Stage;
    public ulong Module;
    public byte* Entry;
    public void* Constants;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VertexInputState()
{
    public int Type = 19;
    public void* Next;
    public uint Flags;
    public uint BindingCount;
    public void* Bindings;
    public uint AttributeCount;
    public void* Attributes;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct InputAssemblyState()
{
    public const int TriangleList = 3;
    public const int TriangleStrip = 4;

    public int Type = 20;
    public void* Next;
    public uint Flags;
    public int Topology;
    public uint PrimitiveRestart;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ViewportState()
{
    public int Type = 22;
    public void* Next;
    public uint Flags;
    public uint ViewportCount = 1;
    public void* Viewports;
    public uint ScissorCount = 1;
    public void* Scissors;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RasterizationState()
{
    public int Type = 23;
    public void* Next;
    public uint Flags, DepthClamp, Discard;
    public int PolygonMode;
    public uint Cull;
    public int FrontFace;
    public uint DepthBias;
    public float DepthBiasConstant, DepthBiasClamp, DepthBiasSlope;
    public float LineWidth = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MultisampleState()
{
    public int Type = 24;
    public void* Next;
    public uint Flags;
    public int Samples = 1;
    public uint SampleShading;
    public float LeastShading;
    public void* Mask;
    public uint AlphaToCoverage, AlphaToOne;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BlendAttachment()
{
    public const int One = 1;
    public const int OneMinusSourceAlpha = 7;

    public uint Enable;
    public int Source, Destination, Op, SourceAlpha, DestinationAlpha, AlphaOp;
    public uint WriteMask = 0xF;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BlendState()
{
    public int Type = 26;
    public void* Next;
    public uint Flags, LogicOpEnable;
    public int LogicOp;
    public uint AttachmentCount = 1;
    public BlendAttachment* Attachments;
    public fixed float Constants[4];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DynamicState()
{
    public int Type = 27;
    public void* Next;
    public uint Flags;
    public uint Count;
    public int* States;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PipelineInfo()
{
    public int Type = 28;
    public void* Next;
    public uint Flags;
    public uint StageCount;
    public ShaderStage* Stages;
    public VertexInputState* VertexInput;
    public InputAssemblyState* InputAssembly;
    public void* Tessellation;
    public ViewportState* Viewport;
    public RasterizationState* Rasterization;
    public MultisampleState* Multisample;
    public void* DepthStencil;
    public BlendState* Blend;
    public DynamicState* Dynamic;
    public ulong Layout;
    public ulong RenderPass;
    public uint Subpass;
    public ulong BasePipeline;
    public int BaseIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PipelineLayoutInfo()
{
    public int Type = 30;
    public void* Next;
    public uint Flags;
    public uint SetCount;
    public ulong* Sets;
    public uint PushRangeCount;
    public void* PushRanges;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SamplerInfo()
{
    private const int ClampToEdge = 2;

    public int Type = 31;
    public void* Next;
    public uint Flags;
    public int MagFilter, MinFilter, MipMode;
    public int AddressU = ClampToEdge, AddressV = ClampToEdge, AddressW = ClampToEdge;
    public float MipBias;
    public uint Anisotropy;
    public float MaxAnisotropy = 1;
    public uint Compare;
    public int CompareOp;
    public float MinLod;
    public float MaxLod = 32;
    public int Border;
    public uint Unnormalized;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SetBinding
{
    public uint Binding;
    public int Type;
    public uint Count;
    public uint Stages;
    public ulong* Samplers;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SetLayoutInfo()
{
    public int Type = 32;
    public void* Next;
    public uint Flags;
    public uint Count;
    public SetBinding* Bindings;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DescriptorPoolSize
{
    public int Type;
    public uint Count;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DescriptorPoolInfo()
{
    public int Type = 33;
    public void* Next;
    public uint Flags;
    public uint MaxSets;
    public uint SizeCount;
    public DescriptorPoolSize* Sizes;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DescriptorSetInfo()
{
    public int Type = 34;
    public void* Next;
    public ulong Pool;
    public uint Count;
    public ulong* Layouts;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DescriptorImage
{
    public ulong Sampler;
    public ulong View;
    public int Layout;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DescriptorBuffer
{
    public ulong Buffer, Offset, Range;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WriteDescriptor()
{
    public int Type = 35;
    public void* Next;
    public ulong Set;
    public uint Binding;
    public uint ArrayElement;
    public uint Count = 1;
    public int DescriptorType;
    public DescriptorImage* Image;
    public DescriptorBuffer* Buffer;
    public void* TexelView;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FramebufferInfo()
{
    public int Type = 37;
    public void* Next;
    public uint Flags;
    public ulong RenderPass;
    public uint Count = 1;
    public ulong* Attachments;
    public uint Width, Height;
    public uint Layers = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AttachmentDescription
{
    public const int Load = 0;
    public const int Clear = 1;
    public const int DontCare = 2;

    public uint Flags;
    public int Format, Samples, LoadOp, StoreOp, StencilLoadOp, StencilStoreOp, InitialLayout, FinalLayout;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AttachmentReference
{
    public uint Attachment;
    public int Layout;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SubpassDescription
{
    public uint Flags;
    public int BindPoint;
    public uint InputCount;
    public AttachmentReference* Inputs;
    public uint ColorCount;
    public AttachmentReference* Colors;
    public AttachmentReference* Resolves;
    public AttachmentReference* DepthStencil;
    public uint PreserveCount;
    public uint* Preserves;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RenderPassInfo()
{
    public int Type = 38;
    public void* Next;
    public uint Flags;
    public uint AttachmentCount = 1;
    public AttachmentDescription* Attachments;
    public uint SubpassCount = 1;
    public SubpassDescription* Subpasses;
    public uint DependencyCount;
    public void* Dependencies;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CommandPoolInfo()
{
    public const uint ResetEach = 2;

    public int Type = 39;
    public void* Next;
    public uint Flags = ResetEach;
    public uint Family;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CommandBufferInfo()
{
    public int Type = 40;
    public void* Next;
    public ulong Pool;
    public int Level;
    public uint Count = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CommandBeginInfo()
{
    public const uint Once = 1;

    public int Type = 42;
    public void* Next;
    public uint Flags = Once;
    public void* Inheritance;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect
{
    public int X, Y;
    public uint Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Viewport
{
    public float X, Y, Width, Height, MinDepth, MaxDepth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ClearColor
{
    public float R, G, B, A;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RenderPassBeginInfo()
{
    public int Type = 43;
    public void* Next;
    public ulong RenderPass;
    public ulong Framebuffer;
    public Rect Area;
    public uint ClearCount = 1;
    public ClearColor* Clears;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct BufferBarrier()
{
    public int Type = 44;
    public void* Next;
    public uint SourceAccess, DestinationAccess;
    public uint SourceFamily = Vk.WholeFamily, DestinationFamily = Vk.WholeFamily;
    public ulong Buffer, Offset, Size;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ImageBarrier()
{
    public int Type = 45;
    public void* Next;
    public uint SourceAccess, DestinationAccess;
    public int OldLayout, NewLayout;
    public uint SourceFamily = Vk.WholeFamily, DestinationFamily = Vk.WholeFamily;
    public ulong Image;
    public ImageRange Range = new();
}

[StructLayout(LayoutKind.Sequential)]
internal struct ImageLayers()
{
    public uint Aspect = Vk.AspectColor;
    public uint Mip;
    public uint FirstLayer;
    public uint LayerCount = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BufferImageCopy()
{
    public ulong BufferOffset;
    public uint RowLength, ImageHeight; // in pixels; 0 for the width and height copied
    public ImageLayers Layers = new();
    public int X, Y, Z;
    public uint Width, Height;
    public uint Depth = 1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ImageCopy()
{
    public ImageLayers SourceLayers = new();
    public int SourceX, SourceY, SourceZ;
    public ImageLayers DestinationLayers = new();
    public int DestinationX, DestinationY, DestinationZ;
    public uint Width, Height;
    public uint Depth = 1;
}

/// <summary>
/// A Wayland, Xlib, xcb or Win32 window's: its display, connection or module, then the window (an xcb window id in
/// the low 32 bits).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SurfaceInfo
{
    public const int Xlib = 1000004000;
    public const int Xcb = 1000005000;
    public const int Wayland = 1000006000;
    public const int Win32 = 1000009000;

    public int Type;
    public void* Next;
    public uint Flags;
    public nint Display;
    public nint Window;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCapabilities
{
    /// <summary>The width of a surface that takes its swapchain's size, as a Wayland one does.</summary>
    public const uint Any = 0xFFFFFFFF;

    public uint MinImages, MaxImages; // 0 most: no limit
    public uint Width, Height, MinWidth, MinHeight, MaxWidth, MaxHeight;
    public uint MaxLayers, SupportedTransforms, CurrentTransform, CompositeAlpha, Usage;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceFormat
{
    public int Format, ColorSpace;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SwapchainInfo()
{
    public int Type = 1000001000;
    public void* Next;
    public uint Flags;
    public ulong Surface;
    public uint MinImages;
    public int Format, ColorSpace;
    public uint Width, Height;
    public uint Layers = 1;
    public uint Usage;
    public int Sharing;
    public uint FamilyCount;
    public uint* Families;
    public uint Transform, CompositeAlpha;
    public int PresentMode;
    public uint Clipped = 1;
    public ulong Old;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PresentInfo()
{
    public int Type = 1000001001;
    public void* Next;
    public uint WaitCount;
    public ulong* Waits;
    public uint SwapchainCount;
    public ulong* Swapchains;
    public uint* Images;
    public int* Results;
}
