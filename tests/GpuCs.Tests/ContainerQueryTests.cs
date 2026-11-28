using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A container asked <see cref="Element{TMsg}.Below"/> lays out by its own width, not the window's, from its first
/// frame; sweep finds the window widths where it changes.
/// </summary>
public class ContainerQueryTests
{
    // A 300 px sidebar and a panel taking the rest, which puts its two parts side by side from 600 px: its width is
    // the window's less 308, so it changes at a window 908 wide.
    private static void Page(Ui<Msg> ui)
    {
        using (ui.Row(key: 1).FillWidth().Gap(8))
        {
            ui.Box().Key(1).Size(300, 40);
            using (Element<Msg> panel = ui.Column(key: "panel").Grow())
            {
                bool stacked = panel.Below(600);
                using (stacked ? ui.Column(key: 1).Gap(8) : ui.Row(key: 2).Gap(8))
                {
                    ui.Text("One").Key(1);
                    ui.Text("Two").Key(2);
                }
            }
        }
    }

    // The same panel, 300 px wide in an 800 px window, under a column keyed by a chained Key() and one with no key,
    // and itself with none: the builder took their paths before the key and by position where the tree goes by line,
    // so it never found the width it was laid out at and answered from the window's.
    private static void UnderChainedKeys(Ui<Msg> ui)
    {
        using (ui.Column().Key(11).FillWidth())
        {
            using (ui.Column())
            {
                using (Element<Msg> panel = ui.Column().Width(300))
                {
                    bool stacked = panel.Below(600);
                    using (stacked ? ui.Column(key: 1).Gap(8) : ui.Row(key: 2).Gap(8))
                    {
                        ui.Text("One").Key(1);
                        ui.Text("Two").Key(2);
                    }
                }
            }
        }
    }

    [Test]
    public async Task APanelUnderAChainedKeyAndUnkeyedColumnsAnswersByItsOwnWidth()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(UnderChainedKeys);
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 800, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(Stacked(host)).IsTrue();
    }

    private static bool Stacked(HeadlessHost host) =>
        host.Find("Two").Bounds.Y > host.Find("One").Bounds.Y;

    [Test]
    public async Task APanelLaysOutByItsOwnWidthFromItsFirstFrame()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Page);
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 800, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        // The window is 800 wide, the panel 492: stacked, though the window isn't below 600.
        await Assert.That(Stacked(host)).IsTrue();
        await Assert.That(app.RenderStats.WidthRequeries).IsEqualTo(1); // described again once, before it was shown

        host.Resize(1000, 300);
        host.Settle();
        await Assert.That(Stacked(host)).IsFalse();

        host.Resize(908, 300);
        host.Settle();
        await Assert.That(Stacked(host)).IsFalse();

        host.Resize(907, 300);
        host.Settle();
        await Assert.That(Stacked(host)).IsTrue();
    }

    [Test]
    public async Task SweepChecksEachSideOfWhereAContainerChanges()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Page) { Theme = Theme.System };
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 800,
            Height = 300,
            MinWidth = 400,
            MinHeight = 200,
            Fonts = fonts,
            Render = false,
        });
        host.Settle();
        await Assert.That(host.ContainerAnswers.Count).IsEqualTo(1);

        string text = HeadlessScriptTests.Run(host, "sweep light\n");
        Console.WriteLine(text);
        foreach (string label in (string[])["400x200", "907x300", "908x300", "800x300"])
        {
            await Assert.That(text).Contains(label + " light");
        }

        await Assert.That(host.Ui.Width).IsEqualTo(800f);
    }
}
