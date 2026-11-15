using GpuCs.Compositing;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>virtualised lists realise only the rows near the viewport.</summary>
public class VirtualListTests
{
    private const float Row = 40, ListHeight = 400; // 10 rows per page
    private const int Page = 10;

    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        return (tree, ui, sink);
    }

    private static void Describe(Ui<Msg> ui, int count)
    {
        ui.Reset(400, 600);
        using (ui.Column().Key(7).Grow().Padding(0).Begin())   // nested, so identity paths are exercised
        {
            ui.Text("Header");                                   // unkeyed sibling before the list
            using (var rows = ui.Column().Key(1).Height(ListHeight).Virtualize(count, Row).Begin())
                for (int i = rows.First; i < rows.End; i++)
                    ui.Text($"Row {i}").Key(i).Fill(ColorF.White).HoverFill(ColorF.Black);
        }
    }

    // What UiApp.Rebuild does: describe again if the pass left a window stale.
    private static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, int count, double t)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            Describe(ui, count);
            tree.Update(ui, t);
            if (!tree.VirtualWindowsStale) break;
        }
    }

    private static int ListId(ElementTree<Msg> tree) => tree.FindChild(tree.FindChild(ElementTree<Msg>.RootVisualId, 7), 1);

    private static void Settle(Compositor c, ref double t)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (c.Tick(t) || i < 2); i++)
        {
            c.BuildScene(scene, t);
            t += 1 / 240.0;
        }
        c.BuildScene(scene, t);
    }

    // Scroll on the "render thread", then do what UiApp does on PresentationChanged.
    private static bool ScrollTo(ElementTree<Msg> tree, RecordingSink sink, int list, float dy, ref double t)
    {
        tree.Wheel(list, 0, dy, t);
        Settle(sink.Compositor, ref t);
        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, t);
        tree.SyncScrollOffsets(snapshot);
        return tree.VirtualWindowsStale;
    }

    [Test]
    public async Task HundredThousandRowsRealiseFourPagesAndScrollOverAll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(0, 3 * Page)); // at the top: no page above
        await Assert.That(tree.NodeCount).IsLessThan(40);
        await Assert.That(sink.Count(CommandKind.SetScrollExtent) > 0).IsTrue();
        RectF listRect = tree.LayoutRect(list);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 29)).Y).IsEqualTo(listRect.Y + 29 * Row);
    }

    [Test]
    public async Task ScrollingWithinAPageKeepsTheWindowAndCrossingOneShiftsIt()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        double t = 0;
        await Assert.That(ScrollTo(tree, sink, list, 300, ref t)).IsFalse(); // still page 0

        await Assert.That(ScrollTo(tree, sink, list, 5 * ListHeight, ref t)).IsTrue(); // 2300 px: page 5
        Pass(tree, ui, 100_000, t);
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(4 * Page, 8 * Page));
        await Assert.That(tree.VirtualWindowsStale).IsFalse();
        RectF listRect = tree.LayoutRect(list);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 57)).Y).IsEqualTo(listRect.Y + 57 * Row);
        await Assert.That(tree.FindChild(list, 0)).IsEqualTo(-1); // scrolled out and released
        await Assert.That(tree.NodeCount).IsLessThan(50);
    }

    [Test]
    public async Task RowsFarDownArePresentedAtExactPixels()
    {
        // 100,000 rows put the last ones 4 million px down, where a float scroll offset resolves to 0.5 px.
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        double t = 0;
        ScrollTo(tree, sink, list, 100_000 * Row, ref t); // to the end
        Pass(tree, ui, 100_000, t);
        await Assert.That(tree.RealisedRows(list).End).IsEqualTo(100_000);
        sink.Compositor.TryGetPresented(tree.FindChild(list, 99_999), t, out RectF last, out _);
        RectF listRect = tree.LayoutRect(list);
        await Assert.That(last.Bottom).IsEqualTo(listRect.Bottom); // the last row sits flush with the bottom edge

        // Scrolling is drawn at whole pixels, so a one-pixel nudge must move the row by exactly one, and leave it on one.
        tree.Wheel(list, 0, -1, t);
        Settle(sink.Compositor, ref t);
        sink.Compositor.TryGetPresented(tree.FindChild(list, 99_999), t, out RectF nudged, out _);
        await Assert.That(nudged.Y - last.Y).IsEqualTo(1f);
        await Assert.That(nudged.Y).IsEqualTo(MathF.Round(nudged.Y));
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task ShiftingTheWindowAllocatesNothingOnceWarm()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        double t = 0;
        // Warm up: one round trip grows every pool (nodes, keys, text layouts, arenas) to its high-water mark.
        for (int i = 0; i < 2; i++)
        {
            ScrollTo(tree, sink, list, 6 * ListHeight, ref t);
            Pass(tree, ui, 100_000, t);
            ScrollTo(tree, sink, list, -6 * ListHeight, ref t);
            Pass(tree, ui, 100_000, t);
        }
        int creates = sink.Count(CommandKind.CreateVisual);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            ScrollTo(tree, sink, list, 6 * ListHeight, ref t);
            using (NoGc.Region())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Pass(tree, ui, 100_000, t);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            ScrollTo(tree, sink, list, -6 * ListHeight, ref t);
            using (NoGc.Region())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Pass(tree, ui, 100_000, t);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
        await Assert.That(sink.Count(CommandKind.CreateVisual)).IsGreaterThan(creates); // rows really were swapped
        await Allocations.AssertNone(allocated);
    }

    [Test]
    public async Task ResizingTheListMakesTheWindowStale()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 1000, 0);
        int list = ListId(tree);
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(0, 3 * Page));
        // Taller list (fixed height changed by the app): page = 20 rows.
        for (int pass = 0; pass < 2; pass++)
        {
            ui.Reset(400, 1000);
            using (ui.Column().Key(7).Grow().Padding(0).Begin())
            {
                ui.Text("Header");
                using (var rows = ui.Column().Key(1).Height(800).Virtualize(1000, Row).Begin())
                    for (int i = rows.First; i < rows.End; i++) ui.Text($"Row {i}").Key(i);
            }
            tree.Update(ui, 0);
            if (!tree.VirtualWindowsStale) break;
        }
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(0, 60));
    }
    [Test]
    public async Task ShrinkingTheListWhileScrolledDeepSnapsToTheNewEnd()
    {
        // Regression: a filter dropped 100,000 rows to 50 while scrolled near row 50,000. The offset
        // sprang back across ~2M px and the app re-rendered for every page it passed, showing nothing.
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        double t = 0;
        ScrollTo(tree, sink, list, 50_000 * Row, ref t);
        Pass(tree, ui, 100_000, t);
        await Assert.That(tree.RealisedRows(list).First).IsGreaterThan(40_000);

        // The app's first render after the filter already describes the rows at the new end.
        Pass(tree, ui, 50, t);
        VirtualWindow w = tree.RealisedRows(list);
        await Assert.That(w.End).IsEqualTo(50);
        await Assert.That(w.First).IsLessThan(50 - Page); // the visible page is realised, not an empty window

        // The render thread jumps to the new end in one frame: no spring, no further re-renders.
        sink.Compositor.Tick(t);
        await Assert.That(sink.Compositor.IsAnimating).IsFalse();
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, t).Y).IsEqualTo(50 * Row - ListHeight).Within(0.01);
        var snapshot = new PresentationSnapshot();
        Settle(sink.Compositor, ref t);
        sink.Compositor.WriteSnapshot(snapshot, t);
        tree.SyncScrollOffsets(snapshot);
        await Assert.That(tree.VirtualWindowsStale).IsFalse();
    }
}
