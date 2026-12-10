using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class TableLoadTests
{
    // A list read a page at a time: rows come only when the app adds them, so what shows while they're fetched can be
    // looked at first.
    internal sealed class PagedApp : ComponentApp<int>
    {
        public const int Changed = 1, Arrive = 2;
        public const int Page = 100, Last = 300;

        public readonly TableState TableState = new(new TableColumn("Order", 160), new TableColumn("Customer", 200))
        {
            MoreToLoad = true,
        };

        public int Count = Page;
        public readonly List<int> Asks = [];
        public int MostDescribed = -1;

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Container<int> grid = Table(TableState, Count, Changed).Id(1).Label("Orders"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    MostDescribed = Math.Max(MostDescribed, row);
                    using (TableRow(TableState, row))
                    {
                        Text("Order").Id(1);
                        Text("Customer").Id(2);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (message == Changed && TableState.Action == TableAction.LoadMore)
            {
                Asks.Add(TableState.Target);
            }
            else if (message == Arrive)
            {
                Count = Math.Min(Count + Page, Last);
                TableState.MoreToLoad = Count < Last;
                TableState.Loading = false;
            }
        }
    }

    private static HeadlessHost Open(FontLibrary fonts, PagedApp app) =>
        new(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });

    private static SemanticNode? LoadingRow(HeadlessHost host) =>
        Semantics.FindAll(host.Semantics(), "Loading more rows", Role.ProgressBar) is [var found, ..] ? found : null;

    private static void ToTheEnd(HeadlessHost host)
    {
        host.Wheel(200, 200, 0, 100_000);
        host.Settle();
    }

    [Test]
    public async Task ReachingTheLastRowsAsksForMoreOnceAndShowsARowWhileTheyCome()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagedApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);
        await Assert.That(LoadingRow(host)).IsNull();

        ToTheEnd(host);
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("100");
        await Assert.That(app.TableState.Loading).IsTrue();

        // The row after the last, in the body and on screen, the app's rows stopping before it.
        SemanticNode? loading = LoadingRow(host);
        await Assert.That(loading).IsNotNull();
        SemanticNode table = host.Find("Orders", Role.Table);
        await Assert.That(loading!.Bounds.Bottom).IsLessThanOrEqualTo(table.Bounds.Bottom);
        await Assert.That(loading.Bounds.Y).IsGreaterThan(table.Bounds.Y + 30);
        await Assert.That(app.MostDescribed).IsEqualTo(PagedApp.Page - 1);

        // Scrolled about at the end, nothing more is asked for while it loads.
        host.Wheel(200, 200, 0, -40);
        host.Settle();
        ToTheEnd(host);
        await Assert.That(app.Asks.Count).IsEqualTo(1);

        app.Post(PagedApp.Arrive);
        host.Settle();
        await Assert.That(LoadingRow(host)).IsNull();
        await Assert.That(app.Asks.Count).IsEqualTo(1);

        ToTheEnd(host);
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("100,200");
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task NothingMoreIsAskedForOnceThereIsNoMore()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagedApp();
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        for (int page = 0; page < 3; page++)
        {
            ToTheEnd(host);
            app.Post(PagedApp.Arrive);
            host.Settle();
        }

        ToTheEnd(host);
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("100,200");
        await Assert.That(app.TableState.MoreToLoad).IsFalse();
        await Assert.That(LoadingRow(host)).IsNull();
    }

    [Test]
    public async Task RowsThatDontFillTheTableAskForMoreAtOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagedApp { Count = 4 };
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("4");
        await Assert.That(LoadingRow(host)).IsNotNull();
    }

    // A table whose rows the app has at hand: each ask is answered at once with one row more.
    private sealed class RowAtATimeApp : ComponentApp<int>
    {
        public readonly TableState TableState = new(new TableColumn("Order", 160)) { MoreToLoad = true };
        public int Count = 1;
        public int DeepestRebuild;

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Container<int> grid = Table(TableState, Count, 1).Id(1).Label("Orders"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (TableRow(TableState, row))
                    {
                        Text("Order").Id(1);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (TableState.Action != TableAction.LoadMore)
            {
                return;
            }

            string stack = Environment.StackTrace;
            int rebuilds = 0;
            for (int at = stack.IndexOf(".Rebuild(", StringComparison.Ordinal); at >= 0;
                at = stack.IndexOf(".Rebuild(", at + 1, StringComparison.Ordinal))
            {
                rebuilds++;
            }

            DeepestRebuild = Math.Max(DeepestRebuild, rebuilds);
            Count++;
            TableState.Loading = false;
        }
    }

    // Each row given at once was described at once, and its render asked for the next: one render inside another,
    // as deep as the rows it took to fill the table, until a long enough chain ran the stack out.
    [Test]
    public async Task RowsGivenAtOnceForEachAskAreDescribedAFewRendersDeepAtMost()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowAtATimeApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Count).IsGreaterThan(20);
        await Assert.That(app.DeepestRebuild).IsLessThanOrEqualTo(6);
    }

    // All forty rows are described at once in a tall window, so scrolling to the end shows no new rows and lays
    // nothing out: the ask, made after a layout, never came until something else rendered.
    [Test]
    public async Task ScrollingToTheEndOfRowsAllDescribedAsksForMore()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagedApp { Count = 40 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 500, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);

        ToTheEnd(host);
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("40");
    }

    // The table remembered the count it last asked at, and rows of something else as many as that, after the
    // table was emptied for them, asked for nothing.
    [Test]
    public async Task ATableEmptiedForOtherRowsAsksForMoreOfThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PagedApp { Count = 4 };
        using HeadlessHost host = Open(fonts, app);
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("4");

        app.Count = 0;
        app.TableState.Loading = false;
        app.TableState.MoreToLoad = false;
        app.Invalidate();
        host.Settle();
        app.Count = 4;
        app.TableState.MoreToLoad = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("4,4");
    }

    // A table as tall as its rows on a page that scrolls, below what the page shows at first, or (Sideways) in a strip
    // that scrolls sideways, past its right end.
    private sealed class PageTableApp : ComponentApp<int>
    {
        public readonly TableState TableState =
            new(new TableColumn("Order", 160)) { MoreToLoad = true, FitRows = true };
        public readonly List<int> Asks = [];
        public bool Sideways;
        public int Count = 100;

        // In a pane 200 px tall that clips, the table moved (Translate) down this far, or laid out below the pane
        // and moved back up into it when negative.
        public float? Moved;

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            if (Moved is { } moved)
            {
                using (Column(id: 5).Width(400).Height(200).Clip().Label("Pane"))
                {
                    if (moved < 0)
                    {
                        Box(id: 2).Height(-moved).Width(10).Shrink(false);
                    }

                    using (Column(id: 6).Translate(0, moved))
                    {
                        Orders(CurrentUi, 3);
                    }
                }

                return;
            }

            if (Sideways)
            {
                using (Row(id: 4).Width(200).Height(300).Scroll(ScrollMode.Horizontal).Label("Strip"))
                {
                    Box(id: 2).Width(450).Height(10).Shrink(false);
                    Orders(CurrentUi, 3);
                }

                return;
            }

            using (Column(id: 1).Height(200).FillWidth().Scroll().Label("Page"))
            {
                Box(id: 2).Height(450).FillWidth();
                Orders(CurrentUi, 3);
            }
        }

        private void Orders(Ui<int> ui, int key)
        {
            using (Container<int> grid = ui.Table(TableState, Count, 1).Id(key).Width(300).Shrink(false)
                .Label("Orders"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (ui.TableRow(TableState, row))
                    {
                        ui.Text("Order").Id(1);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (TableState.Action == TableAction.LoadMore)
            {
                Asks.Add(TableState.Target);
            }
        }
    }

    // The table's last row on screen was counted from its own height, all its rows, and not the page's clip: a table
    // scrolled out of sight asked for more at once.
    [Test]
    public async Task ATableOnAPageAsksForMoreOnlyWhenThePageShowsItsEnd()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageTableApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);

        host.Wheel(200, 100, 0, 1200);
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);

        host.Wheel(200, 100, 0, 100_000);
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("100");
    }

    // Only the page's clip from above and below was counted: a table in a strip that scrolls sideways, past what the
    // strip shows, asked for more at once.
    [Test]
    public async Task ATablePastAStripsEndAsksForNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageTableApp { Sideways = true, Count = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);

        // Scrolled into sight, its four rows ask for more.
        host.Wheel(100, 100, 1000, 0);
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("4");
    }

    // The rows shown were found from where the table was laid out, not where it was moved to: a table moved out of a
    // pane's sight asked for more, and one laid out past the pane and moved into it never asked.
    [Test]
    public async Task ATableMovedOutOfAPanesSightAsksForNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageTableApp { Moved = 400, Count = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(app.Asks.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ATableMovedIntoAPanesSightAsksForMore()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PageTableApp { Moved = -400, Count = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join(",", app.Asks)).IsEqualTo("4");
    }
}
