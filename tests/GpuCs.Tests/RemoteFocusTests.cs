using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A window used with a TV's remote: the arrows move the focus to the nearest control their way, not in Tab's order;
/// a slider keeps left and right only, Enter picks a radio button, and Escape with nothing open leaves.
/// </summary>
public class RemoteFocusTests
{
    private sealed class GridApp : App<int>
    {
        public readonly SliderState Level = new(0, 10, 5, step: 1);
        public int Picked;

        protected override void Render()
        {
            Root.Pad(12).Gap(12).AlignItems(Align.Start);
            using (Row().Gap(12))
            {
                Button("A", 0).Width(80);
                Button("B", 0).Width(80);
            }

            using (Row().Gap(12))
            {
                Button("C", 0).Width(80);
                Button("D", 0).Width(80);
            }

            Slider(Level, 0).Width(172).Label("Level");
            using (RadioGroup().Label("Theme"))
            {
                Radio("Light", Picked == 1, 1);
                Radio("Dark", Picked == 2, 2);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (message > 0)
            {
                Picked = message;
            }
        }
    }

    private static string Focused(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return "";
    }

    private static HeadlessHost Open(GridApp app, FontLibrary fonts, bool remote)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 320, Fonts = fonts });
        host.WindowControls.Remote = remote;
        host.Settle();
        return host;
    }

    [Test]
    public async Task ArrowsGoToTheNearestControlTheirWayNotTabsOrder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new GridApp(), fonts, remote: true);
        host.Key(Keys.Down); // nothing focused: the first in Tab's order
        await Assert.That(Focused(host)).IsEqualTo("A");
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("C"); // Tab would go to B
        host.Key(Keys.Right);
        await Assert.That(Focused(host)).IsEqualTo("D");
        host.Key(Keys.Up);
        await Assert.That(Focused(host)).IsEqualTo("B");
        host.Key(Keys.Left);
        await Assert.That(Focused(host)).IsEqualTo("A");
        host.Key(Keys.Up); // nothing above: it stays
        await Assert.That(Focused(host)).IsEqualTo("A");
    }

    [Test]
    public async Task ASliderKeepsLeftAndRightAndLetsUpAndDownGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GridApp();
        using HeadlessHost host = Open(app, fonts, remote: true);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("Level");
        host.Key(Keys.Right);
        host.Key(Keys.Right);
        await Assert.That(app.Level.Value).IsEqualTo(7f);
        host.Key(Keys.Left);
        await Assert.That(app.Level.Value).IsEqualTo(6f);
        host.Key(Keys.Up);
        await Assert.That(Focused(host)).IsEqualTo("C");
        await Assert.That(app.Level.Value).IsEqualTo(6f);
    }

    [Test]
    public async Task RadioButtonsAreEachAStopAndEnterPicksOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GridApp();
        using HeadlessHost host = Open(app, fonts, remote: true);
        for (int i = 0; i < 4; i++)
        {
            host.Key(Keys.Down);
        }

        await Assert.That(Focused(host)).IsEqualTo("Light");
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("Dark");
        await Assert.That(app.Picked).IsEqualTo(0); // moving only focuses
        host.Key(Keys.Enter);
        await Assert.That(app.Picked).IsEqualTo(2);
    }

    [Test]
    public async Task EscapeWithNothingOpenLeaves()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new GridApp(), fonts, remote: true);
        host.Key(Keys.Down);
        host.Key(Keys.Escape);
        await Assert.That(host.QuitRequested).IsTrue();
    }

    [Test]
    public async Task WithoutARemoteTheArrowsMoveNoFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new GridApp(), fonts, remote: false);
        host.Key(Keys.Tab);
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("A");
        host.Key(Keys.Escape);
        await Assert.That(host.QuitRequested).IsFalse();
    }
}
