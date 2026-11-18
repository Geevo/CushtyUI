using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What an agent new to gpu-cs tripped on building a Billing page from the docs alone,
/// each fixed in the framework.
/// </summary>
public class AgentTrialTests
{
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheDefaultThemesButtonsPassTheirOwnCheck(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Padding(20).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Change plan", ButtonKind.Primary).Key(1);
                ui.Button(Msg.None, "Cancel plan", ButtonKind.Destructive).Key(2);
                ui.Button(Msg.None, "Manage billing", ButtonKind.Link).Key(3).Padding(6, 4, 6, 4);
            }
        }) { Theme = dark ? Theme.Dark : Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 100, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
        await Assert.That(host.Find("Manage billing", Role.Button).Bounds.Height).IsGreaterThanOrEqualTo(24);
    }

    // A problem found at every size and in both themes is one line, saying where, not one line a size, theme and row.
    [Test]
    public async Task SweepPrintsAProblemOnceWithWhereItWasFound()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Padding(20).Gap(8).Begin())
                for (int i = 0; i < 4; i++)
                    ui.Box().Key(i + 1).Size(32, 32).Fill(ui.Theme.Accent).OnClick(Msg.None); // no name
        }) { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("sweep 300x200 400x200\n"), output, interactive: false);
        string text = output.ToString();
        Console.WriteLine(text);
        await Assert.That(code).IsEqualTo(1);
        await Assert.That(text).Contains("line 1: 1 problem(s):\n[300x200 light+dark, 400x200 light+dark] tests/GpuCs.Tests/AgentTrialTests.cs:");
        await Assert.That(text).Contains("unnamed: Box ");
        await Assert.That(text).Contains("(4 alike)");
    }

    // The trial's invoice table: the header's Status column 64 px, the rows' 48, so Amount sat 16 px off its values.
    // check passed it; only a screenshot showed it.
    [Test]
    [Arguments(64f, 1)]
    [Arguments(48f, 0)]
    public async Task AHeaderWhoseColumnsMissTheRowsIsFound(float headerStatus, int expected)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(20).Begin())
            {
                using (ui.Row().Key(1).Gap(16).Begin())
                {
                    ui.Text("Date").Key(1).Share();
                    ui.Text("Amount").Key(2).Share();
                    ui.Text("Status").Key(3).Width(headerStatus);
                }
                for (int i = 0; i < 4; i++)
                    using (ui.Row().Key(10 + i).Gap(16).Begin())
                    {
                        ui.Text("3 Nov").Key(1).Share();
                        ui.Text("$12.00").Key(2).Share();
                        ui.Text("Paid").Key(3).Width(48);
                    }
            }
        }) { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        List<string> problems = [.. host.Check().Where(p => p.Code == "columns").Select(p => p.ToString())];
        Console.WriteLine(string.Join("\n", problems));
        await Assert.That(problems.Count).IsEqualTo(expected);
        if (expected > 0) await Assert.That(problems[0]).Contains("Text \"Amount\"");
    }
}
