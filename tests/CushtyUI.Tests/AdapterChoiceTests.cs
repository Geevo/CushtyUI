using System.Diagnostics;
using CushtyUI.Graphics.SdlGpu;
using CushtyUI.Hosting;
using CushtyUI.Rendering;

namespace CushtyUI.Tests;

public class AdapterChoiceTests
{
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

    [Test]
    public async Task ARendererIsRecreatedOnTheAdapterItStartedOn()
    {
        CushtyUI.Tests.Ports.Oracle.RequireSdl();
        using SdlGpuRenderer renderer = SdlGpuRenderer.CreateOffscreen(64, 64);
        string first = $"{renderer.AdapterName} {renderer.IsSoftware}";
        renderer.RecreateDevice(AdapterUse.GpuOnly);
        string gpuOnly = $"{renderer.AdapterName} {renderer.IsSoftware}";
        renderer.RecreateDevice(AdapterUse.Display);
        string display = $"{renderer.AdapterName} {renderer.IsSoftware}";
        await Assert.That(gpuOnly).IsEqualTo(first);
        await Assert.That(display).IsEqualTo(first);
    }
}
