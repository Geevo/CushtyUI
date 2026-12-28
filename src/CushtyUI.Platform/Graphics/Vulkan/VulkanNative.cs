using System.Runtime.InteropServices;

namespace CushtyUI.Graphics.Vulkan;

/// <summary>
/// The Vulkan functions the renderer calls, found through the loader, and the numbers it gives them. Names are
/// vulkan.h's without their prefix. The structures are in VulkanStructs.cs.
/// </summary>
internal static unsafe class Vk
{
    public const int Success = 0;
    public const int NotReady = 1;
    public const int Timeout = 2;
    public const int Suboptimal = 1000001003;
    public const int OutOfDate = -1000001004;
    public const int DeviceLost = -4;

    public const uint Version11 = (1u << 22) | (1u << 12);

    public const int FormatR8 = 9;
    public const int FormatRgba8 = 37;
    public const int FormatBgra8 = 44;
    public const int FormatRgba16Float = 97;
    public const int FormatBc1 = 133;
    public const int FormatBc3 = 137;
    public const int FormatBc7 = 145;

    public const int LayoutUndefined = 0;
    public const int LayoutGeneral = 1;
    public const int LayoutTarget = 2;
    public const int LayoutRead = 5;
    public const int LayoutCopySource = 6;
    public const int LayoutCopyTarget = 7;
    public const int LayoutPresent = 1000001002;

    public const uint ImageCopySource = 0x1;
    public const uint ImageCopyTarget = 0x2;
    public const uint ImageSampled = 0x4;
    public const uint ImageTarget = 0x10;

    public const uint BufferCopySource = 0x1;
    public const uint BufferCopyTarget = 0x2;
    public const uint BufferUniform = 0x10;
    public const uint BufferStorage = 0x20;

    public const uint MemoryDeviceLocal = 0x1;
    public const uint MemoryHostVisible = 0x2;
    public const uint MemoryHostCoherent = 0x4;
    public const uint MemoryHostCached = 0x8;

    public const uint AccessShaderRead = 0x20;
    public const uint AccessTargetRead = 0x80;
    public const uint AccessTargetWrite = 0x100;
    public const uint AccessCopyRead = 0x800;
    public const uint AccessCopyWrite = 0x1000;
    public const uint AccessHostRead = 0x2000;

    public const uint StageFragment = 0x80;
    public const uint StageTarget = 0x400;
    public const uint StageCopy = 0x1000;
    public const uint StageEnd = 0x2000;
    public const uint StageHost = 0x4000;

    public const uint ShaderVertex = 0x1;
    public const uint ShaderFragment = 0x10;

    public const int DescriptorImage = 1;
    public const int DescriptorStorage = 7;
    public const int DescriptorUniformDynamic = 8;

    public const int PresentImmediate = 0;
    public const int PresentMailbox = 1;
    public const int PresentFifo = 2;

    public const uint CompositeOpaque = 0x1;
    public const uint CompositePreMultiplied = 0x2;
    public const uint CompositeInherit = 0x8;

    public const uint AspectColor = 1;
    public const uint WholeFamily = 0xFFFFFFFF;

    private static delegate* unmanaged<nint, byte*, nint> s_getInstanceProcAddr;

    public static delegate* unmanaged<uint*, int> EnumerateInstanceVersion;
    public static delegate* unmanaged<byte*, uint*, ExtensionProperties*, int> EnumerateInstanceExtensions;
    public static delegate* unmanaged<uint*, LayerProperties*, int> EnumerateInstanceLayers;
    public static delegate* unmanaged<InstanceInfo*, nint, nint*, int> CreateInstance;

    public static delegate* unmanaged<nint, uint*, nint*, int> EnumeratePhysicalDevices;
    public static delegate* unmanaged<nint, PhysicalDeviceProperties*, void> GetPhysicalDeviceProperties;
    public static delegate* unmanaged<nint, PhysicalDeviceFeatures*, void> GetPhysicalDeviceFeatures;
    public static delegate* unmanaged<nint, PhysicalDeviceMemory*, void> GetPhysicalDeviceMemory;
    public static delegate* unmanaged<nint, uint*, QueueFamily*, void> GetQueueFamilies;
    public static delegate* unmanaged<nint, DeviceInfo*, nint, nint*, int> CreateDevice;
    public static delegate* unmanaged<nint, nint, void> DestroyDevice;
    public static delegate* unmanaged<nint, int> DeviceWaitIdle;
    public static delegate* unmanaged<nint, uint, uint, nint*, void> GetDeviceQueue;
    public static delegate* unmanaged<nint, uint, SubmitInfo*, ulong, int> QueueSubmit;

    public static delegate* unmanaged<nint, MemoryInfo*, nint, ulong*, int> AllocateMemory;
    public static delegate* unmanaged<nint, ulong, nint, void> FreeMemory;
    public static delegate* unmanaged<nint, ulong, ulong, ulong, uint, void**, int> MapMemory;
    public static delegate* unmanaged<nint, BufferInfo*, nint, ulong*, int> CreateBuffer;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyBuffer;
    public static delegate* unmanaged<nint, ulong, MemoryRequirements*, void> GetBufferMemoryRequirements;
    public static delegate* unmanaged<nint, ulong, ulong, ulong, int> BindBufferMemory;
    public static delegate* unmanaged<nint, ImageInfo*, nint, ulong*, int> CreateImage;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyImage;
    public static delegate* unmanaged<nint, ulong, MemoryRequirements*, void> GetImageMemoryRequirements;
    public static delegate* unmanaged<nint, ulong, ulong, ulong, int> BindImageMemory;
    public static delegate* unmanaged<nint, ImageViewInfo*, nint, ulong*, int> CreateImageView;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyImageView;
    public static delegate* unmanaged<nint, SamplerInfo*, nint, ulong*, int> CreateSampler;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroySampler;

    public static delegate* unmanaged<nint, ShaderInfo*, nint, ulong*, int> CreateShaderModule;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyShaderModule;
    public static delegate* unmanaged<nint, RenderPassInfo*, nint, ulong*, int> CreateRenderPass;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyRenderPass;
    public static delegate* unmanaged<nint, FramebufferInfo*, nint, ulong*, int> CreateFramebuffer;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyFramebuffer;
    public static delegate* unmanaged<nint, SetLayoutInfo*, nint, ulong*, int> CreateSetLayout;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroySetLayout;
    public static delegate* unmanaged<nint, PipelineLayoutInfo*, nint, ulong*, int> CreatePipelineLayout;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyPipelineLayout;
    public static delegate* unmanaged<nint, ulong, uint, PipelineInfo*, nint, ulong*, int> CreatePipelines;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyPipeline;
    public static delegate* unmanaged<nint, DescriptorPoolInfo*, nint, ulong*, int> CreateDescriptorPool;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyDescriptorPool;
    public static delegate* unmanaged<nint, DescriptorSetInfo*, ulong*, int> AllocateDescriptorSets;
    public static delegate* unmanaged<nint, uint, WriteDescriptor*, uint, nint, void> UpdateDescriptorSets;

    public static delegate* unmanaged<nint, FlagsInfo*, nint, ulong*, int> CreateFence;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyFence;
    public static delegate* unmanaged<nint, uint, ulong*, int> ResetFences;
    public static delegate* unmanaged<nint, ulong, int> GetFenceStatus;
    public static delegate* unmanaged<nint, uint, ulong*, uint, ulong, int> WaitForFences;
    public static delegate* unmanaged<nint, FlagsInfo*, nint, ulong*, int> CreateSemaphore;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroySemaphore;

    public static delegate* unmanaged<nint, CommandPoolInfo*, nint, ulong*, int> CreateCommandPool;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroyCommandPool;
    public static delegate* unmanaged<nint, CommandBufferInfo*, nint*, int> AllocateCommandBuffers;
    public static delegate* unmanaged<nint, CommandBeginInfo*, int> BeginCommandBuffer;
    public static delegate* unmanaged<nint, int> EndCommandBuffer;
    public static delegate* unmanaged<nint, uint, uint, uint, uint, void*, uint, BufferBarrier*, uint, ImageBarrier*,
        void> CmdPipelineBarrier;
    public static delegate* unmanaged<nint, RenderPassBeginInfo*, int, void> CmdBeginRenderPass;
    public static delegate* unmanaged<nint, void> CmdEndRenderPass;
    public static delegate* unmanaged<nint, uint, uint, Viewport*, void> CmdSetViewport;
    public static delegate* unmanaged<nint, uint, uint, Rect*, void> CmdSetScissor;
    public static delegate* unmanaged<nint, int, ulong, void> CmdBindPipeline;
    public static delegate* unmanaged<nint, int, ulong, uint, uint, ulong*, uint, uint*, void> CmdBindDescriptorSets;
    public static delegate* unmanaged<nint, uint, uint, uint, uint, void> CmdDraw;
    public static delegate* unmanaged<nint, ulong, ulong, int, uint, BufferImageCopy*, void> CmdCopyBufferToImage;
    public static delegate* unmanaged<nint, ulong, int, ulong, uint, BufferImageCopy*, void> CmdCopyImageToBuffer;
    public static delegate* unmanaged<nint, ulong, int, ulong, int, uint, ImageCopy*, void> CmdCopyImage;

    public static delegate* unmanaged<nint, void*, nint, ulong*, int> CreateWaylandSurface;
    public static delegate* unmanaged<nint, void*, nint, ulong*, int> CreateXlibSurface;
    public static delegate* unmanaged<nint, void*, nint, ulong*, int> CreateXcbSurface;
    public static delegate* unmanaged<nint, void*, nint, ulong*, int> CreateWin32Surface;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroySurface;
    public static delegate* unmanaged<nint, uint, ulong, uint*, int> GetSurfaceSupport;
    public static delegate* unmanaged<nint, ulong, SurfaceCapabilities*, int> GetSurfaceCapabilities;
    public static delegate* unmanaged<nint, ulong, uint*, SurfaceFormat*, int> GetSurfaceFormats;
    public static delegate* unmanaged<nint, ulong, uint*, int*, int> GetSurfacePresentModes;
    public static delegate* unmanaged<nint, SwapchainInfo*, nint, ulong*, int> CreateSwapchain;
    public static delegate* unmanaged<nint, ulong, nint, void> DestroySwapchain;
    public static delegate* unmanaged<nint, ulong, uint*, ulong*, int> GetSwapchainImages;
    public static delegate* unmanaged<nint, ulong, ulong, ulong, ulong, uint*, int> AcquireNextImage;
    public static delegate* unmanaged<nint, PresentInfo*, int> QueuePresent;

    public static void Check(int result, string call)
    {
        if (result < 0)
        {
            throw new InvalidOperationException($"{call} failed: VkResult {result}");
        }
    }

    /// <summary>Finds the loader and what can be called before there is an instance.</summary>
    public static void LoadLibrary()
    {
        string name = OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1";
        // From System32 on Windows, where a planted copy elsewhere would be taken first.
        const DllImportSearchPath From = DllImportSearchPath.System32;
        // Android has the loader by its unversioned name only.
        bool found = NativeLibrary.TryLoad(name, typeof(Vk).Assembly, From, out nint library)
            || (!OperatingSystem.IsWindows() && NativeLibrary.TryLoad("libvulkan.so", out library));
        if (!found)
        {
            throw new InvalidOperationException($"No Vulkan loader ({name}) on this system.");
        }

        s_getInstanceProcAddr =
            (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(library, "vkGetInstanceProcAddr");
        EnumerateInstanceVersion =
            (delegate* unmanaged<uint*, int>)Find(0, "vkEnumerateInstanceVersion"u8, needed: false);
        EnumerateInstanceExtensions = (delegate* unmanaged<byte*, uint*, ExtensionProperties*, int>)
            Find(0, "vkEnumerateInstanceExtensionProperties"u8);
        EnumerateInstanceLayers = (delegate* unmanaged<uint*, LayerProperties*, int>)
            Find(0, "vkEnumerateInstanceLayerProperties"u8);
        CreateInstance = (delegate* unmanaged<InstanceInfo*, nint, nint*, int>)Find(0, "vkCreateInstance"u8);
    }

    private static nint Find(nint instance, ReadOnlySpan<byte> name, bool needed = true)
    {
        nint function;
        fixed (byte* text = name)
        {
            function = s_getInstanceProcAddr(instance, text);
        }

        if (function == 0 && needed)
        {
            throw new InvalidOperationException(
                $"Vulkan has no {System.Text.Encoding.UTF8.GetString(name)}.");
        }

        return function;
    }

    /// <summary>A function of an extension, or 0 where there's none: through the instance, or a device.</summary>
    public static nint Function(nint instance, ReadOnlySpan<byte> name) => Find(instance, name, needed: false);

    /// <summary>A function of a device's extension, or 0 where the device wasn't made with it.</summary>
    public static nint DeviceFunction(nint device, ReadOnlySpan<byte> name)
    {
        var getDeviceProcAddr = (delegate* unmanaged<nint, byte*, nint>)Find(Gpu.Instance, "vkGetDeviceProcAddr"u8);
        fixed (byte* text = name)
        {
            return getDeviceProcAddr(device, text);
        }
    }

    /// <summary>Finds everything else, through the instance: it works for any device made from it.</summary>
    public static void LoadInstance(nint instance)
    {
        EnumeratePhysicalDevices = (delegate* unmanaged<nint, uint*, nint*, int>)
            Find(instance, "vkEnumeratePhysicalDevices"u8);
        GetPhysicalDeviceProperties = (delegate* unmanaged<nint, PhysicalDeviceProperties*, void>)
            Find(instance, "vkGetPhysicalDeviceProperties"u8);
        GetPhysicalDeviceFeatures = (delegate* unmanaged<nint, PhysicalDeviceFeatures*, void>)
            Find(instance, "vkGetPhysicalDeviceFeatures"u8);
        GetPhysicalDeviceMemory = (delegate* unmanaged<nint, PhysicalDeviceMemory*, void>)
            Find(instance, "vkGetPhysicalDeviceMemoryProperties"u8);
        GetQueueFamilies = (delegate* unmanaged<nint, uint*, QueueFamily*, void>)
            Find(instance, "vkGetPhysicalDeviceQueueFamilyProperties"u8);
        CreateDevice = (delegate* unmanaged<nint, DeviceInfo*, nint, nint*, int>)Find(instance, "vkCreateDevice"u8);
        DestroyDevice = (delegate* unmanaged<nint, nint, void>)Find(instance, "vkDestroyDevice"u8);
        DeviceWaitIdle = (delegate* unmanaged<nint, int>)Find(instance, "vkDeviceWaitIdle"u8);
        GetDeviceQueue = (delegate* unmanaged<nint, uint, uint, nint*, void>)Find(instance, "vkGetDeviceQueue"u8);
        QueueSubmit = (delegate* unmanaged<nint, uint, SubmitInfo*, ulong, int>)Find(instance, "vkQueueSubmit"u8);
        AllocateMemory = (delegate* unmanaged<nint, MemoryInfo*, nint, ulong*, int>)
            Find(instance, "vkAllocateMemory"u8);
        FreeMemory = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkFreeMemory"u8);
        MapMemory = (delegate* unmanaged<nint, ulong, ulong, ulong, uint, void**, int>)Find(instance, "vkMapMemory"u8);
        CreateBuffer = (delegate* unmanaged<nint, BufferInfo*, nint, ulong*, int>)Find(instance, "vkCreateBuffer"u8);
        DestroyBuffer = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyBuffer"u8);
        GetBufferMemoryRequirements = (delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)
            Find(instance, "vkGetBufferMemoryRequirements"u8);
        BindBufferMemory = (delegate* unmanaged<nint, ulong, ulong, ulong, int>)Find(instance, "vkBindBufferMemory"u8);
        CreateImage = (delegate* unmanaged<nint, ImageInfo*, nint, ulong*, int>)Find(instance, "vkCreateImage"u8);
        DestroyImage = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyImage"u8);
        GetImageMemoryRequirements = (delegate* unmanaged<nint, ulong, MemoryRequirements*, void>)
            Find(instance, "vkGetImageMemoryRequirements"u8);
        BindImageMemory = (delegate* unmanaged<nint, ulong, ulong, ulong, int>)Find(instance, "vkBindImageMemory"u8);
        CreateImageView = (delegate* unmanaged<nint, ImageViewInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateImageView"u8);
        DestroyImageView = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyImageView"u8);
        CreateSampler = (delegate* unmanaged<nint, SamplerInfo*, nint, ulong*, int>)Find(instance, "vkCreateSampler"u8);
        DestroySampler = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroySampler"u8);
        CreateShaderModule = (delegate* unmanaged<nint, ShaderInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateShaderModule"u8);
        DestroyShaderModule = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyShaderModule"u8);
        CreateRenderPass = (delegate* unmanaged<nint, RenderPassInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateRenderPass"u8);
        DestroyRenderPass = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyRenderPass"u8);
        CreateFramebuffer = (delegate* unmanaged<nint, FramebufferInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateFramebuffer"u8);
        DestroyFramebuffer = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyFramebuffer"u8);
        CreateSetLayout = (delegate* unmanaged<nint, SetLayoutInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateDescriptorSetLayout"u8);
        DestroySetLayout = (delegate* unmanaged<nint, ulong, nint, void>)
            Find(instance, "vkDestroyDescriptorSetLayout"u8);
        CreatePipelineLayout = (delegate* unmanaged<nint, PipelineLayoutInfo*, nint, ulong*, int>)
            Find(instance, "vkCreatePipelineLayout"u8);
        DestroyPipelineLayout = (delegate* unmanaged<nint, ulong, nint, void>)
            Find(instance, "vkDestroyPipelineLayout"u8);
        CreatePipelines = (delegate* unmanaged<nint, ulong, uint, PipelineInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateGraphicsPipelines"u8);
        DestroyPipeline = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyPipeline"u8);
        CreateDescriptorPool = (delegate* unmanaged<nint, DescriptorPoolInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateDescriptorPool"u8);
        DestroyDescriptorPool = (delegate* unmanaged<nint, ulong, nint, void>)
            Find(instance, "vkDestroyDescriptorPool"u8);
        AllocateDescriptorSets = (delegate* unmanaged<nint, DescriptorSetInfo*, ulong*, int>)
            Find(instance, "vkAllocateDescriptorSets"u8);
        UpdateDescriptorSets = (delegate* unmanaged<nint, uint, WriteDescriptor*, uint, nint, void>)
            Find(instance, "vkUpdateDescriptorSets"u8);
        CreateFence = (delegate* unmanaged<nint, FlagsInfo*, nint, ulong*, int>)Find(instance, "vkCreateFence"u8);
        DestroyFence = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyFence"u8);
        ResetFences = (delegate* unmanaged<nint, uint, ulong*, int>)Find(instance, "vkResetFences"u8);
        GetFenceStatus = (delegate* unmanaged<nint, ulong, int>)Find(instance, "vkGetFenceStatus"u8);
        WaitForFences = (delegate* unmanaged<nint, uint, ulong*, uint, ulong, int>)Find(instance, "vkWaitForFences"u8);
        CreateSemaphore = (delegate* unmanaged<nint, FlagsInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateSemaphore"u8);
        DestroySemaphore = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroySemaphore"u8);
        CreateCommandPool = (delegate* unmanaged<nint, CommandPoolInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateCommandPool"u8);
        DestroyCommandPool = (delegate* unmanaged<nint, ulong, nint, void>)Find(instance, "vkDestroyCommandPool"u8);
        AllocateCommandBuffers = (delegate* unmanaged<nint, CommandBufferInfo*, nint*, int>)
            Find(instance, "vkAllocateCommandBuffers"u8);
        BeginCommandBuffer = (delegate* unmanaged<nint, CommandBeginInfo*, int>)
            Find(instance, "vkBeginCommandBuffer"u8);
        EndCommandBuffer = (delegate* unmanaged<nint, int>)Find(instance, "vkEndCommandBuffer"u8);
        CmdPipelineBarrier = (delegate* unmanaged<nint, uint, uint, uint, uint, void*, uint, BufferBarrier*, uint,
            ImageBarrier*, void>)
            Find(instance, "vkCmdPipelineBarrier"u8);
        CmdBeginRenderPass = (delegate* unmanaged<nint, RenderPassBeginInfo*, int, void>)
            Find(instance, "vkCmdBeginRenderPass"u8);
        CmdEndRenderPass = (delegate* unmanaged<nint, void>)Find(instance, "vkCmdEndRenderPass"u8);
        CmdSetViewport = (delegate* unmanaged<nint, uint, uint, Viewport*, void>)Find(instance, "vkCmdSetViewport"u8);
        CmdSetScissor = (delegate* unmanaged<nint, uint, uint, Rect*, void>)Find(instance, "vkCmdSetScissor"u8);
        CmdBindPipeline = (delegate* unmanaged<nint, int, ulong, void>)Find(instance, "vkCmdBindPipeline"u8);
        CmdBindDescriptorSets = (delegate* unmanaged<nint, int, ulong, uint, uint, ulong*, uint, uint*, void>)
            Find(instance, "vkCmdBindDescriptorSets"u8);
        CmdDraw = (delegate* unmanaged<nint, uint, uint, uint, uint, void>)Find(instance, "vkCmdDraw"u8);
        CmdCopyBufferToImage = (delegate* unmanaged<nint, ulong, ulong, int, uint, BufferImageCopy*, void>)
            Find(instance, "vkCmdCopyBufferToImage"u8);
        CmdCopyImageToBuffer = (delegate* unmanaged<nint, ulong, int, ulong, uint, BufferImageCopy*, void>)
            Find(instance, "vkCmdCopyImageToBuffer"u8);
        CmdCopyImage = (delegate* unmanaged<nint, ulong, int, ulong, int, uint, ImageCopy*, void>)
            Find(instance, "vkCmdCopyImage"u8);
        CreateWaylandSurface = (delegate* unmanaged<nint, void*, nint, ulong*, int>)
            Find(instance, "vkCreateWaylandSurfaceKHR"u8, needed: false);
        CreateXlibSurface = (delegate* unmanaged<nint, void*, nint, ulong*, int>)
            Find(instance, "vkCreateXlibSurfaceKHR"u8, needed: false);
        CreateXcbSurface = (delegate* unmanaged<nint, void*, nint, ulong*, int>)
            Find(instance, "vkCreateXcbSurfaceKHR"u8, needed: false);
        CreateWin32Surface = (delegate* unmanaged<nint, void*, nint, ulong*, int>)
            Find(instance, "vkCreateWin32SurfaceKHR"u8, needed: false);
        if (OperatingSystem.IsLinux())
        {
            AndroidVulkan.CreateSurface = (delegate* unmanaged<nint, void*, nint, ulong*, int>)
                Find(instance, "vkCreateAndroidSurfaceKHR"u8, needed: false);
        }

        DestroySurface = (delegate* unmanaged<nint, ulong, nint, void>)
            Find(instance, "vkDestroySurfaceKHR"u8, needed: false);
        GetSurfaceSupport = (delegate* unmanaged<nint, uint, ulong, uint*, int>)
            Find(instance, "vkGetPhysicalDeviceSurfaceSupportKHR"u8, needed: false);
        GetSurfaceCapabilities = (delegate* unmanaged<nint, ulong, SurfaceCapabilities*, int>)
            Find(instance, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR"u8, needed: false);
        GetSurfaceFormats = (delegate* unmanaged<nint, ulong, uint*, SurfaceFormat*, int>)
            Find(instance, "vkGetPhysicalDeviceSurfaceFormatsKHR"u8, needed: false);
        GetSurfacePresentModes = (delegate* unmanaged<nint, ulong, uint*, int*, int>)
            Find(instance, "vkGetPhysicalDeviceSurfacePresentModesKHR"u8, needed: false);
        CreateSwapchain = (delegate* unmanaged<nint, SwapchainInfo*, nint, ulong*, int>)
            Find(instance, "vkCreateSwapchainKHR"u8, needed: false);
        DestroySwapchain = (delegate* unmanaged<nint, ulong, nint, void>)
            Find(instance, "vkDestroySwapchainKHR"u8, needed: false);
        GetSwapchainImages = (delegate* unmanaged<nint, ulong, uint*, ulong*, int>)
            Find(instance, "vkGetSwapchainImagesKHR"u8, needed: false);
        AcquireNextImage = (delegate* unmanaged<nint, ulong, ulong, ulong, ulong, uint*, int>)
            Find(instance, "vkAcquireNextImageKHR"u8, needed: false);
        QueuePresent = (delegate* unmanaged<nint, PresentInfo*, int>)
            Find(instance, "vkQueuePresentKHR"u8, needed: false);
    }
}
