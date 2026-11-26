using System.Diagnostics;
using GpuCs.Desktop;
using GpuCs.Graphics.WebGpu;
using WebGpuSharp;

namespace GpuCs.Tests;

/// <summary>
/// Which GPU a window takes, and what it takes after a device loss, as Rune (8f215f235, 6786db796) and another framework
/// (008d54299b) found: the GPU that drives the display rather than <c>HighPerformance</c>'s, which wakes a
/// laptop's second GPU and copies every frame across; never a CPU adapter in recovery because the GPU isn't
/// awake yet; software on purpose after three losses; and the next adapter when the surface can't show one's.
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
        AdapterRequest.Software => Lavapipe,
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
            AdapterRequest.Display or AdapterRequest.Software => Lavapipe,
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

    [Test]
    public async Task SoftwareTakesTheCpuAdapterOrAGpuWhenThereIsNone()
    {
        AdapterRequest? chosen = WebGpuRenderer.Choose(AdapterUse.Software, Laptop);
        await Assert.That(chosen).IsEqualTo(AdapterRequest.Software);
        chosen = WebGpuRenderer.Choose(AdapterUse.Software, request =>
            request == AdapterRequest.Software ? null : Integrated);
        await Assert.That(chosen).IsEqualTo(AdapterRequest.Display);
    }

    [Test]
    public async Task TheThirdLossInFiveMinutesGoesToSoftware()
    {
        long minute = Stopwatch.Frequency * 60;
        var budget = new DeviceLossBudget();
        string software = $"{budget.Spend(0)} {budget.Spend(minute)} {budget.Spend(2 * minute)}";
        await Assert.That(software).IsEqualTo("False False True");
        await Assert.That(budget.Spend(60 * minute)).IsTrue(); // and stays there

        // One forgiven each five minutes: a loss every four still adds up, one every six never does.
        var slow = new DeviceLossBudget();
        bool spent = false;
        for (int loss = 0; loss < 20; loss++)
        {
            spent |= slow.Spend(loss * 6 * minute);
        }

        await Assert.That(spent).IsFalse();
        var steady = new DeviceLossBudget();
        for (int loss = 0; loss < 20 && !steady.Spent; loss++)
        {
            steady.Spend(loss * 4 * minute);
        }

        await Assert.That(steady.Spent).IsTrue();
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

    // A real device, where the machine has a CPU adapter (lavapipe here, WARP on every Windows): moved to software
    // on purpose it runs on it, and back on the adapter it started on after.
    [Test]
    public async Task ARendererGoesToSoftwareAndBack()
    {
        using WebGpuRenderer renderer = WebGpuRenderer.CreateOffscreen(64, 64);
        string first = renderer.AdapterName;
        renderer.RecreateDevice(AdapterUse.Software);
        bool software = renderer.IsSoftware;
        string softwareName = renderer.AdapterName;
        renderer.RecreateDevice(AdapterUse.Display);
        await Assert.That(software).IsTrue().Because(softwareName);
        await Assert.That(renderer.AdapterName).IsEqualTo(first);
    }
}
