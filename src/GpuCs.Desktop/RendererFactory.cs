using GpuCs.Graphics.SdlGpu;
using GpuCs.Platform;
using GpuCs.Rendering;

namespace GpuCs.Desktop;

internal static class RendererFactory
{
    public static IRenderer CreateWindowed(
        RendererBackend requested, NativeSurface surface, int pixelWidth, int pixelHeight, PresentPacing pacing)
        => new SdlGpuRenderer(surface, pixelWidth, pixelHeight, pacing);

    public static IRenderer CreateOffscreen(RendererBackend requested, int pixelWidth, int pixelHeight)
        => SdlGpuRenderer.CreateOffscreen(pixelWidth, pixelHeight);
}
