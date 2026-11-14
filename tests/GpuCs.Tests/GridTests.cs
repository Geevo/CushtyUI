using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>Grid layout: track sizes against hand-worked cases, placement, relayout scope, goldens and allocations.</summary>
public class GridTests
{
    private static readonly ColorF Cell = new(0.25f, 0.4f, 0.7f);

    private sealed class Fixture : IDisposable
    {
        public readonly SceneApp App;
        public readonly HeadlessHost Host;

        public Fixture(Action<Ui<Msg>> render, int w = 600, int h = 400, FontLibrary? fonts = null)
        {
            App = new SceneApp(render);
            Host = new HeadlessHost(App, new HeadlessOptions { Width = w, Height = h, Fonts = fonts, Render = false });
            Host.Settle();
        }

        public ElementTree<Msg> Tree => App.Tree;

        /// <summary>The bounds of the grid's child with <paramref name="key"/>, relative to the grid's top-left.</summary>
        public RectF Child(int key, int gridKey = 1)
        {
            int grid = Tree.FindChild(ElementTree<Msg>.RootVisualId, gridKey);
            RectF g = Tree.LayoutRect(grid), r = Tree.LayoutRect(Tree.FindChild(grid, key));
            return new RectF(r.X - g.X, r.Y - g.Y, r.Width, r.Height);
        }

        public RectF Grid(int gridKey = 1) => Tree.LayoutRect(Tree.FindChild(ElementTree<Msg>.RootVisualId, gridKey));

        public void Dispose() => Host.Dispose();
    }

    private static async Task Is(RectF r, float x, float y, float w, float h)
    {
        await Assert.That(r.X).IsEqualTo(x).Within(0.01f);
        await Assert.That(r.Y).IsEqualTo(y).Within(0.01f);
        await Assert.That(r.Width).IsEqualTo(w).Within(0.01f);
        await Assert.That(r.Height).IsEqualTo(h).Within(0.01f);
    }

    [Test]
    public async Task FixedAndFractionalColumnsShareTheWidth()
    {
        // 400 wide, gap 10: 100 fixed, then (400 - 100 - 20) = 280 split 1:2 = 93.33 and 186.67.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Width(400).Columns(Track.Px(100), Track.Fr(1), Track.Fr(2)).Gap(10).Begin())
                for (int i = 0; i < 6; i++)
                    ui.Box().Key(i).Height(30).Fill(Cell);
        });
        await Is(f.Child(0), 0, 0, 100, 30);
        await Is(f.Child(1), 110, 0, 93.333f, 30);
        await Is(f.Child(2), 213.333f, 0, 186.667f, 30);
        await Is(f.Child(3), 0, 40, 100, 30); // the fourth child starts the second row
        await Is(f.Child(5), 213.333f, 40, 186.667f, 30);
        await Is(f.Grid(), 0, 0, 400, 70);
    }

    [Test]
    public async Task AutoColumnsFitTheirWidestChild()
    {
        // Auto columns: max(40, 60) = 60 and max(70, 20) = 70; the fraction takes 300 - 130 - 2 × 8 = 154.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Width(300).Columns(Track.Auto, Track.Auto, Track.Fr(1)).Gap(8).Begin())
            {
                ui.Box().Key(0).Size(40, 20);
                ui.Box().Key(1).Size(70, 24);
                ui.Box().Key(2).Height(10); // stretches across its cell, keeps its height
                ui.Box().Key(3).Size(60, 12);
                ui.Box().Key(4).Size(20, 30);
                ui.Box().Key(5);
            }
        });
        await Is(f.Child(0), 0, 0, 40, 20);       // a fixed size keeps it, at the cell's start
        await Is(f.Child(1), 68, 0, 70, 24);
        await Is(f.Child(2), 146, 0, 154, 10);
        await Is(f.Child(4), 68, 32, 20, 30);
        await Is(f.Child(3), 0, 32, 60, 12);
        await Is(f.Child(5), 146, 32, 154, 30);   // row 0 is 24 tall, row 1 30: an auto size stretches to both
        await Is(f.Grid(), 0, 0, 300, 62);
    }

    [Test]
    public async Task ASpanningChildWidensTheAutoTracksItSpans()
    {
        // Singles 50 and 30; a 200 wide child across both with a 10 gap needs 200 - 80 - 10 = 110 more, 55 each.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Columns(Track.Auto, Track.Auto).Gap(10).Begin())
            {
                ui.Box().Key(0).Size(50, 10);
                ui.Box().Key(1).Size(30, 10);
                ui.Box().Key(2).Size(200, 10).CellSpan(2);
                ui.Box().Key(3).Height(5);
                ui.Box().Key(4).Height(5);
            }
        });
        await Is(f.Child(3), 0, 40, 105, 5);
        await Is(f.Child(4), 115, 40, 85, 5);
        await Is(f.Child(2), 0, 20, 200, 10);
        await Is(f.Grid(), 0, 0, 200, 45);
    }

    [Test]
    public async Task FractionalTracksSizedByContentKeepTheirRatio()
    {
        // An auto-width grid: a 310 wide child across 1fr and 2fr with a 10 gap asks 100 per fraction; a 120 wide
        // child alone in the 1fr column asks 120, which wins: 120 and 240, 370 in all.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Columns(Track.Fr(1), Track.Fr(2)).Gap(10).Begin())
            {
                ui.Box().Key(0).Size(310, 10).CellSpan(2);
                ui.Box().Key(1).Size(120, 10);
                ui.Box().Key(2).Height(10);
            }
        });
        await Is(f.Child(1), 0, 20, 120, 10);
        await Is(f.Child(2), 130, 20, 240, 10);
        await Is(f.Grid(), 0, 0, 370, 30);
    }

    [Test]
    public async Task CellsAreFilledRowByRowAroundPlacedOnes()
    {
        // Three columns; B sits at (1, 0). A two-wide auto child can't fit in row 0 around it, so it goes to row 1,
        // and the cursor never goes back: (0, 0) and (2, 0) stay empty. C follows A, D wraps to row 2.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Width(320).Columns(3).Rows(Track.Px(40)).Gap(10, 4).Begin())
            {
                ui.Box().Key(0).CellSpan(2).Height(20); // A
                ui.Box().Key(1).Cell(1, 0);             // B
                ui.Box().Key(2).Height(25);             // C
                ui.Box().Key(3).Height(15);             // D
                ui.Box().Key(4).Cell(0, 3, 3).Height(5); // E: a whole row of its own, past the rows given
            }
        });
        // Columns: (320 - 20) / 3 = 100 each. Rows: 40 given, then auto: 25 (A 20, C 25), 15, 5.
        await Is(f.Child(1), 110, 0, 100, 40);
        await Is(f.Child(0), 0, 44, 210, 20);
        await Is(f.Child(2), 220, 44, 100, 25);
        await Is(f.Child(3), 0, 73, 100, 15);
        await Is(f.Child(4), 0, 92, 320, 5);
        await Is(f.Grid(), 0, 0, 320, 97);
    }

    [Test]
    public async Task FixedAndFractionalRowsShareTheHeight()
    {
        // 300 tall with 10 padding and gap 6: 280 inside, 40 fixed, 30 auto, then (280 - 70 - 18) = 192 split 1:3.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Size(200, 300).Padding(10).Rows(Track.Px(40), Track.Auto, Track.Fr(1), Track.Fr(3)).Gap(6).Begin())
            {
                ui.Box().Key(0);
                ui.Box().Key(1).Height(30);
                ui.Box().Key(2);
                ui.Box().Key(3).Size(50, 20); // aligned to the start of its taller cell
            }
        });
        await Is(f.Child(0), 10, 10, 180, 40);
        await Is(f.Child(1), 10, 56, 180, 30);
        await Is(f.Child(2), 10, 92, 180, 48);
        await Is(f.Child(3), 10, 146, 50, 20);
    }

    [Test]
    public async Task AlignItemsCentresChildrenInTheirCells()
    {
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Grid().Key(1).Columns(Track.Px(100), Track.Px(60)).Rows(Track.Px(50)).AlignItems(Align.Center).Begin())
            {
                ui.Box().Key(0).Size(40, 10);
                ui.Box().Key(1).Size(20, 30).Fill(Cell);
            }
        });
        await Is(f.Child(0), 30, 20, 40, 10);
        await Is(f.Child(1), 120, 10, 20, 30);
    }

    [Test]
    public async Task ChangingOneCellRearrangesOnlyItsGrid()
    {
        string label = "Short";
        using FontLibrary fonts = Headless.BundledFonts();
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start).Gap(12);
            using (ui.Grid().Key(1).Columns(Track.Auto, Track.Fr(1)).Width(300).Gap(6).Begin())
                for (int i = 0; i < 4; i++)
                {
                    ui.Text(i == 2 ? label : "Name").Key(i * 2);
                    ui.Box().Key(i * 2 + 1).Height(20).Fill(Cell);
                }
            using (ui.Grid().Key(2).Columns(4).Width(300).Gap(4).Begin())
                for (int i = 0; i < 80; i++)
                    ui.Text("Cell").Key(i);
        }, fonts: fonts);
        RectF before = f.Child(3);
        label = "A much longer label";
        f.App.Rerender();
        f.Host.Pump();
        // The first grid's auto column widened; the second grid is below it and the same size, so none of its 81
        // nodes are arranged again: the root, the first grid and its 8 children are.
        await Assert.That(f.Child(3).X).IsGreaterThan(before.X);
        await Assert.That(f.Tree.LastArranged).IsLessThanOrEqualTo(10);
        await Assert.That(f.Tree.LastMeasured).IsLessThanOrEqualTo(3); // the label, its grid and the root
    }

    private static void Dashboard(Ui<Msg> ui)
    {
        ui.Root.Fill(new ColorF(0.93f, 0.94f, 0.96f)).Padding(12);
        var card = new ColorF(1, 1, 1);
        var ink = new ColorF(0.1f, 0.12f, 0.18f);
        var muted = new ColorF(0.45f, 0.48f, 0.55f);
        using (ui.Grid().Grow().Columns(Track.Px(90), Track.Auto, Track.Fr(1), Track.Fr(2)).Rows(Track.Auto, Track.Fr(1), Track.Px(48)).Gap(8).Begin())
        {
            using (ui.Row().CellSpan(4).Fill(new ColorF(0.2f, 0.3f, 0.55f)).Radius(6).Padding(8).Begin())
                ui.Text("Dashboard — a grid with fixed, auto and fractional tracks").FontSize(13).TextColor(ColorF.White);
            using (ui.Column().CellSpan(1, 2).Fill(card).Radius(6).Padding(8).Gap(6).Begin())
            {
                ui.Text("Inbox").FontSize(12).TextColor(ink);
                ui.Text("Sent").FontSize(12).TextColor(muted);
                ui.Text("Drafts").FontSize(12).TextColor(muted);
            }
            using (ui.Column().Fill(card).Radius(6).Padding(8).Begin())
                ui.Text("Auto column").FontSize(12).TextColor(ink);
            using (ui.Column().Fill(new ColorF(0.85f, 0.93f, 0.88f)).Radius(6).Padding(8).Begin())
                ui.Text("1 fr").FontSize(12).TextColor(ink);
            using (ui.Column().Fill(new ColorF(0.88f, 0.9f, 0.98f)).Radius(6).Padding(8).Begin())
                ui.Text("2 fr").FontSize(12).TextColor(ink);
            using (ui.Row().CellSpan(3).Fill(card).Radius(6).Padding(8).AlignItems(Align.Center).Begin())
                ui.Text("Footer spans three columns, 48 px tall").FontSize(12).TextColor(muted);
        }
    }

    [Test]
    public async Task ADashboardGridMatchesItsGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new SceneApp(Dashboard), new HeadlessOptions { Width = 480, Height = 260, Fonts = fonts });
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "grid");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ADashboardGridMatchesItsGoldenAtTwiceTheScale()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new SceneApp(Dashboard), new HeadlessOptions { Width = 480, Height = 260, Scale = 2, Fonts = fonts });
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "grid@2x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    private static long Measure(Action act)
    {
        using var _ = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task RelayingOutAGridAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int phase = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Grid().Key(1).Grow().Columns(Track.Auto, Track.Fr(1), Track.Px(60), Track.Fr(2)).Gap(4).Begin())
                for (int i = 0; i < 30; i++)
                {
                    ui.Text((phase + i) % 3 == 0 ? "A longer name" : "Name").Key(i * 4);
                    ui.Box().Key(i * 4 + 1).Height(8 + (phase + i) % 4 * 4).Fill(Cell);
                    ui.Box().Key(i * 4 + 2).Fill(Cell).CellSpan((phase + i) % 5 == 0 ? 2 : 1);
                    ui.Box().Key(i * 4 + 3).Height(10);
                }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        long worst = 0;
        for (int round = 0; round < 40; round++)
        {
            long bytes = Measure(() =>
            {
                phase++;
                app.Rerender();
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Pump();
            });
            if (round >= 20) worst = Math.Max(worst, bytes);
        }
        await Assert.That(app.Tree.LastArranged).IsGreaterThan(100);
        await Allocations.AssertNone(worst);
    }

    // Wrapping rows ------------------------------------------------------------------------------

    [Test]
    public async Task AWrappingRowBreaksIntoLinesAndTheGrowableItemTakesTheRestOfItsLine()
    {
        // 300 wide, gaps 10 along and 6 between lines: 100 + 10 + 100 fit, a third 100 doesn't (320).
        // Line two: 100, 100 and the growable box (at least 50: 270 fits), which takes the 30 left: 80 wide.
        float width = 300;
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Row().Key(1).Width(width).WrapItems().Gap(10, 6).AlignItems(Align.Start).Begin())
            {
                for (int i = 0; i < 4; i++) ui.Box().Key(i).Size(100, 20).Fill(Cell);
                ui.Box().Key(9).Grow().MinWidth(50).Height(30).Fill(Cell);
            }
        });
        await Is(f.Child(0), 0, 0, 100, 20);
        await Is(f.Child(1), 110, 0, 100, 20);
        await Is(f.Child(2), 0, 26, 100, 20);
        await Is(f.Child(3), 110, 26, 100, 20);
        await Is(f.Child(9), 220, 26, 80, 30);
        await Is(f.Grid(), 0, 0, 300, 56); // 20 + 6 + 30
        // Wider, it lays out again in fewer lines: 100 × 4 + 30 = 430 leaves the box 500 - 430 - 50 + 50 = 70.
        width = 500;
        f.App.Rerender();
        f.Host.Settle();
        await Is(f.Child(3), 330, 0, 100, 20);
        await Is(f.Child(9), 440, 0, 60, 30);
        await Is(f.Grid(), 0, 0, 500, 30);
    }

    [Test]
    public async Task AWrappingRowInARowShrinksToFitAndWraps()
    {
        // The outer row is 300: a fixed 100 and the wrapping row, which asks for 4 × 60 = 240 and gets 200.
        // Three fit a line; the fourth goes below.
        using var f = new Fixture(ui =>
        {
            ui.Root.AlignItems(Align.Start);
            using (ui.Row().Key(1).Width(300).AlignItems(Align.Start).Begin())
            {
                ui.Box().Key(1).Size(100, 10).Fill(Cell);
                using (ui.Row().Key(2).WrapItems().Begin())
                    for (int i = 0; i < 4; i++) ui.Box().Key(i).Size(60, 20).Fill(Cell);
            }
        });
        int outer = f.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = f.Tree.FindChild(outer, 2);
        RectF wrap = f.Tree.LayoutRect(inner);
        await Is(f.Child(2), 100, 0, 200, 40);
        RectF last = f.Tree.LayoutRect(f.Tree.FindChild(inner, 3));
        await Assert.That(last.X - wrap.X).IsEqualTo(0);
        await Assert.That(last.Y - wrap.Y).IsEqualTo(20);
        await Is(f.Grid(), 0, 0, 300, 40);
    }
}
