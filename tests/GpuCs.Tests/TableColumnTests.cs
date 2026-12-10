using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A table's columns moved by their titles and fitted to what they show.
public class TableColumnTests
{
    private static HeadlessHost Open(TableApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });

    private static float Middle(SemanticNode node) => node.Bounds.X + (node.Bounds.Width / 2);

    [Test]
    public async Task DraggingATitleMovesItsColumnAndAClickStillSorts()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.MovableColumns = true;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        SemanticNode size = host.Find("Size", Role.ColumnHeader);
        float y = name.Bounds.Y + (name.Bounds.Height / 2);
        host.DragTo(Middle(size), y, name.Bounds.X + 10, y);
        host.Settle();

        await Assert.That(string.Join(",", app.TableState.ColumnOrder.ToArray())).IsEqualTo("1,0,2");
        await Assert.That(app.Last).IsEqualTo(TableAction.MoveColumn);
        await Assert.That(app.TableState.Target).IsEqualTo(1);
        await Assert.That(app.Sorts).IsEqualTo(0);

        // The title and the cells under it are both first now, the widths going with them.
        SemanticNode movedSize = host.Find("Size", Role.ColumnHeader);
        SemanticNode movedName = host.Find("Name", Role.ColumnHeader);
        await Assert.That(movedSize.Bounds.X).IsLessThan(movedName.Bounds.X);
        await Assert.That(movedSize.Bounds.Width).IsEqualTo(100f).Within(1f);
        await Assert.That(host.Find("0 KB").Bounds.X).IsLessThan(host.Find("file000000").Bounds.X);
        await Assert.That(host.Find("file000000").Bounds.X).IsGreaterThanOrEqualTo(movedName.Bounds.X);

        host.Advance(1);
        host.Click("Name", Role.ColumnHeader);
        host.Settle();
        await Assert.That(app.Sorts).IsEqualTo(1);
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task DraggingAGrowingColumnKeepsTheNextTitleOverItsCells()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.MovableColumns = true;
        app.TableState.Columns[0] = app.TableState.Columns[0] with { Share = 1 };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();

        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        float sizeTitleLeft = host.Find("Size", Role.ColumnHeader).Bounds.X;
        float sizeCellLeft = host.Find("0 KB", Role.TableCell).Bounds.X;
        float y = name.Bounds.Y + (name.Bounds.Height / 2);
        host.DragTo(Middle(name), y, Middle(name) + 24, y, release: false);
        host.Settle();

        await Assert.That(app.TableState.MovingColumnIndex).IsEqualTo(0);
        await Assert.That(host.Find("0 KB", Role.TableCell).Bounds.X).IsEqualTo(sizeCellLeft).Within(1f);
        await Assert.That(host.Find("Size", Role.ColumnHeader).Bounds.X).IsEqualTo(sizeTitleLeft).Within(1f);
    }

    [Test]
    public async Task AColumnMovedByTheAppIsShownWhereItWasPut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.MovableColumns = true;
        app.TableState.MoveColumn(2, 0);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(string.Join(",", app.TableState.ColumnOrder.ToArray())).IsEqualTo("2,0,1");
        float kind = host.Find("Kind", Role.ColumnHeader).Bounds.X;
        await Assert.That(kind).IsLessThan(host.Find("Name", Role.ColumnHeader).Bounds.X);
        await Assert.That(host.Find("file000000").Bounds.X).IsGreaterThanOrEqualTo(120f);
    }

    [Test]
    public async Task ADoubleClickOnATitlesEdgeFitsItsColumnToWhatItShows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        float edge = name.Bounds.X + name.Bounds.Width - 3;
        float y = name.Bounds.Y + (name.Bounds.Height / 2);
        host.Click(edge, y);
        host.Click(edge, y, clicks: 2);
        host.Settle();

        // "file000000" and the cell's padding, well under the 180 px it was made with.
        float fitted = app.TableState.Widths[0];
        await Assert.That(fitted).IsLessThan(140f);
        await Assert.That(fitted).IsGreaterThan(60f);
        await Assert.That(app.Last).IsEqualTo(TableAction.Resize);
        await Assert.That(app.Sorts).IsEqualTo(0);
        await Assert.That(host.Check()).IsEmpty();

        // Fitted again, it stays: it was the width its widest cell asks for.
        SemanticNode fittedName = host.Find("Name", Role.ColumnHeader);
        float fittedEdge = fittedName.Bounds.X + fittedName.Bounds.Width - 3;
        host.Advance(1);
        host.Click(fittedEdge, y);
        host.Click(fittedEdge, y, clicks: 2);
        host.Settle();
        await Assert.That(app.TableState.Widths[0]).IsEqualTo(fitted);

        // A press hides a tooltip until the pointer leaves: off the edge and back.
        host.PointerMove(fittedEdge, y + 100);
        host.Advance(1);
        host.PointerMove(fittedEdge, y);
        host.Advance(2);
        host.Settle();
        await Assert.That(app.Tree.TooltipText).IsEqualTo("Drag to resize; double-click to fit");
    }

    [Test]
    public async Task WithResetADoubleClickOnATitlesEdgePutsBackTheWidthItWasMadeWith()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.EdgeDoubleClick = EdgeDoubleClick.Reset;
        app.TableState.Widths[0] = 250;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        float edge = name.Bounds.X + name.Bounds.Width - 3;
        float y = name.Bounds.Y + (name.Bounds.Height / 2);
        host.Click(edge, y);
        host.Click(edge, y, clicks: 2);
        host.Settle();
        await Assert.That(app.TableState.Widths[0]).IsEqualTo(180f);
        await Assert.That(app.Last).IsEqualTo(TableAction.Resize);
        await Assert.That(app.Sorts).IsEqualTo(0);

        SemanticNode reset = host.Find("Name", Role.ColumnHeader);
        float resetEdge = reset.Bounds.X + reset.Bounds.Width - 3;
        host.PointerMove(resetEdge, y + 100);
        host.Advance(1);
        host.PointerMove(resetEdge, y);
        host.Advance(2);
        host.Settle();
        await Assert.That(app.Tree.TooltipText).IsEqualTo("Drag to resize; double-click to reset");
    }

    // Name pinned at the start and Kind at the end of a 400 px table in a 360 px window: Size scrolls between them,
    // clipped where they are, and what is under the pointer over Name is Name's cell, not Size's scrolled under it.
    [Test]
    public async Task PinnedColumnsStayPutWhileTheRestScrollUnderThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.ScrollSideways = true;
        app.TableState.PinnedAtStart = 1;
        app.TableState.PinnedAtEnd = 1;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 320, Fonts = fonts });
        host.Settle();
        RectF Bounds(int id) => host.Snapshot.TryGetBounds(id, out RectF bounds) ? bounds : default;
        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        int name = host.Find("file000000").VisualId;
        int size = host.Find("0 KB").VisualId;
        int nameTitle = host.Find("Name", Role.ColumnHeader).VisualId;
        int kindTitle = host.Find("Kind", Role.ColumnHeader).VisualId;
        int sizeTitle = host.Find("Size", Role.ColumnHeader).VisualId;
        int row = nodes[host.Find("file000000").Parent].VisualId;
        int kind = -1;
        foreach (SemanticNode node in nodes)
        {
            if (node.Name == "File" && node.Parent >= 0 && nodes[node.Parent].VisualId == row)
            {
                kind = node.VisualId;
            }
        }

        RectF nameAt = Bounds(name), sizeAt = Bounds(size), kindAt = Bounds(kind);
        RgbaImage before = host.Capture();

        await Assert.That(kindAt.Right).IsLessThanOrEqualTo(360f);
        await Assert.That(Bounds(kindTitle).X).IsEqualTo(kindAt.X);
        host.Wheel(210, 200, 120, 0);
        host.Settle();

        await Assert.That(Bounds(name).X).IsEqualTo(nameAt.X);
        await Assert.That(Bounds(nameTitle).X).IsEqualTo(nameAt.X);
        await Assert.That(Bounds(kind).X).IsEqualTo(kindAt.X);
        await Assert.That(Bounds(kindTitle).X).IsEqualTo(kindAt.X);
        float scrolled = sizeAt.X - Bounds(size).X;
        await Assert.That(scrolled).IsGreaterThan(20f);

        // The pinned titles look as they did, their text with them and Size's cut where they are.
        RgbaImage after = host.Capture();
        RectF header = Bounds(nameTitle);
        await Assert.That(Differing(before, after, header with { Width = nameAt.Width })).IsEqualTo(0);
        await Assert.That(Differing(before, after, header with { X = kindAt.X, Width = kindAt.Width })).IsEqualTo(0);

        // Size's cell now starts under Name's: there the pointer finds Name.
        float y = nameAt.Y + (nameAt.Height / 2);
        await Assert.That(host.Snapshot.HitTest(Bounds(size).X + 4, y)).IsEqualTo(name);
        await Assert.That(host.Snapshot.HitTest(nameAt.Right + 4, y)).IsEqualTo(size);
        host.Click("Kind", Role.ColumnHeader); // not sortable: nothing; a pinned title still takes its click
        host.Click("Name", Role.ColumnHeader);
        await Assert.That(app.Sorts).IsEqualTo(1);
    }

    // A title moved by a drag is made again where it lands: it is pinned, or clipped under the pins, as the one it
    // replaced was.
    [Test]
    public async Task ATitleMovedNextToAPinnedOneIsClippedUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.ScrollSideways = true;
        app.TableState.MovableColumns = true;
        app.TableState.PinnedAtStart = 1;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 320, Fonts = fonts });
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        SemanticNode kind = host.Find("Kind", Role.ColumnHeader);
        float y = name.Bounds.Y + (name.Bounds.Height / 2);
        host.DragTo(Middle(kind), y, name.Bounds.Right + 10, y);
        host.Settle();
        await Assert.That(string.Join(",", app.TableState.ColumnOrder.ToArray())).IsEqualTo("0,2,1");

        RectF title = host.Find("Name", Role.ColumnHeader).Bounds;
        RgbaImage before = host.Capture();
        host.Wheel(300, 200, 120, 0);
        host.Settle();
        RgbaImage after = host.Capture();
        await Assert.That(Differing(before, after, title)).IsEqualTo(0);
    }

    // A row of fields made at one place in a loop, one to a column, in a table whose columns the app moves.
    private sealed class FieldsApp : ComponentApp<int>
    {
        public readonly TableState TableState = new(new TableColumn("Alpha", 160), new TableColumn("Beta", 160));
        public readonly TextEditor[] Editors = [new TextEditor(), new TextEditor()];

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Container<int> grid = Table(TableState, 1, 1).Id(1).Label("Fields"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (TableRow(TableState, row))
                    {
                        for (int column = 0; column < Editors.Length; column++)
                        {
                            TextField(Editors[column], label: TableState.Columns[column].Header);
                        }
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // Columns the app moves (not dragged, so not MovableColumns) left the cells known by their place: the field
    // focused in Beta's place was Alpha's after the move, and what was typed went into Alpha.
    [Test]
    public async Task TypingInAFieldWhoseColumnTheAppMovedGoesOnIntoItsOwnField()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FieldsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        host.Click("Beta", Role.TextField);
        host.Settle();
        app.TableState.MoveColumn(1, 0);
        app.Invalidate();
        host.Settle();
        host.Type("x");
        host.Settle();
        await Assert.That(app.Editors[0].Text.ToString()).IsEqualTo("");
        await Assert.That(app.Editors[1].Text.ToString()).IsEqualTo("x");
    }

    // How many pixels in the box differ between the two pictures.
    private static int Differing(RgbaImage first, RgbaImage second, RectF box)
    {
        int differing = 0;
        for (int y = (int)box.Y; y < (int)box.Bottom; y++)
        {
            for (int x = (int)box.X; x < (int)box.Right; x++)
            {
                if (!first.Pixel(x, y).SequenceEqual(second.Pixel(x, y)))
                {
                    differing++;
                }
            }
        }

        return differing;
    }
}
