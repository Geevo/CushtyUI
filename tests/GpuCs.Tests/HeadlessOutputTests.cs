using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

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
            using (ui.Column().Key(1).Padding(20).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Send").Key(1);
                ui.Button(Msg.None, "Discard").Key(2);
                for (int i = 0; i < 6; i++)
                {
                    ui.Text($"Row {i}").Key(10 + i);
                }

                ui.Text("A paragraph that happens to mention send among many other words, as a page's lead does.")
                    .Key(3);
                using (ui.Row().Key(4).Snap().Begin())
                {
                    ui.Slider(volume, Msg.None).Key(1).Width(200).Label("Volume");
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
            if (line.Contains("tests/GpuCs.Tests/HeadlessOutputTests.cs:", StringComparison.Ordinal))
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
            using (ui.Column().Key(1).Padding(20).Label("Plan").Begin())
            {
                ui.Text("Plan").Key(1);
                ui.Text("Pro, $12 a month").Key(2);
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
}
