namespace GpuCs.Tests;

// The headless script, the check and the inspector are in every build. A published one keeps them off until asked
// (--headless asks; Ctrl+Shift+I needs GPUCS_DEVTOOLS=1), and the suite, published under NativeAOT too, sets
// -p:GpuCsDevTools=true to have them on as dotnet run does. Without it, IsOn fails under NativeAOT, and so does every
// test that presses Ctrl+Shift+I.
public class DevToolsTests
{
    [Test]
    public async Task TheSuiteHasTheDeveloperToolsOn()
    {
        await Assert.That(DevTools.IsEnabled).IsTrue();
        await Assert.That(DevTools.IsOn).IsTrue();
    }

    [Test]
    public async Task ABuildWithoutThemSaysHowItWasBuilt()
    {
        await Assert.That(DevTools.NotInThisBuild).Contains("-p:GpuCsDevTools=false");
    }
}
