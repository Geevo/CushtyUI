using CushtyUI.Graphics.D3D11;
using CushtyUI.Graphics.Gles;
using CushtyUI.Graphics.Metal;
using CushtyUI.Graphics.SdlGpu;
using CushtyUI.Graphics.Vulkan;
using CushtyUI.Platform;
using CushtyUI.Rendering;

namespace CushtyUI.Hosting;

/// <summary>
/// Makes the renderer an app draws with. One named, in the options or by <c>CUSHTY_RENDERER</c>, is the one it gets or
/// an error; the default, D3D11 on Windows and Metal on macOS, gives way to the fallback where it can't start: SDL_GPU
/// in SDL's windows and Vulkan in CushtyUI's own (SDL_GPU draws only into SDL's). On Linux, in CushtyUI's own windows
/// and headless, a GPU comes before the CPU whichever API reaches it: Vulkan on a GPU, then OpenGL ES on one, then
/// Vulkan on the CPU (lavapipe), then OpenGL ES on it (llvmpipe), and the other API where the one picked can't start.
/// On a Mac, in CushtyUI's own windows and headless, Metal alone draws.
/// </summary>
internal static class RendererFactory
{
    // Set once the default failed, so the app's next window doesn't try it again.
    private static volatile bool s_defaultFailed;

    // SDL_GPU draws into SDL's windows only: with CushtyUI's own windows Vulkan stands in for it, and SDL_GPU is left
    // out of an executable published with them.
    private static RendererBackend SdlStandIn => OwnWindows ? RendererBackend.Vulkan : TestBackend.SdlGpu;

    // Set once on Linux, where both APIs draw, from what each has to draw on (LinuxOrder).
    private static Task<RendererBackend>? s_linuxDefault;
    private static readonly Lock LinuxDefaultLock = new();

    // The device StartDevice began making, on a thread of its own.
    private static Task? s_deviceStarting;

    // On Linux, in CushtyUI's own windows and headless unless SDL's were asked for, Vulkan and OpenGL ES both draw:
    // OpenGL ES where a virtual machine, an older GPU or a remote session has no Vulkan on a GPU.
    private static bool BothOnLinux => OperatingSystem.IsLinux() && (OwnWindows || OwnAskedOnLinux);

    // What draws where the default can't start: on Linux the other of the two APIs.
    private static RendererBackend Fallback
    {
        get
        {
            if (!BothOnLinux)
            {
                return SdlStandIn;
            }

            return Default == RendererBackend.Gles ? RendererBackend.Vulkan : RendererBackend.Gles;
        }
    }

    private static bool OwnAskedOnLinux =>
        DesktopPlatform.OwnOnLinux(Environment.GetEnvironmentVariable("CUSHTY_PLATFORM"), !DesktopPlatform.SdlLinked)
        != (false, false);

    private static bool OwnWindows =>
        !DesktopPlatform.SdlLinked || DesktopPlatform.UsesWin32 || DesktopPlatform.UsesWayland
        || DesktopPlatform.UsesX11 || DesktopPlatform.UsesCocoa || DesktopPlatform.UsesAndroid;

    // The renderer an app gets when it names none: its OS's own API, where it has one CushtyUI draws with.
    private static RendererBackend Default
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return RendererBackend.D3D11;
            }

            if (OperatingSystem.IsMacOS())
            {
                return RendererBackend.Metal;
            }

            if (BothOnLinux)
            {
                return StartLinuxDefault().GetAwaiter().GetResult();
            }

            return OperatingSystem.IsLinux() ? RendererBackend.Vulkan : TestBackend.SdlGpu;
        }
    }

    // Asks each API what it has to draw on, on a thread of its own, and starts Vulkan's device if Vulkan is picked.
    private static Task<RendererBackend> StartLinuxDefault()
    {
        lock (LinuxDefaultLock)
        {
            return s_linuxDefault ??= Task.Run(() =>
            {
                RendererBackend picked = LinuxOrder(VulkanRenderer.Probe(), GlesRenderer.Probe);
                if (picked == RendererBackend.Vulkan)
                {
                    Volatile.Write(ref s_deviceStarting, VulkanRenderer.StartDevice());
                }

                return picked;
            });
        }
    }

    /// <summary>
    /// Which API draws on Linux: a GPU before the CPU whichever reaches it, and Vulkan before OpenGL ES on the same.
    /// OpenGL ES is asked (its probe makes a context) only where Vulkan has no GPU.
    /// </summary>
    internal static RendererBackend LinuxOrder(AdapterKind vulkan, Func<AdapterKind> gles)
    {
        if (vulkan == AdapterKind.Hardware)
        {
            return RendererBackend.Vulkan;
        }

        AdapterKind other = gles();
        if (other == AdapterKind.Hardware)
        {
            return RendererBackend.Gles;
        }

        if (vulkan == AdapterKind.Software || other == AdapterKind.None)
        {
            return RendererBackend.Vulkan;
        }

        return RendererBackend.Gles;
    }

    private static RendererBackend Choose(RendererBackend requested, out bool isDefault)
    {
        isDefault = false;
        if (DesktopPlatform.UsesCocoa)
        {
            // Metal alone draws into CushtyUI's own windows on a Mac, whatever is asked for.
            return RendererBackend.Metal;
        }

        if (requested == RendererBackend.Auto)
        {
            switch (Environment.GetEnvironmentVariable("CUSHTY_RENDERER"))
            {
                case "d3d11":
                    requested = RendererBackend.D3D11;
                    break;
                case "vulkan":
                    requested = RendererBackend.Vulkan;
                    break;
                case "gles" or "opengles":
                    requested = RendererBackend.Gles;
                    break;
                case "metal":
                    requested = RendererBackend.Metal;
                    break;
                case "sdl" or "sdlgpu":
                    return SdlStandIn;
                default:
                    isDefault = Default != Fallback && !s_defaultFailed;
                    return isDefault ? Default : Fallback;
            }
        }

        bool isHere = requested switch
        {
            RendererBackend.D3D11 => OperatingSystem.IsWindows(),
            RendererBackend.Vulkan => OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
            RendererBackend.Gles => OperatingSystem.IsLinux(),
            RendererBackend.Metal => OperatingSystem.IsMacOS(),
            _ => true,
        };
        if (requested == TestBackend.SdlGpu)
        {
            return SdlStandIn;
        }

        return isHere ? requested : SdlStandIn;
    }

    /// <summary>Whether windows asking for <paramref name="requested"/> are drawn with Vulkan.</summary>
    public static bool DrawsWithVulkan(RendererBackend requested) =>
        Choose(requested, out _) == RendererBackend.Vulkan;

    public static void StartDevice(RendererBackend requested)
    {
        bool linuxDefault = BothOnLinux && requested == RendererBackend.Auto
            && Environment.GetEnvironmentVariable("CUSHTY_RENDERER") is null or "";
        if (linuxDefault)
        {
            _ = StartLinuxDefault();
            return;
        }

        Task? starting = Choose(requested, out _) switch
        {
            RendererBackend.D3D11 => D3D11Renderer.StartDevice(),
            RendererBackend.Vulkan => VulkanRenderer.StartDevice(),
            RendererBackend.Metal when OperatingSystem.IsMacOS() => MetalRenderer.StartDevice(),
            TestBackend.SdlGpu when !DesktopPlatform.OwnOnly && !OwnWindows => SdlGpuRenderer.StartDevice(),
            _ => null,
        };
        Volatile.Write(ref s_deviceStarting, starting);
    }

    /// <summary>
    /// Waits for the device <see cref="StartDevice"/> began, made or failed, for an app that leaves before its first
    /// window takes it: one leaving while NVIDIA's Linux driver was still making it crashed as the process exited.
    /// </summary>
    public static void FinishStartingDevice()
    {
        try
        {
            s_linuxDefault?.Wait();
            Volatile.Read(ref s_deviceStarting)?.Wait();
        }
        catch (AggregateException)
        {
            // A device that couldn't be made is the window's to report, and this app has none.
        }
    }

    public static IRenderer CreateWindowed(
        RendererBackend requested, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
    {
        RendererBackend backend = Choose(requested, out bool isDefault);
        try
        {
            try
            {
                return MakeWindowed(backend, surface, pixelWidth, pixelHeight, pacing);
            }
            catch (Exception error) when (isDefault)
            {
                GiveUpOnDefault(error);
                return MakeWindowed(Fallback, surface, pixelWidth, pixelHeight, pacing);
            }
        }
        catch (Exception error) when (OwnWindows && error is not RendererUnavailableException)
        {
            // Nothing else draws into CushtyUI's own windows: say what to install rather than crash.
            string reason = error.Message.Split('\n')[0];
            bool bothTried = isDefault && BothOnLinux;
            throw new RendererUnavailableException(
                CannotDraw(reason, OperatingSystem.IsLinux(), bothTried), error);
        }
    }

    /// <summary>
    /// What an app says when no renderer can draw into its window: why, and what to install. On Linux, both
    /// APIs named when OpenGL ES was tried after Vulkan (<paramref name="glesTried"/>).
    /// </summary>
    internal static string CannotDraw(string reason, bool linux, bool glesTried = false)
    {
        if (OperatingSystem.IsMacOS() && !linux)
        {
            return CannotDrawOnAMac(reason);
        }

        if (!linux)
        {
            return $"CushtyUI couldn't start Direct3D 11 or Vulkan to draw its window ({reason}). Install or update "
                + "the graphics driver for this PC's GPU.";
        }

        string tried = glesTried ? "Vulkan or OpenGL ES" : "Vulkan";
        return $"CushtyUI couldn't start {tried} to draw its window ({reason}). Install a Vulkan driver: "
            + "mesa-vulkan-drivers on Debian, Ubuntu and Fedora (vulkan-intel or vulkan-radeon on Arch), or your "
            + "GPU vendor's. With no GPU, Mesa's lavapipe draws on the CPU (in mesa-vulkan-drivers; vulkan-swrast "
            + "on Arch).";
    }

    /// <summary>What a Mac app says when Metal can't draw into its window: why, and what it needs.</summary>
    internal static string CannotDrawOnAMac(string reason) =>
        $"CushtyUI couldn't start Metal to draw its window ({reason}). Update macOS, or run the app on a Mac whose GPU "
        + "draws with Metal.";

    private static IRenderer MakeWindowed(
        RendererBackend backend, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
    {
        if (backend == RendererBackend.D3D11)
        {
            return new D3D11Renderer(surface, pixelWidth, pixelHeight, pacing);
        }

        if (OperatingSystem.IsLinux() && backend == RendererBackend.Gles)
        {
            return new GlesRenderer(surface, pixelWidth, pixelHeight, pacing);
        }

        if (OperatingSystem.IsMacOS() && backend == RendererBackend.Metal)
        {
            return new MetalRenderer(surface, pixelWidth, pixelHeight, pacing);
        }

        if (backend == RendererBackend.Vulkan || OwnWindows)
        {
            return new VulkanRenderer(surface, pixelWidth, pixelHeight, pacing);
        }

        if (DesktopPlatform.OwnOnly)
        {
            throw DesktopPlatform.NoSdl();
        }

        return new SdlGpuRenderer(surface, pixelWidth, pixelHeight, pacing);
    }

    public static IRenderer CreateOffscreen(RendererBackend requested, int pixelWidth, int pixelHeight)
    {
        RendererBackend backend = Choose(requested, out bool isDefault);
        try
        {
            return MakeOffscreen(backend, pixelWidth, pixelHeight);
        }
        catch (Exception error) when (isDefault)
        {
            GiveUpOnDefault(error);
            return MakeOffscreen(Fallback, pixelWidth, pixelHeight);
        }
    }

    /// <summary>
    /// Lets go of the devices kept to draw the next picture off screen sooner. That one then makes its own.
    /// </summary>
    public static void ReleaseSpareDevices(RendererBackend requested)
    {
        switch (Choose(requested, out _))
        {
            case RendererBackend.D3D11:
                D3D11Renderer.ReleaseSpareDevices();
                break;
            case RendererBackend.Vulkan:
                VulkanRenderer.ReleaseSpareDevices();
                break;
        }
    }

    private static IRenderer MakeOffscreen(RendererBackend backend, int pixelWidth, int pixelHeight)
    {
        if (backend == RendererBackend.D3D11)
        {
            return D3D11Renderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        if (OperatingSystem.IsLinux() && backend == RendererBackend.Gles)
        {
            return GlesRenderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        if (OperatingSystem.IsMacOS() && backend == RendererBackend.Metal)
        {
            return MetalRenderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        if (backend == RendererBackend.Vulkan || OwnWindows)
        {
            return VulkanRenderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        if (DesktopPlatform.OwnOnly)
        {
            throw DesktopPlatform.NoSdl();
        }

        return SdlGpuRenderer.CreateOffscreen(pixelWidth, pixelHeight);
    }

    private static void GiveUpOnDefault(Exception error)
    {
        s_defaultFailed = true;
        string reason = error.Message.Split('\n')[0];
        string instead = Fallback switch
        {
            RendererBackend.Vulkan => "Vulkan",
            RendererBackend.Gles => "OpenGL ES",
            _ => "SDL_GPU",
        };
        string tried = Default switch
        {
            RendererBackend.D3D11 => "D3D11",
            RendererBackend.Gles => "OpenGL ES",
            RendererBackend.Metal => "Metal",
            _ => "Vulkan",
        };
        Console.Error.WriteLine($"[cushtyui] {tried} can't start ({reason}); drawing with {instead} instead");
    }
}

/// <summary>
/// No renderer could draw into the app's window (no driver for its GPU API): the message says what to install.
/// </summary>
public sealed class RendererUnavailableException(string message, Exception inner)
    : InvalidOperationException(message, inner);
