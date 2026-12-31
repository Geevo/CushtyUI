namespace CushtyUI.Tests;

// Publishing leaves the headless script, the check and the inspector out, and the suite, published under NativeAOT too,
// sets CushtyDevTools=true to keep them: without it this fails there, and so does every test that uses one.
public class DevToolsTests
{
    [Test]
    public async Task TheSuiteHasTheDeveloperToolsOn()
    {
        await Assert.That(DevTools.IsEnabled).IsTrue();
    }
}
