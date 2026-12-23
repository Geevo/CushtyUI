using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Saves as it closes, which an app does in OnClosed.
internal sealed class SavingApp : App
{
    public int Saved;

    protected override void Render() => Text("Saved on closing");

    public override void OnClosed(UiContext ui) => Saved++;
}

/// <summary>
/// The main window of an app run headless closes as a real one does, and a script says what it left out.
/// </summary>
public class ClosingTests
{
    private static HeadlessHost Open(SavingApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static (int Code, string Output) Run(HeadlessHost host, string script)
    {
        var output = new StringWriter { NewLine = "\n" };
        int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        return (code, output.ToString());
    }

    [Test]
    public async Task ClosingTheMainWindowTellsTheAppOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SavingApp();
        using HeadlessHost host = Open(app, fonts);
        await Assert.That(app.Saved).IsEqualTo(0);
        host.RequestClose();
        host.Settle();
        host.Settle();
        await Assert.That(host.QuitRequested).IsTrue();
        await Assert.That(app.Saved).IsEqualTo(1);
    }

    // Without asking, as a test ends an app to see what it saves; closing it again tells it no more.
    [Test]
    public async Task ATestClosesTheApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SavingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Close();
        host.Close();
        host.RequestClose();
        await Assert.That(app.Saved).IsEqualTo(1);
    }

    [Test]
    [Arguments("size 300 200\n", 0)]
    [Arguments("size 300 200\nquit\n", 0)]
    [Arguments("close\n", 0)]
    [Arguments("close\nquit\n", 0)]
    [Arguments("click \"Nothing\"\n", 1)]
    public async Task AScriptThatEndsClosesTheApp(string script, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SavingApp();
        using HeadlessHost host = Open(app, fonts);
        (int code, string output) = Run(host, script);
        await Assert.That(code).IsEqualTo(expected).Because(output);
        await Assert.That(app.Saved).IsEqualTo(1);
    }

    [Test]
    public async Task CommandsAfterTheAppClosedFailTheScript()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new SavingApp(), fonts);
        (int code, string output) = Run(host, "close\n\n# then\nexpect \"Saved\" present\ncheck\n");
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(output).Contains(
            "error: line 4: the app has closed, so 2 commands weren't run, from \"expect \"Saved\" present\" on");
    }
}
