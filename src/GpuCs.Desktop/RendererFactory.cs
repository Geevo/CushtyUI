using GpuCs.Graphics.D3D11;
using GpuCs.Graphics.SdlGpu;
using GpuCs.Platform;
using GpuCs.Rendering;

namespace GpuCs.Desktop;

internal static class RendererFactory
{
    private static bool UsesD3D11(RendererBackend requested)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return requested == RendererBackend.D3D11
            || (requested == RendererBackend.Auto
                && Environment.GetEnvironmentVariable("GPUCS_RENDERER") == "d3d11");
    }

    public static void StartDevice(RendererBackend requested)
    {
        if (UsesD3D11(requested))
        {
            D3D11Renderer.StartDevice();
            return;
        }

        SdlGpuRenderer.StartDevice();
    }

    public static IRenderer CreateWindowed(
        RendererBackend requested, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
        => UsesD3D11(requested)
            ? new D3D11Renderer(surface, pixelWidth, pixelHeight, pacing)
            : new SdlGpuRenderer(surface, pixelWidth, pixelHeight, pacing);

    public static IRenderer CreateOffscreen(RendererBackend requested, int pixelWidth, int pixelHeight)
        => UsesD3D11(requested)
            ? D3D11Renderer.CreateOffscreen(pixelWidth, pixelHeight)
            : SdlGpuRenderer.CreateOffscreen(pixelWidth, pixelHeight);
}
