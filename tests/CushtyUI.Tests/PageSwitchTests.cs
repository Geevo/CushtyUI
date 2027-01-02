using CushtyUI.Hosting;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// A long page changed for another takes about the room of one of them: what goes and can't be seen goes before the
/// new page is made, and only what can be seen fades or springs.
/// </summary>
public class PageSwitchTests
{
    private const int ManyRows = 3_000;

    private sealed class PagesApp : App
    {
        public bool Second;
        public bool Notice;
        public int Rows = ManyRows;

        protected override void Render()
        {
            using (Column(id: "scroller").Height(300).ScrollY())
            {
                if (Notice)
                {
                    Box(id: "notice").Height(40).Fill(Colors.Accent);
                }

                using (Column(id: Second ? "second" : "first"))
                {
                    for (int row = 0; row < Rows; row++)
                    {
                        Text(Format($"{(Second ? "Message" : "Order")} {row}"), id: row).Height(20);
                    }
                }
            }
        }
    }

    private static HeadlessHost Open(PagesApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        return host;
    }

    // Doubled until it fits, half the room could be for elements that never come, and each array outgrown on the way
    // stayed in memory until a collection.
    [Test]
    public async Task ALongPageOpensWithRoomForItselfAndLittleMore()
    {
        const int LittleMore = ManyRows / 7;
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagesApp();
        using HeadlessHost host = Open(app, fonts);

        await Assert.That(app.Tree.NodeCapacity).IsBetween(ManyRows, ManyRows + LittleMore);
        await Assert.That(host.Compositor.Capacity.Visuals).IsBetween(ManyRows, ManyRows + LittleMore);
    }

    [Test]
    public async Task ALongPageChangedForAnotherTakesNoRoomForBoth()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagesApp();
        using HeadlessHost host = Open(app, fonts);
        int nodes = app.Tree.NodeCapacity;
        int visuals = host.Compositor.Capacity.Visuals;

        app.Second = true;
        app.Invalidate();
        host.Advance(1 / 60.0);

        // What was on screen still fades; the thousands below it are gone.
        await Assert.That(host.Compositor.RetiringVisualCount).IsGreaterThan(10).And.IsLessThan(100);
        host.Settle();
        await Assert.That(app.Tree.NodeCapacity).IsEqualTo(nodes);
        await Assert.That(host.Compositor.Capacity.Visuals).IsEqualTo(visuals);
        await Assert.That(host.Compositor.SpringCapacity).IsLessThanOrEqualTo(256);
        await Assert.That(host.Compositor.VisualCount).IsLessThan(ManyRows + 100);
        await Assert.That(host.Find("Message 2999", Role.Text)).IsNotNull();
    }

    // Scrolled to the end, what fades is what is seen there, not the page's first rows.
    [Test]
    public async Task APageScrolledDownFadesTheRowsShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagesApp();
        using HeadlessHost host = Open(app, fonts);
        app.ScrollTo("scroller", float.MaxValue);
        host.Settle();

        app.Rows = 0;
        app.Second = true;
        app.Invalidate();
        host.Advance(1 / 60.0);
        await Assert.That(host.Compositor.RetiringVisualCount).IsGreaterThan(10).And.IsLessThan(100);
    }

    // A row added at the top moves every row below it; only those near the window spring there.
    [Test]
    public async Task WhatMovesOutOfSightIsPutThereAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagesApp();
        using HeadlessHost host = Open(app, fonts);
        int near = host.Find("Order 2", Role.Text).VisualId;
        int far = host.Find("Order 2000", Role.Text).VisualId;
        host.Compositor.TryGetBounds(near, host.Now, out RectF nearBefore);
        host.Compositor.TryGetBounds(far, host.Now, out RectF farBefore);

        app.Notice = true;
        app.Invalidate();
        host.Advance(1 / 60.0);
        host.Compositor.TryGetBounds(near, host.Now, out RectF nearMoving);
        host.Compositor.TryGetBounds(far, host.Now, out RectF farMoving);
        await Assert.That(nearMoving.Y).IsLessThan(nearBefore.Y + 39);
        await Assert.That(farMoving.Y).IsEqualTo(farBefore.Y + 40);
        await Assert.That(host.Compositor.SpringCapacity).IsLessThanOrEqualTo(256);

        host.Settle();
        host.Compositor.TryGetBounds(near, host.Now, out RectF nearAfter);
        await Assert.That(nearAfter.Y).IsEqualTo(nearBefore.Y + 40);
    }
}
