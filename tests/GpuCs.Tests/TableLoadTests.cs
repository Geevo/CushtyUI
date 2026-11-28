using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class TableLoadTests
{
    // A list read a page at a time: rows come only when the app adds them, so what shows while they're fetched can be
    // looked at first.
    internal sealed class PagedApp : UiApp<int>
    {
        public const int Changed = 1, Arrive = 2;
        public const int Page = 100, Last = 300;

        public readonly TableState Table = new(new TableColumn("Order", 160), new TableColumn("Customer", 200))
        {
            MoreToLoad = true,
        };

        public int Count = Page;
        public readonly List<int> Asks = [];
        public int MostDescribed = -1;

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ChildScope<int> rows = ui.Table(Table, Count, Changed).Key(1).Label("Orders").Begin())
            {
                for (int row = rows.First; row < rows.End; row++)
                {
                    MostDescribed = Math.Max(MostDescribed, row);
                    using (ui.TableRow(Table, row).Begin())
                    {
                        ui.Text("Order").Key(1);
                        ui.Text("Customer").Key(2);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (message == Changed && Table.Action == TableAction.LoadMore)
            {
                Asks.Add(Table.Target);
            }
            else if (message == Arrive)
            {
                Count = Math.Min(Count + Page, Last);
                Table.MoreToLoad = Count < Last;
                Table.Loading = false;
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
        await Assert.That(app.Table.Loading).IsTrue();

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
        await Assert.That(app.Table.MoreToLoad).IsFalse();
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
}
