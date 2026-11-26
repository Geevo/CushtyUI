using GpuCs.Graphics.WebGpu;
using WebGpuSharp;

namespace GpuCs.Tests;

/// <summary>
/// Which GPU a window takes, and what it takes after a device loss, as Rune (8f215f235, 6786db796) and another framework
/// (008d54299b) found: the GPU that drives the display rather than <c>HighPerformance</c>'s, which wakes a
/// laptop's second GPU and copies every frame across; never a CPU adapter in recovery because the GPU isn't
/// awake yet; and the next adapter when the surface can't show one's.
/// </summary>
public class AdapterChoiceTests
{
    private static readonly AdapterOffer Integrated =
        new(AdapterType.IntegratedGPU, 0x8086, 1, BackendType.Vulkan, true);

    private static readonly AdapterOffer Discrete = new(AdapterType.DiscreteGPU, 0x10DE, 2, BackendType.Vulkan, true);
    private static readonly AdapterOffer Lavapipe = new(AdapterType.CPU, 0x10005, 0, BackendType.Vulkan, true);

    // A laptop: the integrated GPU drives the display and comes first in the system's order.
    private static AdapterOffer? Laptop(AdapterRequest request) => request switch
    {
        AdapterRequest.HighPerformance => Discrete,
        _ => Integrated,
    };

    [Test]
    public async Task TheGpuThatDrivesTheDisplayIsTakenOverTheFasterOne()
    {
        AdapterRequest? chosen = WebGpuRenderer.Choose(AdapterUse.Display, Laptop);
        await Assert.That(chosen).IsEqualTo(AdapterRequest.Display);
    }

    // A CPU adapter first in the system's order (lavapipe's ICD listed before the GPU's) is passed over.
    [Test]
    public async Task ACpuAdapterIsTakenOnlyWhenThereIsNothingElse()
    {
        AdapterRequest? chosen = WebGpuRenderer.Choose(AdapterUse.Display, request => request switch
        {
            AdapterRequest.Display => Lavapipe,
            _ => Discrete,
        });
        await Assert.That(chosen).IsEqualTo(AdapterRequest.HighPerformance);

        chosen = WebGpuRenderer.Choose(AdapterUse.Display, _ => Lavapipe);
        await Assert.That(chosen).IsEqualTo(AdapterRequest.Display);
    }

    // After a resume the GPU may not be up yet: recovery refuses the CPU adapter and tries again later.
    [Test]
    public async Task RecoveryRefusesACpuAdapterWhileTheGpuIsAway()
    {
        AdapterRequest? chosen = WebGpuRenderer.Choose(AdapterUse.GpuOnly, _ => Lavapipe);
        await Assert.That(chosen).IsNull();
        chosen = WebGpuRenderer.Choose(AdapterUse.GpuOnly, Laptop);
        await Assert.That(chosen).IsEqualTo(AdapterRequest.Display);
    }

    [Test]
    public async Task TheNextAdapterIsTriedWhenTheSurfaceCantShowOnesFrames()
    {
        AdapterRequest? chosen = WebGpuRenderer.Choose(AdapterUse.Display, request => request switch
        {
            AdapterRequest.LowPower => Integrated,
            _ => Discrete with { SurfaceAccepts = false },
        });
        await Assert.That(chosen).IsEqualTo(AdapterRequest.LowPower);
    }

    // A real device: recovery recreates it on the same kind of adapter it started on, by each use.
    [Test]
    public async Task ARendererIsRecreatedOnTheAdapterItStartedOn()
    {
        using WebGpuRenderer renderer = WebGpuRenderer.CreateOffscreen(64, 64);
        string first = $"{renderer.AdapterName} {renderer.IsSoftware}";
        renderer.RecreateDevice(AdapterUse.GpuOnly);
        string gpuOnly = $"{renderer.AdapterName} {renderer.IsSoftware}";
        renderer.RecreateDevice(AdapterUse.Display);
        string display = $"{renderer.AdapterName} {renderer.IsSoftware}";
        await Assert.That(gpuOnly).IsEqualTo(first);
        await Assert.That(display).IsEqualTo(first);
    }
}
