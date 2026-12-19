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

    // A page that scrolls: a button, long text, a button, a gap taller than the window, and a last button.
    private sealed class LongApp : App<int>
    {
        protected override void Render()
        {
            Root.ScrollY().Pad(12).Gap(12).AlignItems(Align.Start);
            Button("Top", 0);
            for (int i = 0; i < 12; i++)
            {
                Text("Paragraph", id: i).Width(280);
                Text("Words that wrap over several lines, as the long text of a page does.").Width(280);
            }

            Button("Middle", 0);
            Box().Height(900);
            Button("Bottom", 0);
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    private static HeadlessHost OpenLong(FontLibrary fonts)
    {
        var host = new HeadlessHost(new LongApp(), new HeadlessOptions { Width = 320, Height = 320, Fonts = fonts });
        host.WindowControls.Remote = true;
        host.Settle();
        return host;
    }

    private static bool InView(HeadlessHost host, string name)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Name == name)
            {
                return node.Bounds.Y >= 0 && node.Bounds.Bottom <= 320;
            }
        }

        return false;
    }

    // Presses the arrow until the focus is on name, the clock going on a frame and a bit between presses as a held
    // key's repeats do; how many presses it took, or -1 past the most.
    private static int PressUntil(HeadlessHost host, int key, string name, int most, double between = 0.05)
    {
        for (int press = 1; press <= most; press++)
        {
            host.Key(key);
            host.Advance(between);
            if (Focused(host) == name)
            {
                return press;
            }
        }

        return -1;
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

    [Test]
    public async Task ALongPageScrollsAStepAtAPressToItsEndAndBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = OpenLong(fonts);
        host.Key(Keys.Down);
        await Assert.That(Focused(host)).IsEqualTo("Top");
        int presses = PressUntil(host, Keys.Down, "Middle", 40);
        await Assert.That(presses).IsGreaterThan(2); // the text between scrolled by, a step at a press
        host.Settle();
        await Assert.That(InView(host, "Middle")).IsTrue();
        presses = PressUntil(host, Keys.Down, "Bottom", 40);
        await Assert.That(presses).IsGreaterThan(2);
        host.Settle();
        await Assert.That(InView(host, "Bottom")).IsTrue();
        host.Key(Keys.Down); // at the end, nothing further: it stays
        await Assert.That(Focused(host)).IsEqualTo("Bottom");
        await Assert.That(PressUntil(host, Keys.Up, "Top", 80, between: 0.5)).IsGreaterThan(2);
        host.Settle();
        await Assert.That(InView(host, "Top")).IsTrue();
    }

    [Test]
    public async Task AControlBelowAGapIsFocusedOnceItComesIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = OpenLong(fonts);
        host.Key(Keys.Down);
        await Assert.That(PressUntil(host, Keys.Down, "Middle", 40, between: 0.5)).IsGreaterThan(0);
        int scrolls = 0;
        while (scrolls < 40 && Focused(host) == "Middle" && !InView(host, "Bottom"))
        {
            host.Key(Keys.Down); // the gap scrolls by, the focus staying where it was
            host.Settle();
            scrolls++;
        }

        await Assert.That(scrolls).IsGreaterThan(1);
        if (Focused(host) == "Middle")
        {
            host.Key(Keys.Down); // it came into view: this press focuses it
        }

        host.Settle();
        await Assert.That(Focused(host)).IsEqualTo("Bottom");
        await Assert.That(InView(host, "Bottom")).IsTrue();
    }

    [Test]
    public async Task AHeldKeyDoesNotStepPastAControlTheScrollIsBringingIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = OpenLong(fonts);
        host.Key(Keys.Down);
        await Assert.That(PressUntil(host, Keys.Down, "Middle", 40, between: 0)).IsGreaterThan(2);
        host.Settle();
        await Assert.That(InView(host, "Middle")).IsTrue();
    }
}
