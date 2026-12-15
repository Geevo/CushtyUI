using GpuCs.Graphics.D3D11;
using GpuCs.Graphics.SdlGpu;
using GpuCs.Graphics.Vulkan;
using GpuCs.Platform;
using GpuCs.Rendering;

namespace GpuCs.Desktop;

internal static class RendererFactory
{
    private static RendererBackend Choose(RendererBackend requested)
    {
        if (requested == RendererBackend.Auto)
        {
            requested = Environment.GetEnvironmentVariable("GPUCS_RENDERER") switch
            {
                "d3d11" => RendererBackend.D3D11,
                "vulkan" => RendererBackend.Vulkan,
                _ => RendererBackend.SdlGpu,
            };
        }

        bool isHere = requested switch
        {
            RendererBackend.D3D11 => OperatingSystem.IsWindows(),
            RendererBackend.Vulkan => OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
            _ => true,
        };
        return isHere ? requested : RendererBackend.SdlGpu;
    }

    public static void StartDevice(RendererBackend requested)
    {
        switch (Choose(requested))
        {
            case RendererBackend.D3D11:
                D3D11Renderer.StartDevice();
                break;
            case RendererBackend.Vulkan:
                VulkanRenderer.StartDevice();
                break;
            default:
                SdlGpuRenderer.StartDevice();
                break;
        }
    }

    public static IRenderer CreateWindowed(
        RendererBackend requested, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
        => Choose(requested) switch
        {
            RendererBackend.D3D11 => new D3D11Renderer(surface, pixelWidth, pixelHeight, pacing),
            RendererBackend.Vulkan => new VulkanRenderer(surface, pixelWidth, pixelHeight, pacing),
            _ => new SdlGpuRenderer(surface, pixelWidth, pixelHeight, pacing),
        };

    public static IRenderer CreateOffscreen(RendererBackend requested, int pixelWidth, int pixelHeight)
        => Choose(requested) switch
        {
            RendererBackend.D3D11 => D3D11Renderer.CreateOffscreen(pixelWidth, pixelHeight),
            RendererBackend.Vulkan => VulkanRenderer.CreateOffscreen(pixelWidth, pixelHeight),
            _ => SdlGpuRenderer.CreateOffscreen(pixelWidth, pixelHeight),
        };
}
