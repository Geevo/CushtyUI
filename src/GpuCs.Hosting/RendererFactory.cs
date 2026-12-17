using GpuCs.Graphics.D3D11;
using GpuCs.Graphics.SdlGpu;
using GpuCs.Graphics.Vulkan;
using GpuCs.Platform;
using GpuCs.Rendering;

namespace GpuCs.Hosting;

/// <summary>
/// Makes the renderer an app draws with. One named, in the options or by <c>GPUCS_RENDERER</c>, is the one it gets or
/// an error; the default, D3D11 on Windows, gives way to SDL_GPU where it can't start.
/// </summary>
internal static class RendererFactory
{
    // Set once D3D11 failed as the default, so the app's next window doesn't try it again.
    private static volatile bool s_defaultFailed;

    // SDL_GPU draws into SDL's windows only: with gpu-cs's own windows Vulkan stands in for it, and SDL_GPU is left
    // out of an executable published with them.
    private static RendererBackend Fallback =>
        DesktopPlatform.UsesWin32 ? RendererBackend.Vulkan : RendererBackend.SdlGpu;

    private static RendererBackend Choose(RendererBackend requested, out bool isDefault)
    {
        isDefault = false;
        if (requested == RendererBackend.Auto)
        {
            switch (Environment.GetEnvironmentVariable("GPUCS_RENDERER"))
            {
                case "d3d11":
                    requested = RendererBackend.D3D11;
                    break;
                case "vulkan":
                    requested = RendererBackend.Vulkan;
                    break;
                case "sdl" or "sdlgpu":
                    return Fallback;
                default:
                    isDefault = OperatingSystem.IsWindows() && !s_defaultFailed;
                    return isDefault ? RendererBackend.D3D11 : Fallback;
            }
        }

        bool isHere = requested switch
        {
            RendererBackend.D3D11 => OperatingSystem.IsWindows(),
            RendererBackend.Vulkan => OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
            _ => true,
        };
        if (requested == RendererBackend.SdlGpu)
        {
            return Fallback;
        }

        return isHere ? requested : Fallback;
    }

    public static void StartDevice(RendererBackend requested)
    {
        switch (Choose(requested, out _))
        {
            case RendererBackend.D3D11:
                D3D11Renderer.StartDevice();
                break;
            case RendererBackend.Vulkan:
                VulkanRenderer.StartDevice();
                break;
            case RendererBackend.SdlGpu when !DesktopPlatform.UsesWin32:
                SdlGpuRenderer.StartDevice();
                break;
        }
    }

    public static IRenderer CreateWindowed(
        RendererBackend requested, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
    {
        RendererBackend backend = Choose(requested, out bool isDefault);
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

    private static IRenderer MakeWindowed(
        RendererBackend backend, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
    {
        if (backend == RendererBackend.D3D11)
        {
            return new D3D11Renderer(surface, pixelWidth, pixelHeight, pacing);
        }

        if (backend == RendererBackend.Vulkan || DesktopPlatform.UsesWin32)
        {
            return new VulkanRenderer(surface, pixelWidth, pixelHeight, pacing);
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

    private static IRenderer MakeOffscreen(RendererBackend backend, int pixelWidth, int pixelHeight)
    {
        if (backend == RendererBackend.D3D11)
        {
            return D3D11Renderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        if (backend == RendererBackend.Vulkan || DesktopPlatform.UsesWin32)
        {
            return VulkanRenderer.CreateOffscreen(pixelWidth, pixelHeight);
        }

        return SdlGpuRenderer.CreateOffscreen(pixelWidth, pixelHeight);
    }

    private static void GiveUpOnDefault(Exception error)
    {
        s_defaultFailed = true;
        string reason = error.Message.Split('\n')[0];
        string instead = Fallback == RendererBackend.Vulkan ? "Vulkan" : "SDL_GPU";
        Console.Error.WriteLine($"[gpu-cs] D3D11 can't start ({reason}); drawing with {instead} instead");
    }
}
