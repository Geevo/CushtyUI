using CushtyUI.Platform;
using CushtyUI.Rendering;

namespace CushtyUI.Graphics.Vulkan;

// The window's surface and swapchain, and starting and presenting a frame.
internal sealed unsafe partial class VulkanRenderer
{
    private const uint LeastImages = 3;
    private const int MostImages = 8;
    private const int MostFormats = 64;
    private const ulong AcquireNanoseconds = 1_000_000_000;

    private ulong _surface;
    private ulong _swapchain;
    private int _presentMode = Vk.PresentFifo;
    private Texture[] _images = [];
    private ulong[] _imagesDrawn = []; // a semaphore an image: a present may wait on one after its frame is done
    private uint _imageIndex;
    private bool _imageTaken; // acquired, and not presented yet

    private void CreateSurface()
    {
        Gpu gpu = _gpu!;
        delegate* unmanaged<nint, void*, nint, ulong*, int> create = null;
        int type = 0;
        switch (_native.Kind)
        {
            case NativeSurfaceKind.Wayland:
                create = Vk.CreateWaylandSurface;
                type = SurfaceInfo.Wayland;
                break;
            case NativeSurfaceKind.Xlib:
                create = Vk.CreateXlibSurface;
                type = SurfaceInfo.Xlib;
                break;
            case NativeSurfaceKind.Xcb:
                create = Vk.CreateXcbSurface;
                type = SurfaceInfo.Xcb;
                break;
            case NativeSurfaceKind.Win32:
                create = Vk.CreateWin32Surface;
                type = SurfaceInfo.Win32;
                break;
        }

        // Android's surface info has the window where the others have their display.
        nint first = _native.Display;
        if (OperatingSystem.IsLinux() && _native.Kind == NativeSurfaceKind.Android)
        {
            create = AndroidVulkan.CreateSurface;
            type = AndroidVulkan.SurfaceInfoType;
            first = _native.Window;
        }

        if (create == null)
        {
            throw new InvalidOperationException($"Vulkan can't draw to a {_native.Kind} window here.");
        }

        var info = new SurfaceInfo { Type = type, Display = first, Window = _native.Window };
        ulong surface;
        Vk.Check(create(Gpu.Instance, &info, 0, &surface), "Making the window's surface");
        _surface = surface;
        uint shows = 0;
        Vk.Check(
            Vk.GetSurfaceSupport(gpu.Physical, gpu.Family, _surface, &shows), "vkGetPhysicalDeviceSurfaceSupportKHR");
        if (shows == 0)
        {
            throw new InvalidOperationException($"{gpu.Name} can't show a window on this display.");
        }

        // An X11 window is transparent only in a 32-bit visual, which the surface then says it can blend.
        CanBeTransparent = _native.Kind is NativeSurfaceKind.Wayland or NativeSurfaceKind.Xcb
            && (Capabilities().CompositeAlpha & Vk.CompositePreMultiplied) != 0;
        _format = PickFormat();
        _presentMode = PickPresentMode();
    }

    private SurfaceCapabilities Capabilities()
    {
        SurfaceCapabilities capabilities;
        Vk.Check(
            Vk.GetSurfaceCapabilities(_gpu!.Physical, _surface, &capabilities),
            "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        return capabilities;
    }

    private int PickFormat()
    {
        SurfaceFormat* formats = stackalloc SurfaceFormat[MostFormats];
        uint count = MostFormats;
        Vk.Check(
            Vk.GetSurfaceFormats(_gpu!.Physical, _surface, &count, formats), "vkGetPhysicalDeviceSurfaceFormatsKHR");
        bool hasRgba = false;
        for (int i = 0; i < count; i++)
        {
            if (formats[i].ColorSpace != 0) // sRGB's, the one every surface has
            {
                continue;
            }

            if (formats[i].Format == Vk.FormatBgra8)
            {
                return Vk.FormatBgra8;
            }

            hasRgba |= formats[i].Format == Vk.FormatRgba8;
        }

        return hasRgba
            ? Vk.FormatRgba8
            : throw new InvalidOperationException("The window's surface takes no 8-bit format.");
    }

    private int PickPresentMode()
    {
        // While the display is off, NVIDIA's driver for Windows (621.24) takes mailbox and immediate presents, each a
        // success, and shows none of them, FIFO's alone reaching DWM: an app that drew then and went idle could be
        // left black. With the display on all three show, and FIFO is no later as frames are paced.
        if (_native.Kind == NativeSurfaceKind.Win32)
        {
            return Vk.PresentFifo;
        }

        int wanted = _pacing switch
        {
            PresentPacing.Mailbox => Vk.PresentMailbox,
            PresentPacing.Immediate => Vk.PresentImmediate,
            _ => Vk.PresentFifo,
        };
        const int MostModes = 16;
        int* modes = stackalloc int[MostModes];
        uint count = MostModes;
        Vk.Check(
            Vk.GetSurfacePresentModes(_gpu!.Physical, _surface, &count, modes),
            "vkGetPhysicalDeviceSurfacePresentModesKHR");
        return new ReadOnlySpan<int>(modes, (int)count).Contains(wanted) ? wanted : Vk.PresentFifo;
    }

    // ---- Size --------------------------------------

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
        if (!_inFrame)
        {
            _width = width;
            _height = height;
        }

        _needsReconfigure = true;
    }

    private void ConfigureTarget()
    {
        _needsReconfigure = false;
        _width = _wantWidth;
        _height = _wantHeight;
        if (_width == 0 || _height == 0)
        {
            return;
        }

        if (IsOffscreen)
        {
            MakeTexture(ref _targetTexture, _width, _height, 1, _format, target: true);
            return;
        }

        SurfaceCapabilities capabilities = Capabilities();
        if (capabilities.Width != SurfaceCapabilities.Any)
        {
            // The window's own size, which may be ahead of the size it was last said to be.
            _width = _wantWidth = capabilities.Width;
            _height = _wantHeight = capabilities.Height;
        }

        if (_width > 0 && _height > 0)
        {
            CreateSwapchain(capabilities);
        }
    }

    private void CreateSwapchain(in SurfaceCapabilities capabilities)
    {
        uint images = Math.Max(LeastImages, capabilities.MinImages);
        if (capabilities.MaxImages > 0)
        {
            images = Math.Min(images, capabilities.MaxImages);
        }

        uint alpha = Vk.CompositeOpaque;
        if (Transparent && CanBeTransparent)
        {
            alpha = Vk.CompositePreMultiplied;
        }
        else if ((capabilities.CompositeAlpha & Vk.CompositeOpaque) == 0)
        {
            alpha = Vk.CompositeInherit;
        }

        var info = new SwapchainInfo
        {
            Surface = _surface,
            MinImages = images,
            Format = _format,
            Width = _width,
            Height = _height,
            Usage = Vk.ImageTarget | Vk.ImageCopyTarget,
            Transform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = _presentMode,
            Old = _swapchain,
        };
        ulong made;
        int result;
        lock (_gpu!.QueueLock) // its images are memory taken (Gpu.TakeMemory)
        {
            result = Vk.CreateSwapchain(_gpu.Device, &info, 0, &made);
        }

        RetireSwapchain();
        if (result < 0)
        {
            _lossReason ??= $"vkCreateSwapchainKHR failed: VkResult {result}";
            return;
        }

        _swapchain = made;
        ulong* handles = stackalloc ulong[MostImages];
        uint count = MostImages;
        Vk.Check(Vk.GetSwapchainImages(_gpu.Device, made, &count, handles), "vkGetSwapchainImagesKHR");
        if (_images.Length != count)
        {
            _images = new Texture[count];
            _imagesDrawn = new ulong[count];
            for (int i = 0; i < count; i++)
            {
                _images[i] = new Texture { Views = new ulong[1], Framebuffers = new ulong[1], Layouts = new int[1] };
            }
        }

        for (int i = 0; i < count; i++)
        {
            Texture image = _images[i];
            image.Image = handles[i];
            image.Width = _width;
            image.Height = _height;
            MakeTargetView(image, 0, _format);
            _imagesDrawn[i] = _gpu.MakeSemaphore();
        }
    }

    // The old one goes once the frames on their way to it are done.
    private void RetireSwapchain()
    {
        if (_imageTaken)
        {
            // Its semaphore is left signalled with nothing to wait on it.
            FrameSlot slot = _slots[_slotCursor];
            Retire(RetiredKind.Semaphore, slot.ImageReady);
            slot.ImageReady = _gpu!.MakeSemaphore();
            _imageTaken = false;
        }

        for (int i = 0; i < _images.Length; i++)
        {
            Retire(_images[i]);
            Retire(RetiredKind.Semaphore, _imagesDrawn[i]);
            _imagesDrawn[i] = 0;
        }

        Retire(RetiredKind.Swapchain, _swapchain);
        _swapchain = 0;
    }

    // ---- Starting and ending a frame ---------------

    public FrameStatus BeginFrame()
    {
        if (_holes is { Renew: true } holes)
        {
            holes.RenewDevice();
        }

        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        Record();
        FrameStatus status = IsOffscreen ? TakeTarget() : AcquireImage();
        if (_lossReason != null)
        {
            return FrameStatus.DeviceLost;
        }

        _inFrame = status == FrameStatus.Presented;
        return status;
    }

    private FrameStatus TakeTarget()
    {
        if (_needsReconfigure)
        {
            ConfigureTarget();
        }

        return _width == 0 || _height == 0 ? FrameStatus.Skipped : FrameStatus.Presented;
    }

    private FrameStatus AcquireImage()
    {
        const int Attempts = 3; // a window can change size again while its swapchain is made
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            if (_needsReconfigure || _swapchain == 0)
            {
                ConfigureTarget();
            }

            if (_lossReason != null || _swapchain == 0 || _width == 0 || _height == 0)
            {
                return FrameStatus.Skipped;
            }

            if (_imageTaken)
            {
                return FrameStatus.Presented;
            }

            uint index;
            int result = Vk.AcquireNextImage(
                _gpu!.Device, _swapchain, AcquireNanoseconds, _slots[_slotCursor].ImageReady, 0, &index);
            switch (result)
            {
                // Suboptimal is still shown right, and Resize says when the size changed: making another swapchain
                // for it would do so each frame where the new one is suboptimal too.
                case Vk.Success or Vk.Suboptimal:
                    _imageIndex = index;
                    _imageTaken = true;
                    _images[index].Layouts[0] = Vk.LayoutUndefined;
                    return FrameStatus.Presented;

                case Vk.OutOfDate:
                    _needsReconfigure = true;
                    break;

                // A hidden window's images may not come back until it's shown.
                case Vk.Timeout or Vk.NotReady:
                    return FrameStatus.Skipped;

                default:
                    _lossReason = $"vkAcquireNextImageKHR failed: VkResult {result}";
                    return FrameStatus.DeviceLost;
            }
        }

        return FrameStatus.Skipped;
    }

    private void CopySceneToWindow(Texture window)
    {
        LayOut(_sceneTexture!, Vk.LayoutCopySource);
        LayOut(window, Vk.LayoutCopyTarget);
        var copy = new ImageCopy { Width = _width, Height = _height };
        Vk.CmdCopyImage(
            Commands, _sceneTexture!.Image, Vk.LayoutCopySource, window.Image, Vk.LayoutCopyTarget, 1, &copy);
    }

    private void Present()
    {
        _imageTaken = false;
        if (_lossReason != null)
        {
            return;
        }

        ulong drawn = _imagesDrawn[_imageIndex];
        ulong swapchain = _swapchain;
        uint index = _imageIndex;
        var info = new PresentInfo
        {
            WaitCount = 1,
            Waits = &drawn,
            SwapchainCount = 1,
            Swapchains = &swapchain,
            Images = &index,
        };
        int result;
        lock (_gpu!.QueueLock)
        {
            result = Vk.QueuePresent(_gpu.Queue, &info);
        }

        if (result == Vk.OutOfDate)
        {
            _needsReconfigure = true;
        }
        else if (result < 0)
        {
            _lossReason = $"vkQueuePresentKHR failed: VkResult {result}";
        }
    }
}
