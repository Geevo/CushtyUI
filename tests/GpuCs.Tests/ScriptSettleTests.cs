using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A button that springs a box from narrow to wide and back.
internal sealed partial class SpringOnKeyApp : ComponentApp
{
    public bool Wide;

    protected override void Render()
    {
        Root.Pad(16).Gap(12);
        Button("Grow", GrowCommand);
        Box().Size(Wide ? 200 : 40, 40).Fill(Colors.Accent).Animate(Theme.Spring);
    }

    [Command]
    private void Grow() => Wide = !Wide;
}

public class ScriptSettleTests
{
    // key and type take nosettle as click does: what the key starts is left moving, to look at or film, where without
    // it the script steps frames until it stops.
    [Test]
    public async Task AKeyWithNoSettleLeavesWhatItStartsMoving()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool settle in new[] { true, false })
        {
            var app = new SpringOnKeyApp();
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
            host.Settle();
            string key = settle ? "key enter" : "key enter nosettle";
            var output = new StringWriter();
            int code = HeadlessScript.Execute(
                host,
                new StringReader($"focus \"Grow\"\n{key}\n"),
                output,
                interactive: false);
            await Assert.That(code).IsEqualTo(0).Because(output.ToString());
            await Assert.That(app.Wide).IsTrue();
            await Assert.That(host.Compositor.IsAnimating).IsEqualTo(!settle);
        }
    }
}
