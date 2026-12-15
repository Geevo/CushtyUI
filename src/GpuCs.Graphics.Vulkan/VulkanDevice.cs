using System.Runtime.InteropServices;
using GpuCs.Rendering;

namespace GpuCs.Graphics.Vulkan;

/// <summary>A device with its one queue, and the memory it hands out.</summary>
internal sealed unsafe class Gpu
{
    private const int TypeCpu = 4;
    private const uint QueueGraphics = 1;
    private const int MostDevices = 16;
    private const int MostFamilies = 16;

    private static readonly Lock InstanceLock = new();
    private static nint s_instance;

    private PhysicalDeviceMemory _memory;
    private Programs? _programs;

    public nint Physical { get; private init; }
    public nint Device { get; private init; }
    public nint Queue { get; private init; }
    public uint Family { get; private init; }
    public required string Name { get; init; }
    public bool IsSoftware { get; private init; }
    public uint MaxImageSide { get; private init; }

    /// <summary>
    /// The process's one instance, never destroyed: NVIDIA's driver forgets Wayland's functions, which it keeps once
    /// for the process, as any instance goes.
    /// </summary>
    public static nint Instance
    {
        get
        {
            lock (InstanceLock)
            {
                if (s_instance == 0)
                {
                    Vk.LoadLibrary();
                    nint instance = MakeInstance();
                    Vk.LoadInstance(instance);
                    s_instance = instance;
                }

                return s_instance;
            }
        }
    }

    private static nint MakeInstance()
    {
        uint version = 0;
        if (Vk.EnumerateInstanceVersion != null)
        {
            _ = Vk.EnumerateInstanceVersion(&version);
        }

        if (version < Vk.Version11)
        {
            throw new InvalidOperationException("The Vulkan loader is older than 1.1.");
        }

        ReadOnlySpan<byte> surface = "VK_KHR_surface"u8;
        ReadOnlySpan<byte> wayland = "VK_KHR_wayland_surface"u8;
        ReadOnlySpan<byte> xlib = "VK_KHR_xlib_surface"u8;
        ReadOnlySpan<byte> win32 = "VK_KHR_win32_surface"u8;
        ReadOnlySpan<byte> validation = "VK_LAYER_KHRONOS_validation"u8;
        fixed (byte* surfaceName = surface, waylandName = wayland, xlibName = xlib, win32Name = win32)
        fixed (byte* validationName = validation)
        {
            ExtensionProperties[] known = InstanceExtensions();
            byte** extensions = stackalloc byte*[4];
            uint count = 0;
            Span<nint> wanted = [(nint)surfaceName, (nint)waylandName, (nint)xlibName, (nint)win32Name];
            foreach (nint name in wanted)
            {
                if (Has(known, (byte*)name))
                {
                    extensions[count++] = (byte*)name;
                }
            }

            bool debug = Environment.GetEnvironmentVariable("GPUCS_GPU_DEBUG") == "1" && HasLayer(validationName);
            var application = new ApplicationInfo { ApiVersion = Vk.Version11 };
            var info = new InstanceInfo
            {
                Application = &application,
                LayerCount = debug ? 1u : 0,
                Layers = &validationName,
                ExtensionCount = count,
                Extensions = extensions,
            };
            nint instance;
            Vk.Check(Vk.CreateInstance(&info, 0, &instance), "vkCreateInstance");
            return instance;
        }
    }

    private static ExtensionProperties[] InstanceExtensions()
    {
        uint count = 0;
        Vk.Check(Vk.EnumerateInstanceExtensions(null, &count, null), "vkEnumerateInstanceExtensionProperties");
        var known = new ExtensionProperties[count];
        fixed (ExtensionProperties* items = known)
        {
            Vk.Check(Vk.EnumerateInstanceExtensions(null, &count, items), "vkEnumerateInstanceExtensionProperties");
        }

        return known;
    }

    private static bool Has(ExtensionProperties[] known, byte* name)
    {
        ReadOnlySpan<byte> wanted = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        fixed (ExtensionProperties* items = known)
        {
            for (int i = 0; i < known.Length; i++)
            {
                if (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name).SequenceEqual(wanted))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasLayer(byte* name)
    {
        uint count = 0;
        _ = Vk.EnumerateInstanceLayers(&count, null);
        var known = new LayerProperties[count];
        ReadOnlySpan<byte> wanted = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        fixed (LayerProperties* items = known)
        {
            _ = Vk.EnumerateInstanceLayers(&count, items);
            for (int i = 0; i < count; i++)
            {
                if (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name).SequenceEqual(wanted))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Makes a device on the first GPU the loader lists, which is the one that drives the display: Mesa's
    /// device-select layer puts the compositor's first, and DRI_PRIME's where that is set.
    /// </summary>
    public static Gpu Make(AdapterUse use)
    {
        nint instance = Instance;
        nint* devices = stackalloc nint[MostDevices];
        uint count = MostDevices;
        Vk.Check(Vk.EnumeratePhysicalDevices(instance, &count, devices), "vkEnumeratePhysicalDevices");
        nint gpu = 0;
        nint cpu = 0;
        PhysicalDeviceProperties properties;
        for (int i = 0; i < count; i++)
        {
            Vk.GetPhysicalDeviceProperties(devices[i], &properties);
            if (properties.ApiVersion < Vk.Version11 || GraphicsFamily(devices[i]) < 0)
            {
                continue;
            }

            if (properties.DeviceType == TypeCpu)
            {
                cpu = cpu == 0 ? devices[i] : cpu;
            }
            else
            {
                gpu = gpu == 0 ? devices[i] : gpu;
            }
        }

        nint chosen = use switch
        {
            AdapterUse.GpuOnly => gpu,
            AdapterUse.Software => cpu != 0 ? cpu : gpu,
            _ => gpu != 0 ? gpu : cpu,
        };
        if (chosen == 0)
        {
            throw new InvalidOperationException("No GPU with Vulkan 1.1 or later.");
        }

        return MakeOn(chosen);
    }

    private static int GraphicsFamily(nint physical)
    {
        QueueFamily* families = stackalloc QueueFamily[MostFamilies];
        uint count = MostFamilies;
        Vk.GetQueueFamilies(physical, &count, families);
        for (int family = 0; family < count; family++)
        {
            if ((families[family].Flags & QueueGraphics) != 0)
            {
                return family;
            }
        }

        return -1;
    }

    private static Gpu MakeOn(nint physical)
    {
        PhysicalDeviceProperties properties;
        Vk.GetPhysicalDeviceProperties(physical, &properties);
        uint family = (uint)GraphicsFamily(physical);
        float priority = 1;
        var queue = new DeviceQueueInfo { Family = family, Count = 1, Priorities = &priority };
        nint device;
        fixed (byte* swapchain = "VK_KHR_swapchain"u8)
        {
            byte* extension = swapchain;
            var info = new DeviceInfo
            {
                QueueInfoCount = 1,
                QueueInfos = &queue,
                ExtensionCount = 1,
                Extensions = &extension,
            };
            Vk.Check(Vk.CreateDevice(physical, &info, 0, &device), "vkCreateDevice");
        }

        nint deviceQueue;
        Vk.GetDeviceQueue(device, family, 0, &deviceQueue);
        PhysicalDeviceMemory memory;
        Vk.GetPhysicalDeviceMemory(physical, &memory);
        return new Gpu
        {
            Physical = physical,
            Device = device,
            Queue = deviceQueue,
            Family = family,
            Name = Marshal.PtrToStringUTF8((nint)properties.Name) ?? "unknown",
            IsSoftware = properties.DeviceType == TypeCpu,
            MaxImageSide = properties.MaxImageSide,
            _memory = memory,
        };
    }

    /// <summary>
    /// Memory of its own for one buffer or image, of the first kind asked for that there is. The renderer keeps about
    /// a dozen, so sharing blocks between them would hold more than it saves.
    /// </summary>
    public ulong Allocate(in MemoryRequirements needs, uint best, uint least)
    {
        int type = FindType(needs.TypeBits, best);
        if (type < 0)
        {
            type = FindType(needs.TypeBits, least);
        }

        if (type < 0)
        {
            throw new InvalidOperationException("No Vulkan memory of the kind needed.");
        }

        ulong memory;
        var info = new MemoryInfo { Size = needs.Size, MemoryType = (uint)type };
        int result = Vk.AllocateMemory(Device, &info, 0, &memory);
        int other = result < 0 ? FindType(needs.TypeBits, least) : type;
        if (other >= 0 && other != type)
        {
            // The small heap that is both the GPU's and the CPU's is full.
            info.MemoryType = (uint)other;
            result = Vk.AllocateMemory(Device, &info, 0, &memory);
        }

        Vk.Check(result, "vkAllocateMemory");
        return memory;
    }

    private int FindType(uint allowed, uint wanted)
    {
        for (int type = 0; type < _memory.TypeCount; type++)
        {
            if ((allowed & (1u << type)) != 0 && (_memory.Types[type * 2] & wanted) == wanted)
            {
                return type;
            }
        }

        return -1;
    }

    /// <summary>A buffer the CPU writes or reads straight, mapped for as long as it's kept.</summary>
    public HostBuffer MakeHostBuffer(ulong size, uint usage, uint best)
    {
        const uint Least = Vk.MemoryHostVisible | Vk.MemoryHostCoherent;
        HostBuffer made = default;
        var info = new BufferInfo { Size = size, Usage = usage };
        Vk.Check(Vk.CreateBuffer(Device, &info, 0, &made.Buffer), "vkCreateBuffer");
        MemoryRequirements needs;
        Vk.GetBufferMemoryRequirements(Device, made.Buffer, &needs);
        made.Memory = Allocate(needs, best | Least, Least);
        made.Size = size;
        Vk.Check(Vk.BindBufferMemory(Device, made.Buffer, made.Memory, 0), "vkBindBufferMemory");
        void* data;
        Vk.Check(Vk.MapMemory(Device, made.Memory, 0, ulong.MaxValue, 0, &data), "vkMapMemory");
        made.Data = (byte*)data;
        return made;
    }

    public void Destroy(List<Retired> retired)
    {
        foreach (Retired item in retired)
        {
            delegate* unmanaged<nint, ulong, nint, void> destroy = item.Kind switch
            {
                RetiredKind.Framebuffer => Vk.DestroyFramebuffer,
                RetiredKind.View => Vk.DestroyImageView,
                RetiredKind.Image => Vk.DestroyImage,
                RetiredKind.Buffer => Vk.DestroyBuffer,
                RetiredKind.Memory => Vk.FreeMemory,
                RetiredKind.Semaphore => Vk.DestroySemaphore,
                _ => Vk.DestroySwapchain,
            };
            destroy(Device, item.Handle, 0);
        }

        retired.Clear();
    }

    /// <summary>The shaders' pipelines for a target of this format, kept with the device as it's reused.</summary>
    public Programs ProgramsFor(int format)
    {
        if (_programs == null || _programs.Format != format)
        {
            _programs?.Release(Device);
            _programs = new Programs(Device, format);
        }

        return _programs;
    }

    public ulong MakeFence() => MakeFlagged(FlagsInfo.Fence);

    public ulong MakeSemaphore() => MakeFlagged(FlagsInfo.Semaphore);

    private ulong MakeFlagged(int type)
    {
        var info = new FlagsInfo { Type = type };
        ulong made;
        Vk.Check(
            type == FlagsInfo.Fence
                ? Vk.CreateFence(Device, &info, 0, &made)
                : Vk.CreateSemaphore(Device, &info, 0, &made),
            "Making a fence or semaphore");
        return made;
    }

    public void Release()
    {
        _ = Vk.DeviceWaitIdle(Device);
        _programs?.Release(Device);
        Vk.DestroyDevice(Device, 0);
    }
}
