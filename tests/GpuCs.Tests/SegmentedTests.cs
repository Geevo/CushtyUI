using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class SegmentedTests
{
    [Test]
    public async Task SegmentsReadAsRadiosInAGroupAndAClickSelects()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        await Assert.That(host.Find("View", Role.RadioGroup).Name).IsEqualTo("View");
        await Assert.That(host.Find("Edit", Role.RadioButton).Is(SemanticState.Checked)).IsTrue();
        MenuBarHost.ClickOn(host, host.Find("Preview", Role.RadioButton));
        host.Settle();
        await Assert.That(app.View).IsEqualTo(1);
        await Assert.That(host.Find("Preview", Role.RadioButton).Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("Edit", Role.RadioButton).Is(SemanticState.Checked)).IsFalse();
    }

    [Test]
    public async Task ArrowsHomeAndEndMoveAndSelect()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Behind"); // menu titles aren't tab stops
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Edit"); // one tab stop: the selected segment
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(app.View).IsEqualTo(1);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.View).IsEqualTo(2);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Split");
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(app.View).IsEqualTo(0);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("After");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ThePillSitsUnderTheSelectedSegmentAndSlides(bool dark)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { Theme = dark ? Theme.Dark : Theme.Light };
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        SemanticNode edit = host.Find("Edit", Role.RadioButton), split = host.Find("Split", Role.RadioButton);
        // A point in each segment's padding, clear of its label.
        (int x, int y) inEdit = ((int)edit.Bounds.X + 4, (int)(edit.Bounds.Y + edit.Bounds.Height / 2));
        (int x, int y) inSplit = ((int)split.Bounds.X + 4, (int)(split.Bounds.Y + split.Bounds.Height / 2));
        RgbaImage before = host.Capture();
        int pillVsTrack = Distance(before, inEdit, inSplit);
        await Assert.That(pillVsTrack).IsGreaterThanOrEqualTo(12);

        MenuBarHost.ClickOn(host, split);
        int frames = host.FramesRendered;
        host.Advance(0.05);
        await Assert.That(host.FramesRendered - frames).IsGreaterThan(0); // it slides
        host.Settle();
        host.PointerMove(1, BarApp.Height - 1);
        host.Settle();
        RgbaImage after = host.Capture();
        await Assert.That(Distance(after, inSplit, inEdit)).IsGreaterThanOrEqualTo(12);
        // The pill moved, same colour.
        await Assert.That(Distance2(before, after, inEdit, inSplit)).IsLessThanOrEqualTo(6);
    }

    [Test]
    public async Task ReducedMotionMovesThePillAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { ReducedMotion = true };
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("Split", Role.RadioButton));
        double took = host.Settle();
        await Assert.That(took).IsLessThan(0.1);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task SegmentsMatchTheirGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { Theme = dark ? Theme.Dark : Theme.Light, View = 1 };
        using HeadlessHost host = MenuBarHost.Open(app, fonts, scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"segments-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    private static int Distance(RgbaImage image, (int x, int y) first, (int x, int y) second) =>
        Distance2(image, image, first, second);

    private static int Distance2(RgbaImage ia, RgbaImage ib, (int x, int y) first, (int x, int y) second)
    {
        Span<byte> firstPixel = ia.Pixel(first.x, first.y);
        Span<byte> secondPixel = ib.Pixel(second.x, second.y);
        return Math.Abs(firstPixel[0] - secondPixel[0])
            + Math.Abs(firstPixel[1] - secondPixel[1])
            + Math.Abs(firstPixel[2] - secondPixel[2]);
    }
}
