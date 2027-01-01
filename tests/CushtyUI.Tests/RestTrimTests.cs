using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// What grew for a busier moment is given back once the window has been quiet for ten seconds: a page that showed
/// 20,000 rows once and then ten keeps arrays for ten, not 20,000, and draws the same.
/// </summary>
public class RestTrimTests
{
    private const int ManyRows = 20_000;

    [Test]
    public async Task ABigMomentIsGivenBackAtRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RgbaImage before = host.Capture();
        int startNodes = page.Tree.NodeCapacity;
        int startVisuals = host.Compositor.Capacity.Visuals;

        Show(host, page, ManyRows);
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);
        await Assert.That(host.Compositor.Capacity.Visuals).IsGreaterThan(ManyRows);

        Show(host, page, RestTrimPage.FewRows);
        host.Advance(UiContext.RestSeconds - 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(0); // nine seconds isn't rest yet
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);

        host.Advance(2);
        host.Settle();
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
        await Assert.That(page.Tree.NodeCapacity).IsLessThanOrEqualTo(Math.Max(startNodes, 256));
        await Assert.That(page.Builder.Items.Length).IsLessThanOrEqualTo(1024);
        (int visuals, int tracks, int glyphs) = host.Compositor.Capacity;
        await Assert.That(visuals).IsLessThanOrEqualTo(Math.Max(startVisuals, 256));
        await Assert.That(tracks).IsLessThanOrEqualTo(Math.Max(startVisuals, 256));
        await Assert.That(glyphs).IsLessThanOrEqualTo(4096);

        // The same page draws the same, and grows again when it's asked to.
        await Assert.That(host.Capture().Pixels.SequenceEqual(before.Pixels)).IsTrue();
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1); // nothing happened since: once is enough
        Show(host, page, 2_000);
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(2_000);
    }

    // A page of thousands of texts sends more than the queue has room for, and the queue grew for it and stayed so.
    // It's taken as it fills: the page draws as one that came to as many rows a few at a time.
    [Test]
    public async Task APageSentInOneGoDrawsInTheQueuesOwnRoom()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, options);
        host.Settle();
        int room = host.Queue.Capacity;
        long sent = host.Queue.Sent;
        Show(host, page, ManyRows);
        await Assert.That(host.Queue.Sent - sent).IsGreaterThan(room);
        await Assert.That(host.Queue.Capacity).IsEqualTo(room);

        var gradual = new RestTrimPage();
        using var expected = new HeadlessHost(gradual, options);
        for (int rows = 1000; rows <= ManyRows; rows += 1000)
        {
            Show(expected, gradual, rows);
        }

        await Assert.That(host.Capture().Pixels.SequenceEqual(expected.Capture().Pixels)).IsTrue();
    }

    // The buffer glyphs close up into was kept as big as the glyphs' own, though a page at rest never copies them.
    [Test]
    public async Task ABigPagesSpareGlyphsAreLetGoAtRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        Show(host, page, ManyRows);
        RgbaImage before = host.Capture();
        int glyphs = host.Compositor.Capacity.Glyphs;
        await Assert.That(host.Compositor.SpareGlyphs).IsGreaterThan(1024);

        host.Advance(UiContext.RestSeconds + 1);
        host.Settle();
        await Assert.That(host.Compositor.Capacity.Glyphs).IsEqualTo(glyphs);
        await Assert.That(host.Compositor.SpareGlyphs).IsEqualTo(0);

        // Made again when the page changes, and the page draws as it did.
        Show(host, page, RestTrimPage.FewRows);
        Show(host, page, ManyRows);
        await Assert.That(host.Capture().Pixels.SequenceEqual(before.Pixels)).IsTrue();
    }

    // An app that allocates nothing a frame runs no collection of its own: what a big page grew, trimmed at rest,
    // stayed committed for the rest of the session (an app's Settings › Models, 2,184 elements, kept its
    // tables at 4,096 slots). The rest collects it. Alone: what another test's window collects as it rests counts for
    // the whole process, and this one's rest would then have too little to be worth it.
    [Test]
    [NotInParallel]
    public async Task WhatARestLetsGoIsCollected()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        Show(host, page, ManyRows);
        WeakReference grown = Grown(page);
        int collections = Collections.Capacity.RestCollections;

        Show(host, page, RestTrimPage.FewRows);
        host.Advance(UiContext.RestSeconds + 1);
        host.Settle();

        await Assert.That(Collections.Capacity.RestCollections).IsGreaterThan(collections);
        await Assert.That(grown.IsAlive).IsFalse();
    }

    // Apart, so the test holds no reference to the array on its own stack.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Grown(RestTrimPage page) => new(page.Tree.NodeArray);

    [Test]
    public async Task InputPutsOffTheRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        for (int i = 0; i < 4; i++)
        {
            host.Advance(UiContext.RestSeconds / 2);
            host.PointerMove(20 + i, 20);
        }

        await Assert.That(host.Compositor.Trims).IsEqualTo(0);
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
    }

    // A message posted from a background task woke the window but didn't count as activity: once it had rested, a
    // refresh that grew the page and went back to a few rows was never given back.
    [Test]
    public async Task APostedMessagePutsOffTheRest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PostedRowsPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);

        page.Post(ManyRows);
        host.Settle();
        await Assert.That(page.Tree.NodeCapacity).IsGreaterThan(ManyRows);
        page.Post(RestTrimPage.FewRows);
        host.Settle();
        host.Advance(UiContext.RestSeconds - 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
        host.Advance(2);
        host.Settle();
        await Assert.That(host.Compositor.Trims).IsEqualTo(2);
        await Assert.That(page.Tree.NodeCapacity).IsLessThan(ManyRows);
    }

    // The rest of an awaiting command, a timer or a field set from code changes the page with no event at all.
    [Test]
    public async Task AChangeFromCodeIsFollowedByARest()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Advance(UiContext.RestSeconds + 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1);

        Show(host, page, ManyRows);
        host.Advance(UiContext.RestSeconds - 1);
        Show(host, page, RestTrimPage.FewRows);
        host.Advance(UiContext.RestSeconds - 1);
        await Assert.That(host.Compositor.Trims).IsEqualTo(1); // counted from the last change
        host.Advance(2);
        host.Settle();
        await Assert.That(host.Compositor.Trims).IsEqualTo(2);
        await Assert.That(page.Tree.NodeCapacity).IsLessThan(ManyRows);

        host.Advance(UiContext.RestSeconds * 3);
        await Assert.That(host.Compositor.Trims).IsEqualTo(2);
    }

    [Test]
    public async Task ATickingPageRestsOnceAfterInputAndNotAtEachTick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new RestTrimPage();
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.PointerMove(20, 20);
        for (int second = 0; second < 4 * UiContext.RestSeconds; second++)
        {
            host.Advance(1);
            Show(host, page, RestTrimPage.FewRows + (second % 2));
        }

        await Assert.That(host.Compositor.Trims).IsEqualTo(1);
    }

    private static void Show(HeadlessHost host, RestTrimPage page, int rows)
    {
        page.Rows = rows;
        page.Invalidate();
        host.Settle();
    }
}

internal sealed class RestTrimPage : App
{
    public const int FewRows = 10;

    public int Rows = FewRows;

    protected override void Render()
    {
        using (Column().Scroll())
        {
            for (int i = 0; i < Rows; i++)
            {
                Text(Format($"Row {i}"), id: i);
            }
        }
    }
}

// Shows as many rows as the last message posted to it says.
internal sealed class PostedRowsPage : App<int>
{
    private int _rows = RestTrimPage.FewRows;

    protected override void Update(UiContext ui, int message)
    {
        _rows = message;
    }

    protected override void Render()
    {
        using (Column().Scroll())
        {
            for (int i = 0; i < _rows; i++)
            {
                Text(Format($"Row {i}"), id: i);
            }
        }
    }
}
