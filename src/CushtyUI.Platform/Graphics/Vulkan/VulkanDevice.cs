using System.Runtime.InteropServices;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

/// <summary>A device with its one queue, and the memory it hands out.</summary>
internal sealed unsafe class Gpu
{
    private const int TypeCpu = 4;
    private const uint QueueGraphics = 1;
    private const int MostDevices = 16;
    private const int MostFamilies = 16;

    private static readonly Lock InstanceLock = new();
    private static nint s_instance;

    private const int MostExtensions = 8;

    /// <summary>
    /// The device extensions beyond the swapchain that something the app uses asks for (a web view, for dma-bufs):
    /// writes up to seven names a device on this GPU has, and says how many. Devices made from then on have them.
    /// </summary>
    public static delegate*<nint, byte**, uint> MoreExtensions;

    private static readonly Lock WindowsLock = new();
    private static Gpu? s_windows;

    private readonly List<Programs> _programs = [];
    private PhysicalDeviceMemory _memory;
    private int _users;

    /// <summary>
    /// Held to submit, present or wait, as each window draws on a thread of its own and a queue takes one at a time,
    /// and to take or free memory, which NVIDIA's Linux driver can't have beside them.
    /// </summary>
    public Lock QueueLock { get; } = new();

    public nint Physical { get; private init; }
    public nint Device { get; private init; }
    public nint Queue { get; private init; }
    public uint Family { get; private init; }
    public required string Name { get; init; }
    public bool IsSoftware { get; private init; }
    public uint MaxImageSide { get; private init; }

    /// <summary>Whether shaders can read BC1, BC3 and BC7 textures. Phones' GPUs mostly can't.</summary>
    public bool ReadsBlocks { get; private init; }

    /// <summary>The GPU the windows draw with now, or 0 before the first window's.</summary>
    public static nint WindowsPhysical
    {
        get
        {
            lock (WindowsLock)
            {
                return s_windows?.Physical ?? 0;
            }
        }
    }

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
        ReadOnlySpan<byte> xcb = "VK_KHR_xcb_surface"u8;
        ReadOnlySpan<byte> win32 = "VK_KHR_win32_surface"u8;
        ReadOnlySpan<byte> validation = "VK_LAYER_KHRONOS_validation"u8;
        fixed (byte* surfaceName = surface, waylandName = wayland, xlibName = xlib, xcbName = xcb, win32Name = win32)
        fixed (byte* validationName = validation)
        {
            ExtensionProperties[] known = InstanceExtensions();
            byte** extensions = stackalloc byte*[OperatingSystem.IsLinux() ? 6 : 5];
            uint count = 0;
            Span<nint> wanted = [(nint)surfaceName, (nint)waylandName, (nint)xlibName, (nint)xcbName, (nint)win32Name];
            foreach (nint name in wanted)
            {
                if (Has(known, (byte*)name))
                {
                    extensions[count++] = (byte*)name;
                }
            }

            if (OperatingSystem.IsLinux() && Has(known, AndroidVulkan.SurfaceExtension))
            {
                extensions[count++] = AndroidVulkan.SurfaceExtension;
            }

            bool debug = Environment.GetEnvironmentVariable("CUSHTY_GPU_DEBUG") == "1" && HasLayer(validationName);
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
    /// The device the app's windows share, made by the first of them: one each costs memory, and NVIDIA's Windows
    /// driver (621.24) never closes three of the handles it opens for a device. Give it back when done with it.
    /// </summary>
    public static Gpu TakeForWindow(AdapterUse use, Gpu? started = null)
    {
        lock (WindowsLock)
        {
            Gpu gpu = started ?? (s_windows != null && use != AdapterUse.Software ? s_windows : Make(use));

            // One on the CPU isn't shared, so that a window opened once the GPU is back draws on that.
            if (!gpu.IsSoftware)
            {
                s_windows ??= gpu;
            }

            gpu._users++;
            return gpu;
        }
    }

    /// <summary>
    /// Lets go of a window's device, and of the device itself after the last window's. A lost one is given to no
    /// other window, and the windows still on it each find out for themselves.
    /// </summary>
    public void GiveBack(bool lost)
    {
        lock (WindowsLock)
        {
            _users--;
            if (s_windows == this && (lost || _users == 0))
            {
                s_windows = null;
            }

            if (_users == 0)
            {
                Release();
            }
        }
    }

    /// <summary>
    /// What Vulkan has to draw on, from the devices' types alone: no device is made.
    /// </summary>
    public static AdapterKind Probe()
    {
        try
        {
            nint instance = Instance;
            nint* devices = stackalloc nint[MostDevices];
            uint count = MostDevices;
            Vk.Check(Vk.EnumeratePhysicalDevices(instance, &count, devices), "vkEnumeratePhysicalDevices");
            AdapterKind found = AdapterKind.None;
            PhysicalDeviceProperties properties;
            for (int i = 0; i < count; i++)
            {
                Vk.GetPhysicalDeviceProperties(devices[i], &properties);
                if (properties.ApiVersion < Vk.Version11 || GraphicsFamily(devices[i]) < 0)
                {
                    continue;
                }

                if (properties.DeviceType != TypeCpu)
                {
                    return AdapterKind.Hardware;
                }

                found = AdapterKind.Software;
            }

            return found;
        }
        catch (Exception error) when (error is InvalidOperationException or DllNotFoundException
            or EntryPointNotFoundException)
        {
            return AdapterKind.None;
        }
    }

    /// <summary>
    /// Makes a device on the first GPU the loader lists, which is the one that drives the display: Mesa's
    /// device-select layer puts the compositor's first, and DRI_PRIME's where that is set.
    /// </summary>
    public static Gpu Make(AdapterUse use)
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_TEST_VULKAN_FAILS") == "device")
        {
            throw new InvalidOperationException("CUSHTY_TEST_VULKAN_FAILS=device");
        }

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
        PhysicalDeviceFeatures has;
        Vk.GetPhysicalDeviceFeatures(physical, &has);
        var features = new PhysicalDeviceFeatures { TextureCompressionBc = has.TextureCompressionBc };
        uint family = (uint)GraphicsFamily(physical);
        float priority = 1;
        var queue = new DeviceQueueInfo { Family = family, Count = 1, Priorities = &priority };
        nint device;
        fixed (byte* swapchain = "VK_KHR_swapchain"u8)
        {
            byte** extensions = stackalloc byte*[MostExtensions];
            extensions[0] = swapchain;
            uint count = 1;
            if (MoreExtensions != null)
            {
                count += MoreExtensions(physical, extensions + 1);
            }

            var info = new DeviceInfo
            {
                QueueInfoCount = 1,
                QueueInfos = &queue,
                ExtensionCount = count,
                Extensions = extensions,
                Features = &features,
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
            ReadsBlocks = features.TextureCompressionBc != 0,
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
        int result = TakeMemory(&info, &memory);
        int other = result < 0 ? FindType(needs.TypeBits, least) : type;
        if (other >= 0 && other != type)
        {
            // The small heap that is both the GPU's and the CPU's is full.
            info.MemoryType = (uint)other;
            result = TakeMemory(&info, &memory);
        }

        Vk.Check(result, "vkAllocateMemory");
        return memory;
    }

    // Vulkan lets memory be taken while another window's thread has the queue, but NVIDIA's Linux driver (620.85.02)
    // now and then crashed in vkQueueSubmit or vkQueuePresentKHR with another thread in vkAllocateMemory: 3 of the
    // 1,770 times that three windows opened together, and none of 1,860 with the lock.
    private int TakeMemory(MemoryInfo* info, ulong* memory)
    {
        lock (QueueLock)
        {
            return Vk.AllocateMemory(Device, info, 0, memory);
        }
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
            if (item.Kind is RetiredKind.Memory or RetiredKind.Swapchain)
            {
                lock (QueueLock) // as taking memory does (TakeMemory)
                {
                    destroy(Device, item.Handle, 0);
                }
            }
            else
            {
                destroy(Device, item.Handle, 0);
            }
        }

        retired.Clear();
    }

    /// <summary>The shaders' pipelines for a target of this format, kept with the device as it's reused.</summary>
    public Programs ProgramsFor(int format)
    {
        lock (_programs)
        {
            foreach (Programs made in _programs)
            {
                if (made.Format == format)
                {
                    return made;
                }
            }

            var programs = new Programs(Device, format);
            _programs.Add(programs);
            return programs;
        }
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

    public void WaitIdle()
    {
        lock (QueueLock)
        {
            _ = Vk.DeviceWaitIdle(Device);
        }
    }

    public void Release()
    {
        WaitIdle();
        foreach (Programs programs in _programs)
        {
            programs.Release(Device);
        }

        Vk.DestroyDevice(Device, 0);
    }
}
