using GpuCs.Desktop;

namespace GpuCs.Tests;

/// <summary>
/// What a headless run reads from the command line. An app's own options sit among gpu-cs's: An app's port ran
/// with <c>--headless --dark -c "..."</c>, and the script was dropped for commands typed on stdin, which had none.
/// </summary>
public class HeadlessArgumentsTests
{
    [Test]
    public async Task AScriptAfterTheAppsOwnOptionIsRun()
    {
        bool headless = HeadlessScript.Requested(["app", "--headless", "--dark", "-c", "shot a.png"], out string source,
            out bool inline);
        await Assert.That(headless).IsTrue();
        await Assert.That(inline).IsTrue();
        await Assert.That(source).IsEqualTo("shot a.png");
    }

    [Test]
    public async Task AScriptBeforeHeadlessIsRunToo()
    {
        HeadlessScript.Requested(["app", "-c", "check", "--light", "--headless"], out string source, out bool inline);
        await Assert.That(inline).IsTrue();
        await Assert.That(source).IsEqualTo("check");
    }

    [Test]
    public async Task AFileOrStdinAsBefore()
    {
        HeadlessScript.Requested(["app", "--headless", "page.txt"], out string file, out bool fromFile);
        await Assert.That(file).IsEqualTo("page.txt");
        await Assert.That(fromFile).IsFalse();
        HeadlessScript.Requested(["app", "--headless", "--dark"], out string stdin, out bool _);
        await Assert.That(stdin).IsEqualTo("-");
        await Assert.That(HeadlessScript.Requested(["app", "--dark"], out _, out _)).IsFalse();
    }
}
