using GpuCs.Compositing;
using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Virtualised lists realise only the rows near the viewport.</summary>
public class VirtualListTests
{
    private const float Row = 40, ListHeight = 400; // 10 rows per page
    private const int Page = 10;

    // A foreach over the rows on screen walks First to End - 1, as the for loops it replaced did, and none when the
    // window is empty.
    [Test]
    public async Task AForeachWalksTheRowsOnScreen()
    {
        var walked = new List<int>();
        foreach (int row in new VirtualWindow(3, 7))
        {
            walked.Add(row);
        }

        await Assert.That(string.Join(",", walked)).IsEqualTo("3,4,5,6");

        int empty = 0;
        foreach (int row in new VirtualWindow(5, 5))
        {
            empty++;
        }

        await Assert.That(empty).IsEqualTo(0);
    }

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
        using (ui.Column().Id(7).Grow().Pad(0))   // nested, so identity paths are exercised
        {
            ui.Text("Header");                                   // a sibling with no id before the list
            using (var list = ui.Column().Id(1).Height(ListHeight).Virtualize(count, Row))
            {
                foreach (int item in list.RowsOnScreen)
                {
                    ui.Text($"Row {item}").Id(item).Fill(ColorF.White).HoverFill(ColorF.Black);
                }
            }
        }
    }

    // The list under a column keyed by a chained Key() in a using, with no Begin() to take the key again, and a
    // column with no key at all, known by its line.
    private static void DescribeUnderChainedKeys(Ui<Msg> ui, int count)
    {
        ui.Reset(400, 600);
        using (ui.Column().Id(7).Grow().Pad(0))
        {
            using (ui.Column().Grow())
            {
                ui.Text("Header");
                using (var list = ui.Column().Id(1).Height(ListHeight).Virtualize(count, Row))
                {
                    foreach (int index in list.RowsOnScreen)
                    {
                        ui.Text($"Row {index}").Id(index);
                    }
                }
            }
        }
    }

    // What UiApp.Rebuild does: describe again if the pass left a window stale.
    private static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, int count, double time) =>
        Pass(tree, ui, count, time, Describe);

    private static void Pass(
        ElementTree<Msg> tree, Ui<Msg> ui, int count, double time, Action<Ui<Msg>, int> describe)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            describe(ui, count);
            tree.Update(ui, time);
            if (!tree.VirtualWindowsStale)
            {
                break;
            }
        }
    }

    private static int ListId(ElementTree<Msg> tree) =>
        tree.FindChild(tree.FindChild(ElementTree<Msg>.RootVisualId, 7), 1);

    private static void Settle(Compositor compositor, ref double time)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (compositor.Tick(time) || i < 2); i++)
        {
            compositor.BuildScene(scene, time);
            time += 1 / 240.0;
        }

        compositor.BuildScene(scene, time);
    }

    // Scroll on the "render thread", then do what UiApp does on PresentationChanged.
    private static bool ScrollTo(ElementTree<Msg> tree, RecordingSink sink, int list, float dy, ref double time)
    {
        tree.Wheel(list, 0, dy, time);
        Settle(sink.Compositor, ref time);
        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, time);
        tree.SyncScrollOffsets(snapshot);
        return tree.VirtualWindowsStale;
    }

    [Test]
    public async Task HundredThousandRowsRealiseFourPagesAndScrollOverAll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        // At the top: no page above.
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(0, 3 * Page));
        await Assert.That(tree.NodeCount).IsLessThan(40);
        await Assert.That(sink.Count(CommandKind.SetScrollExtent) > 0).IsTrue();
        RectF listRect = tree.LayoutRect(list);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 29)).Y).IsEqualTo(listRect.Y + 29 * Row);
    }

    [Test]
    public async Task AListUnderAChainedKeyAndAnUnkeyedColumnGetsTheRowsScrolledTo()
    {
        // The builder took a column's path as it opened, before .Id(7), and that of one with no id by its position
        // where the tree goes by its line, so it asked for the window of a list the tree doesn't have and got the top
        // rows.
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0, DescribeUnderChainedKeys);
        int column = tree.FindChild(ElementTree<Msg>.RootVisualId, 7);
        int list = tree.FindChild(tree.ChildAt(column, 0), 1);
        double time = 0;
        await Assert.That(ScrollTo(tree, sink, list, 5 * ListHeight, ref time)).IsTrue();
        Pass(tree, ui, 100_000, time, DescribeUnderChainedKeys);
        await Assert.That(tree.RealisedRows(list)).IsEqualTo(new VirtualWindow(4 * Page, 8 * Page));
        await Assert.That(tree.VirtualWindowsStale).IsFalse();
    }

    [Test]
    public async Task ScrollingWithinAPageKeepsTheWindowAndCrossingOneShiftsIt()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 100_000, 0);
        int list = ListId(tree);
        double time = 0;
        await Assert.That(ScrollTo(tree, sink, list, 300, ref time)).IsFalse(); // still page 0

        await Assert.That(ScrollTo(tree, sink, list, 5 * ListHeight, ref time)).IsTrue(); // 2300 px: page 5
        Pass(tree, ui, 100_000, time);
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
        double time = 0;
        ScrollTo(tree, sink, list, 100_000 * Row, ref time); // to the end
        Pass(tree, ui, 100_000, time);
        await Assert.That(tree.RealisedRows(list).End).IsEqualTo(100_000);
        sink.Compositor.TryGetPresented(tree.FindChild(list, 99_999), time, out RectF last, out _);
        RectF listRect = tree.LayoutRect(list);
        await Assert.That(last.Bottom).IsEqualTo(listRect.Bottom); // the last row sits flush with the bottom edge

        // Scrolling is drawn at whole pixels, so a one-pixel nudge must move the row by exactly one, and leave it on
        // one.
        tree.Wheel(list, 0, -1, time);
        Settle(sink.Compositor, ref time);
        sink.Compositor.TryGetPresented(tree.FindChild(list, 99_999), time, out RectF nudged, out _);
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
        double time = 0;
        // Warm up: one round trip grows every pool (nodes, keys, text layouts, arenas) to its high-water mark.
        for (int i = 0; i < 2; i++)
        {
            ScrollTo(tree, sink, list, 6 * ListHeight, ref time);
            Pass(tree, ui, 100_000, time);
            ScrollTo(tree, sink, list, -6 * ListHeight, ref time);
            Pass(tree, ui, 100_000, time);
        }

        int creates = sink.Count(CommandKind.CreateVisual);
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            ScrollTo(tree, sink, list, 6 * ListHeight, ref time);
            using (NoGc.Region())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Pass(tree, ui, 100_000, time);
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }

            ScrollTo(tree, sink, list, -6 * ListHeight, ref time);
            using (NoGc.Region())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Pass(tree, ui, 100_000, time);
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
            using (ui.Column().Id(7).Grow().Pad(0))
            {
                ui.Text("Header");
                using (var listElement = ui.Column().Id(1).Height(800).Virtualize(1000, Row))
                {
                    foreach (int item in listElement.RowsOnScreen)
                    {
                        ui.Text($"Row {item}").Id(item);
                    }
                }
            }

            tree.Update(ui, 0);
            if (!tree.VirtualWindowsStale)
            {
                break;
            }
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
        double time = 0;
        ScrollTo(tree, sink, list, 50_000 * Row, ref time);
        Pass(tree, ui, 100_000, time);
        await Assert.That(tree.RealisedRows(list).First).IsGreaterThan(40_000);

        // The app's first render after the filter already describes the rows at the new end.
        Pass(tree, ui, 50, time);
        VirtualWindow window = tree.RealisedRows(list);
        await Assert.That(window.End).IsEqualTo(50);
        await Assert.That(window.First).IsLessThan(50 - Page); // the visible page is realised, not an empty window

        // The render thread jumps to the new end in one frame: no spring, no further re-renders.
        sink.Compositor.Tick(time);
        await Assert.That(sink.Compositor.IsAnimating).IsFalse();
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, time).Y)
            .IsEqualTo(50 * Row - ListHeight)
            .Within(0.01);
        var snapshot = new PresentationSnapshot();
        Settle(sink.Compositor, ref time);
        sink.Compositor.WriteSnapshot(snapshot, time);
        tree.SyncScrollOffsets(snapshot);
        await Assert.That(tree.VirtualWindowsStale).IsFalse();
    }

    [Test]
    public async Task FocusingARowThatScrollsInFocusesItOnceItIsThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ListApp(),
            new HeadlessOptions { Width = 400, Height = 480, Fonts = fonts });
        host.Settle();
        host.Click("Row 1", Role.Option);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 1");
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 99999");
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Row 0");
    }

    // A long virtual list whose rows take the focus; End on a row scrolls to the last row and focuses it.
    private sealed class ListApp : ComponentApp<SubMsg>
    {
        private const int Rows = 100_000;
        private readonly KeyState _key = new();
        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20);
            using var list = Column()
                .Id("list")
                .Height(400)
                .Virtualize(Rows, 40)
                .Scrollbars()
                .Role(Role.List)
                .Label("Rows");
            foreach (int item in list.RowsOnScreen)
            {
                Text($"Row {item}")
                    .Id(1000 + item)
                    .Height(40)
                    .OnKey(_key, new SubMsg(1, item))
                    .Focusable()
                    .Role(Role.Option)
                    .Label($"Row {item}");
            }
        }
        protected override void Update(UiContext ui, SubMsg message)
        {
            int to = _key.Is(Keys.End) ? Rows - 1 : _key.Is(Keys.Home) ? 0 : -1;
            if (to < 0)
            {
                _key.Handled = false;
                return;
            }

            ScrollToRow("list", to);
            Focus(1000 + to);
        }
    }

    [Test]
    public async Task AListOpenAsItsMadeGivesTheRowsOnScreenAsBeginDoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsOnScreenApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(app.Nested.First).IsEqualTo(0);
        await Assert.That(app.Nested.End).IsGreaterThan(9);
        await Assert.That(app.Nested.End).IsLessThan(RowsOnScreenApp.Count);
        await Assert.That((app.Nested.First, app.Nested.End)).IsEqualTo((app.Begun.First, app.Begun.End));
        await Assert.That(app.Nested.ViewportSize).IsEqualTo(300f);
        await Assert.That(app.Refused).Contains("before anything else goes in it");

        // Scrolled the same way, each list's own scroll, they move to the same rows.
        host.Wheel(100, 150, 0, 600);
        host.Wheel(300, 150, 0, 600);
        host.Settle();
        await Assert.That(app.Nested.First).IsGreaterThan(0);
        await Assert.That((app.Nested.First, app.Nested.End)).IsEqualTo((app.Begun.First, app.Begun.End));
    }

    [Test]
    public async Task HeadedRowsGetTheirHeadingsRoomAndTheRestMoveDown()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        int[] headed = EveryTenth(1000);
        Pass(tree, ui, 1000, headed, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        RectF listRect = tree.LayoutRect(list);

        RectF first = tree.LayoutRect(tree.FindChild(list, 0));
        // A heading's room above row 0.
        await Assert.That(first).IsEqualTo(new RectF(listRect.X, listRect.Y, listRect.Width, Row + Heading));
        RectF ninth = tree.LayoutRect(tree.FindChild(list, 9));
        await Assert.That(ninth.Y).IsEqualTo(listRect.Y + Heading + 9 * Row);
        await Assert.That(ninth.Height).IsEqualTo(Row);
        RectF tenth = tree.LayoutRect(tree.FindChild(list, 10));
        await Assert.That(tenth.Y).IsEqualTo(listRect.Y + Heading + 10 * Row); // its own heading is inside its slot
        await Assert.That(tenth.Height).IsEqualTo(Row + Heading);

        // Deep in the list, the window holds the rows at the offset, headings counted.
        double time = 0;
        float top = 500 * Row + 50 * Heading; // row 500's top: 50 headings above it
        ScrollTo(tree, sink, list, top, ref time);
        Pass(tree, ui, 1000, headed, time);
        VirtualWindow window = tree.RealisedRows(list);
        await Assert.That(window.First).IsLessThanOrEqualTo(500);
        await Assert.That(window.End).IsGreaterThan(510);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 500)).Y - listRect.Y).IsEqualTo(top); // content space
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, time).Y).IsEqualTo(top).Within(0.5);

        // The end is reachable: the extent counts every heading.
        ScrollTo(tree, sink, list, 1_000_000, ref time);
        Pass(tree, ui, 1000, headed, time);
        await Assert.That(tree.RealisedRows(list).End).IsEqualTo(1000);
        await Assert.That((double)sink.Compositor.GetScrollOffset(list, time).Y)
            .IsEqualTo(1000 * Row + 100 * Heading - ListHeight)
            .Within(0.5);
    }

    private static int[] EveryTenth(int count)
    {
        var rows = new int[(count + 9) / 10];
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i] = i * 10;
        }

        return rows;
    }

    [Test]
    public async Task ChangingTheHeadingsMovesTheRows()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        int[] headed = [0, 5];
        Pass(tree, ui, 50, headed, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        float y6 = tree.LayoutRect(tree.FindChild(list, 6)).Y;
        headed[1] = 7; // the same array, changed in place: the list kept a copy, so it sees the change
        Pass(tree, ui, 50, headed, 0);
        await Assert.That(tree.LayoutRect(tree.FindChild(list, 6)).Y).IsEqualTo(y6 - Heading);
    }

    internal static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, int count, int[] headed, double time)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            Describe(ui, count, headed);
            tree.Update(ui, time);
            if (!tree.VirtualWindowsStale)
            {
                break;
            }
        }
    }

    // ---- Rows with headings (VirtualHeaders) ----------------------------------------------------------------------

    private const float Heading = 30;

    internal static void Describe(Ui<Msg> ui, int count, int[] headed)
    {
        ui.Reset(400, 600);
        using var list = ui.Column()
            .Id(1)
            .Height(ListHeight)
            .Virtualize(count, Row)
            .VirtualHeaders(headed, headed.Length, Heading);
        foreach (int item in list.RowsOnScreen)
        {
            ui.Text($"Row {item}").Id(item);
        }
    }
}

/// <summary>
/// Two lists of a thousand rows side by side, one open as it's made and asked for its rows on screen, the other
/// opened by Begin() the old way: both describe the same rows.
/// </summary>
internal sealed class RowsOnScreenApp : ComponentApp
{
    public const int Count = 1000;
    public const float RowHeight = 30;
    public VirtualWindow Nested;
    public VirtualWindow Begun;
    public string? Refused;

    protected override void Render()
    {
        using (Row(id: 1).Height(300).FillWidth())
        {
            using (Container<Command> list = Column(id: 1).Share().Scrollbars()
                .Virtualize(Count, RowHeight))
            {
                VirtualWindow rows = list.RowsOnScreen;
                Nested = rows;
                foreach (int row in rows)
                {
                    Text("Nested row", id: row).Height(RowHeight);
                }
            }

            using (Container<Command> listElement = Column(id: 2).Share().Scrollbars()
                .Virtualize(Count, RowHeight))
            {
                VirtualWindow rows = listElement.RowsOnScreen;
                Begun = new VirtualWindow(rows.First, rows.End);
                foreach (int row in rows)
                {
                    Text("Begun row", id: row).Height(RowHeight);
                }
            }

            using (Container<Command> late = Column(id: 3).Share().Virtualize(Count, RowHeight))
            {
                Text("Already in it", id: -1);
                try
                {
                    _ = late.RowsOnScreen;
                }
                catch (InvalidOperationException error)
                {
                    Refused = error.Message;
                }
            }
        }
    }
}
