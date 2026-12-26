using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// What the headless tools print is read by agents, who pay for every token of it: a miss names what was meant, not
/// the whole page, and a tree says each thing once.
/// </summary>
public class HeadlessOutputTests
{
    private static HeadlessHost Open(FontLibrary fonts, SliderState volume)
    {
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Gap(8))
            {
                ui.Button("Send", Msg.None).Id(1);
                ui.Button("Discard", Msg.None).Id(2);
                for (int i = 0; i < 6; i++)
                {
                    ui.Text($"Row {i}").Id(10 + i);
                }

                ui.Text("A paragraph that happens to mention send among many other words, as a page's lead does.")
                    .Id(3);
                using (ui.Row().Id(4).Snap())
                {
                    ui.Slider(volume, Msg.None).Id(1).Width(200).Label("Volume");
                }
            }
        })
        { Theme = Theme.Dark };
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 400, Fonts = fonts });
        host.Settle();
        return host;
    }

    [Test]
    public async Task AMissedNameSuggestsTheNearestNotTheWholePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new SliderState(0, 100, 50));

        string typo = Assert.Throws<InvalidOperationException>(() => host.Click("Sned")).Message;
        await Assert.That(typo).StartsWith("No element \"Sned\". Did you mean:\n  button \"Send\"");
        await Assert.That(typo).DoesNotContain("Discard");
        await Assert.That(typo).DoesNotContain("Row 3");
        // it contains "send", but a paragraph isn't a name typed short
        await Assert.That(typo).DoesNotContain("paragraph");

        // The right name with the wrong role: the element with that name, first.
        string role = Assert.Throws<InvalidOperationException>(() => host.Click("send", Role.Tab)).Message;
        await Assert.That(role).Contains("Did you mean:\n  button \"Send\"");

        string none = Assert.Throws<InvalidOperationException>(() => host.Click("Zzqx")).Message;
        await Assert.That(none)
            .IsEqualTo("No element \"Zzqx\". Nothing on the page is named like it; `dump` lists every element.");
        await Assert.That(typo.Length + none.Length).IsLessThan(300);
    }

    [Test]
    public async Task ATreeSaysEachThingOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new SliderState(0, 100, 50));
        string tree = host.ElementDump();
        Console.WriteLine(tree);
        string[] lines = tree.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // The file is named once, on the first line from it; the lines under it give only theirs.
        int named = 0;
        foreach (string line in lines)
        {
            if (line.Contains("tests/CushtyUI.Tests/HeadlessOutputTests.cs:", StringComparison.Ordinal))
            {
                named++;
            }
        }

        await Assert.That(named).IsEqualTo(1);
        await Assert.That(tree).Contains("Text \"Row 1\"");
        await Assert.That(lines.First(line => line.Contains("Row 1", StringComparison.Ordinal))).Contains("· :");

        // Motion is said where it changes: nothing while it's the default, snap on the row that turns it off.
        await Assert.That(tree).DoesNotContain("animated");
        await Assert.That(lines.First(line => line.TrimStart().StartsWith("Row [", StringComparison.Ordinal)))
            .Contains("snap");
        await Assert.That(lines.Count(line => line.Contains("snap", StringComparison.Ordinal))).IsEqualTo(1);

        // The slider's track and knob, which the app didn't describe, are counted on its line; parts lists them.
        string slider = lines.First(line => line.Contains("Slider 'Volume'", StringComparison.Ordinal));
        await Assert.That(slider).Contains(" parts");
        int all = host.ElementDump(parts: true).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        await Assert.That(all).IsGreaterThan(lines.Length);
    }

    [Test]
    public async Task ALoopsRowsFoldAndACutOffRowSaysWhatsInIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, new SliderState(0, 100, 50));
        string[] lines = host.ElementDump().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Six rows from one line: three, a count naming the rest, and the last.
        await Assert.That(lines.Count(line => line.TrimStart().StartsWith("Text \"Row ", StringComparison.Ordinal)))
            .IsEqualTo(4);
        await Assert.That(lines).Contains(line => line.Contains("… 2 more from :", StringComparison.Ordinal)
            && line.Contains("'Row 3', 'Row 4'", StringComparison.Ordinal));
        await Assert.That(lines).Contains(line => line.Contains("Text \"Row 5\"", StringComparison.Ordinal));

        // A row cut off by the depth reads as what it holds, not a bare Column.
        string shallow = host.ElementDump(depth: 1);
        await Assert.That(shallow).Contains("> \"Send\" \"Discard\" \"Row 0\"");
    }

    // tree "Plan" on a card labelled Plan whose title says Plan: one tree, the card's, not the card's and then its
    // title's.
    [Test]
    public async Task ATreeOfANameSharedByACardAndItsTitleShowsTheCard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Label("Plan"))
            {
                ui.Text("Plan").Id(1);
                ui.Text("Pro, $12 a month").Id(2);
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("tree \"Plan\"\n"), output, interactive: false);
        string text = output.ToString();
        await Assert.That(text).DoesNotContain("-- 1 of");
        await Assert.That(text).Contains("Pro, $12 a month");
    }

    [Test]
    public async Task HelpIsOneScreenAndNamesEveryCommand()
    {
        await Assert.That(HeadlessScript.ShortHelp.Length).IsLessThan(2000);
        IEnumerable<string> commands = HeadlessScript.Help.Split('\n')
            .Where(line => line.Length > 2 && line.StartsWith("  ", StringComparison.Ordinal) && line[2] != ' ')
            .SelectMany(HeadlessScript.NamesOf)
            .Distinct();
        string[] shown = HeadlessScript.ShortHelp.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        // capture is shot by its older name.
        await Assert.That(commands.Where(command => command != "capture" && !shown.Contains(command))).IsEmpty();
        await Assert.That(commands.Count()).IsGreaterThan(40);
    }

    [Test]
    public async Task HelpOnACommandIsItsLinesAlone()
    {
        string expect = HeadlessScript.HelpOn("expect");
        await Assert.That(expect).Contains("expect \"name\" [role] <check>");
        await Assert.That(expect).Contains("value=TEXT");
        await Assert.That(expect).DoesNotContain("settle");
        await Assert.That(HeadlessScript.HelpOn("shot")).Contains("capture | shot");
        // Four ways to click, and no other command.
        await Assert.That(HeadlessScript.HelpOn("click")).DoesNotContain("middleclick");
        await Assert.That(HeadlessScript.HelpOn("nothing")).IsEmpty();
    }

    [Test]
    public async Task ALongTreeIsAnOutlineUnlessItsDepthIsGiven()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => Halve(ui, 6)) { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 4000, Fonts = fonts, Render = false });
        host.Settle();
        string outline = Run(host, "tree");
        string whole = Run(host, "tree depth=all");
        await Assert.That(whole.Length).IsGreaterThan(6000);
        await Assert.That(outline.Length).IsLessThan(6500);
        await Assert.That(outline).Contains("-- an outline, to depth=");
        await Assert.That(whole).DoesNotContain("-- an outline");
    }

    // Two groups in every group, made on lines of their own, so none folds as a loop's rows do.
    private static void Halve(Ui<Msg> ui, int levels)
    {
        if (levels == 0)
        {
            ui.Text("End");
            return;
        }

        using (ui.Column().Id(1).Label("First half"))
        {
            Halve(ui, levels - 1);
        }

        using (ui.Column().Id(2).Label("Second half"))
        {
            Halve(ui, levels - 1);
        }
    }

    private static string Run(HeadlessHost host, string command)
    {
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader(command + "\n"), output, interactive: false);
        return output.ToString();
    }
}
