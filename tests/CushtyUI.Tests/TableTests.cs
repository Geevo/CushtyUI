using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public readonly record struct TableMsg(int Kind);

internal sealed class TableApp : App<TableMsg>
{
    public const int Width = 480, Height = 320;
    public readonly TableState TableState = new(
        new TableColumn("Name", 180),
        new TableColumn("Size", 100, Align: TextAlign.End),
        new TableColumn("Kind", 120, Sortable: false));
    public const int Rows = 100_000;
    public int Count = Rows;
    public int Sorts, Resizes, Activated = -1;
    public TableAction Last;
    public int FocusOnActivate = -1; // an Enter opens a folder: the app chooses this row of what it lists
    public ElementTree<TableMsg> AppTree => Tree;

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Row().Id(1).Pad(8))
        {
            Button("Before", new TableMsg(9)).Id(1);
        }

        using (Container<TableMsg> grid = Table(TableState, Count, new TableMsg(1)).Id(2).Label("Files"))
        {
            foreach (int row in grid.RowsOnScreen)
            {
                using (TableRow(TableState, row))
                {
                    Text(Name(row)).Id(1);
                    Text(Size(row)).Id(2);
                    Text("File").Id(3);
                }
            }
        }
    }

    public static string Name(int index) => NameCache[index] ??= $"file{index:000000}";
    public static string Size(int index) => SizeCache[index] ??= $"{index % 977} KB";
    private static readonly string?[] NameCache = new string?[100_000], SizeCache = new string?[100_000];

    protected override void Update(UiContext ctx, TableMsg msg)
    {
        if (msg.Kind != 1)
        {
            return;
        }

        Last = TableState.Action;
        if (TableState.Action == TableAction.Sort)
        {
            Sorts++;
        }

        if (TableState.Action == TableAction.Resize)
        {
            Resizes++;
        }

        if (TableState.Action == TableAction.Activate)
        {
            Activated = TableState.Target;
            if (FocusOnActivate >= 0)
            {
                TableState.ClearSelection();
                TableState.Select(FocusOnActivate);
                TableState.FocusRow = FocusOnActivate;
                TableState.Anchor = FocusOnActivate;
            }
        }
    }
}

// A table keyed by name: a button selects its last row, scrolls to it and focuses the table, as a page's type-ahead
// would.
internal sealed class KeyedTableApp : App<TableMsg>
{
    public const int Rows = 500;
    public readonly TableState TableState = new(new TableColumn("Name", 200), new TableColumn("Size", 100));

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        Button("Last", new TableMsg(2)).Id("last");
        using (Container<TableMsg> grid = Table(TableState, Rows, new TableMsg(1)).Id("files").Label("Files"))
        {
            foreach (int row in grid.RowsOnScreen)
            {
                using (TableRow(TableState, row))
                {
                    Text(TableApp.Name(row)).Id(1);
                    Text(TableApp.Size(row)).Id(2);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, TableMsg msg)
    {
        if (msg.Kind != 2)
        {
            return;
        }

        TableState.ClearSelection();
        TableState.Select(Rows - 1);
        TableState.FocusRow = Rows - 1;
        ScrollToRow("files", Rows - 1);
        Focus("files");
    }
}

// A table of 300 fruit, sixty of each, that selects a row by the name typed on it.
internal sealed class TypeAheadTableApp : App<TableMsg>
{
    public const int Rows = 300;
    private static readonly string[] Fruit = ["apple", "banana", "cherry", "citrus", "date"];
    private static readonly string[] Names = [.. Enumerable.Range(0, Rows).Select(row => $"{Fruit[row / 60]} {row}")];
    public readonly TableState TableState = new(new TableColumn("Name", 200), new TableColumn("Size", 100));
    public readonly List<TableAction> Actions = [];
    public int Heard;

    public TypeAheadTableApp()
    {
        TableState.TypeAhead = row => Names[row];
    }

    public static string Name(int row) => Names[row];

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Container<TableMsg> grid = Table(TableState, Rows, new TableMsg(1)).Id("fruit").Label("Fruit"))
        {
            foreach (int row in grid.RowsOnScreen)
            {
                using (TableRow(TableState, row))
                {
                    Text(Names[row]).Id(1);
                    Text(TableApp.Size(row)).Id(2);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, TableMsg msg)
    {
        Heard++;
        Actions.Add(TableState.Action);
    }
}

// A table whose odd rows are striped with a fill of the page's own.
internal sealed class StripedTableApp : App<TableMsg>
{
    public readonly TableState TableState = new(new TableColumn("Name", 200), new TableColumn("Size", 100));

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Container<TableMsg> grid = Table(TableState, 20, new TableMsg(1)).Id("files").Label("Files"))
        {
            foreach (int row in grid.RowsOnScreen)
            {
                ColorF? stripe = row % 2 == 1 ? Colors.Accent : null;
                using (TableRow(TableState, row).Fill(stripe))
                {
                    Text(TableApp.Name(row)).Id(1);
                    Text(TableApp.Size(row)).Id(2);
                }
            }
        }
    }

    protected override void Update(UiContext ctx, TableMsg msg)
    {
    }
}

// Six columns wider than the window, some with minimums near their widths, as a file search's are.
internal sealed class NarrowTableApp : App<TableMsg>
{
    public const int Width = 560;
    public readonly TableState TableState = new(
        new TableColumn("Name", 300, 120),
        new TableColumn("Location", 220, 64),
        new TableColumn("Size", 96, 60),
        new TableColumn("Packed", 96, 60),
        new TableColumn("Modified", 168, 90),
        new TableColumn("Type", 160, 70));

    protected override void Render()
    {
        Root.Fill(Colors.Background);
        using (Container<TableMsg> grid = Table(TableState, 3, new TableMsg(1)).Id("found").Label("Found"))
        {
            foreach (int row in grid.RowsOnScreen)
            {
                using (TableRow(TableState, row))
                {
                    for (int column = 0; column < 6; column++)
                    {
                        Text("x").Id(column);
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ctx, TableMsg msg)
    {
    }
}

public class TableTests
{
    private static HeadlessHost Open(TableApp app, FontLibrary fonts, float scale = 1) =>
        new(app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Scale = scale, Fonts = fonts });

    private static SemanticNode Row(HeadlessHost host, int index)
    {
        SemanticNode cell = host.Find(TableApp.Name(index), Role.TableCell);
        return host.Semantics()[cell.Parent];
    }

    private static void ClickRow(HeadlessHost host, int index, KeyModifiers mods = KeyModifiers.None, byte clicks = 1)
    {
        SemanticNode row = Row(host, index);
        host.Click(row.Bounds.X + 40, row.Bounds.Y + row.Bounds.Height / 2, mods, clicks);
        host.Settle();
    }

    [Test]
    public async Task HeadersSortAndCellsTakeTheirColumnsWidths()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        await Assert.That(name.Bounds.Width).IsEqualTo(180f);
        await Assert.That(host.Find("Files", Role.Table).Role).IsEqualTo(Role.Table);
        SemanticNode cell = host.Find(TableApp.Name(0), Role.TableCell);
        await Assert.That(cell.Bounds.Width).IsEqualTo(180f);
        await Assert.That(host.Find(TableApp.Size(0), Role.TableCell).Bounds.X).IsEqualTo(cell.Bounds.X + 180);

        host.Click("Size", Role.ColumnHeader);
        host.Settle();
        await Assert.That(app.TableState.SortColumn).IsEqualTo(1);
        await Assert.That(app.TableState.SortDescending).IsFalse();
        await Assert.That(host.Find("Size", Role.ColumnHeader).Description).IsEqualTo("sorted ascending");
        host.Click("Size", Role.ColumnHeader);
        host.Settle();
        await Assert.That(app.TableState.SortDescending).IsTrue();
        host.Click("Kind", Role.ColumnHeader); // not sortable
        host.Settle();
        await Assert.That(app.TableState.SortColumn).IsEqualTo(1);
        await Assert.That(app.Sorts).IsEqualTo(2);
    }

    [Test]
    public async Task ClicksSelectCtrlTogglesShiftExtendsAndADoubleClickActivates()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        ClickRow(host, 1);
        await Assert.That(app.TableState.IsSelected(1)).IsTrue();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(Row(host, 1).Is(SemanticState.Selected)).IsTrue();
        await Assert.That(Row(host, 1).Is(SemanticState.Focused)).IsTrue();
        ClickRow(host, 4, KeyModifiers.Shift);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(4);
        ClickRow(host, 2, KeyModifiers.Ctrl);
        await Assert.That(app.TableState.IsSelected(2)).IsFalse();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        ClickRow(host, 6);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        ClickRow(host, 6, clicks: 2);
        await Assert.That(app.Activated).IsEqualTo(6);
    }

    // An app that opened a folder on Enter and set FocusRow to its first row left the focus on the row element of
    // the row it was on, so Down went on from there.
    [Test]
    public async Task TheFocusGoesWhereTheAppSetsFocusRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp { FocusOnActivate = 0 };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        ClickRow(host, 3);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Activated).IsEqualTo(3);
        await Assert.That(Row(host, 0).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(Row(host, 3).Is(SemanticState.Focused)).IsFalse();
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(1);
        await Assert.That(app.TableState.IsSelected(1)).IsTrue();
    }

    [Test]
    public async Task KeysMoveExtendSelectAllAndReachTheLastOfAHundredThousandRows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(Row(host, 0).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(1);
        await Assert.That(app.TableState.IsSelected(1)).IsTrue();
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        host.Key(Keys.Down, KeyModifiers.Ctrl); // moves without selecting
        host.Key(Keys.Space, KeyModifiers.Ctrl); // and adds that row
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(4);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(4);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(100_000);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(99_999);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        SemanticNode last = Row(host, 99_999);
        await Assert.That(last.Is(SemanticState.Focused)).IsTrue();
        await Assert.That(last.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(last.Bounds.Bottom).IsLessThanOrEqualTo(TableApp.Height);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Activated).IsEqualTo(99_999);
    }

    [Test]
    public async Task DraggingATitlesEdgeResizesItsColumn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        float edge = name.Bounds.X + name.Bounds.Width - 3, y = name.Bounds.Y + name.Bounds.Height / 2;
        host.PointerMove(edge, y);
        await Assert.That(host.TextInput.Cursor).IsEqualTo(PointerCursor.ResizeHorizontal);
        host.PointerDown(edge, y);
        host.PointerMove(edge + 40, y);
        host.Settle();
        await Assert.That(app.TableState.Widths[0]).IsEqualTo(220f);
        host.PointerMove(edge - 400, y); // not under the minimum
        host.PointerUp(edge - 400, y);
        host.Settle();
        await Assert.That(app.TableState.Widths[0]).IsEqualTo(40f);
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(40f);
        await Assert.That(host.Find(TableApp.Name(0), Role.TableCell).Bounds.Width).IsLessThanOrEqualTo(40f);
        await Assert.That(app.Resizes).IsGreaterThan(0);
        await Assert.That(app.Sorts).IsEqualTo(0); // the edge isn't the title
    }

    // The edge of a column right of one that fills the table stays under the pointer: that one narrows as it widens,
    // moving its left edge left, and the width is from the press, so it doesn't run away, held still or moved.
    [Test]
    public async Task AColumnsEdgeRightOfAGrowingOneStaysUnderThePointer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.Columns[0] = app.TableState.Columns[0] with { Share = 1 };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode size = host.Find("Size", Role.ColumnHeader);
        float edge = size.Bounds.X + size.Bounds.Width - 3, y = size.Bounds.Y + size.Bounds.Height / 2;
        float width = app.TableState.Widths[1];
        host.PointerMove(edge, y);
        host.PointerDown(edge, y);
        foreach (int by in (int[])[8, 48, 68, 20])
        {
            host.PointerMove(edge + by, y);
            host.Settle();
            for (int frame = 0; frame < 5; frame++)
            {
                host.Advance(1.0 / 60);
            }

            await Assert.That(app.TableState.Widths[1]).IsEqualTo(width + by).Within(1);
        }

        host.PointerUp(edge + 20, y);
        host.Settle();
        await Assert.That(app.TableState.Widths[1]).IsEqualTo(width + 20).Within(1);
    }

    // Narrower than its columns (400 px in a 300 px window), a table with ScrollSideways scrolls its rows sideways and
    // its header moves with them on every frame, not a frame behind. Without it, nothing scrolls sideways.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASidewaysTableKeepsItsHeaderOverItsColumnsWhileItScrolls(bool sideways)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.ScrollSideways = sideways;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 320, Fonts = fonts });
        host.Settle();
        float Left(int id) => host.Snapshot.TryGetBounds(id, out RectF bounds) ? bounds.X : float.NaN;
        int title = host.Find("Kind", Role.ColumnHeader).VisualId;
        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        int row = Row(host, 0).VisualId, cell = -1;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Name == "File" && nodes[i].Parent >= 0 && nodes[nodes[i].Parent].VisualId == row)
            {
                cell = nodes[i].VisualId;
                break;
            }
        }

        await Assert.That(cell).IsGreaterThan(0);
        float start = Left(title);
        await Assert.That(Left(cell)).IsEqualTo(start);
        host.Wheel(150, 200, 120, 0);
        for (int frame = 0; frame < 30; frame++)
        {
            host.Advance(1.0 / 60);
            await Assert.That(Left(cell)).IsEqualTo(Left(title));
        }

        host.Settle();
        if (sideways)
        {
            await Assert.That(Left(title)).IsLessThan(start);
            await Assert.That(Left(cell)).IsEqualTo(Left(title));
            host.Click("Name", Role.ColumnHeader); // a title still takes its click where it is drawn
            await Assert.That(app.Sorts).IsEqualTo(1);
        }
        else
        {
            await Assert.That(Left(title)).IsEqualTo(start);
        }
    }

    // A members table was built by hand because ui.Table's rows were 28 px, too short for a
    // name over an email, it filled its parent and so collapsed to one row in a card, and its rows selected on click
    // where each held its own buttons. A table on a page is as tall as its rows, of the height asked, its Name column
    // takes what the others leave, and with Selectable off a click on a row selects nothing.
    [Test]
    public async Task ATableInACardFitsItsTwoLineRows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string[] names = ["Maya Okafor", "Theo Brandt", "Priya Raman", "Sam Ito"];
        var table = new TableState(
            new TableColumn("Member", 160, Share: 1),
            new TableColumn("Role", 100),
            new TableColumn("Status", 90))
        { RowHeight = 48, FitRows = true, Selectable = false };
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Scroll())
            using (ui.Column().Id(1).Pad(16).Fill(ui.Theme.Surface).Radius(8).Label("Members"))
            {
                using (var grid = ui.Table(table, names.Length, Msg.None))
                {
                    foreach (int row in grid.RowsOnScreen)
                    {
                        using (ui.TableRow(table, row))
                        {
                            using (ui.Column().Id(1))
                            {
                                ui.Text(names[row]).Id(1);
                                ui.Text($"{names[row].Split(' ')[0].ToLowerInvariant()}@harborlane.studio").Id(2)
                                    .TextColor(ui.Theme.MutedText);
                            }

                            ui.Text("Editor").Id(2);
                            ui.Text("Active").Id(3);
                        }
                    }
                }

                ui.Text("4 members").Id(2);
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 640, Height = 600, Fonts = fonts, Render = false });
        host.Settle();
        Console.WriteLine(host.ElementDump());

        // Each cell reads as its name and email, two lines tall, clear of the row under it.
        string Cell(int index) => $"{names[index]} {names[index].Split(' ')[0].ToLowerInvariant()}@harborlane.studio";
        for (int index = 0; index < names.Length; index++)
        {
            SemanticNode cell = host.Find(Cell(index), Role.TableCell);
            await Assert.That(cell.Is(SemanticState.Visible)).IsTrue();
            await Assert.That(cell.Bounds.Height).IsGreaterThanOrEqualTo(36);
            if (index > 0)
            {
                await Assert.That(cell.Bounds.Y)
                    .IsGreaterThanOrEqualTo(host.Find(Cell(index - 1), Role.TableCell).Bounds.Bottom);
            }
        }

        RectF table0 = host.Find(Cell(0), Role.TableCell).Bounds, after = host.Find("4 members").Bounds;
        // The card holds all four rows.
        await Assert.That(after.Y).IsGreaterThan(host.Find(Cell(3), Role.TableCell).Bounds.Bottom);
        await Assert.That(after.Y - table0.Y).IsLessThan(4 * 48 + 40);

        // The Member column takes the card's width; its title stays over its cells.
        SemanticNode header = host.Find("Member", Role.ColumnHeader);
        await Assert.That(header.Bounds.Width).IsGreaterThan(300);
        await Assert.That(MathF.Abs(header.Bounds.X - table0.X)).IsLessThan(1.5f);
        await Assert.That(MathF.Abs(header.Bounds.Width - table0.Width)).IsLessThan(1.5f);
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        host.Click(Cell(1), Role.TableCell);
        await Assert.That(table.IsSelected(1)).IsFalse();
    }

    [Test]
    public async Task ATablesColumnsGiveWayToFitAndTheTitlesStayOverThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LayoutTests.FitApp(); // 400 px of columns in 300
        using HeadlessHost host = LayoutTests.Open(app, fonts);
        host.Settle();
        SemanticNode table = host.Find("Files", Role.Table);
        string[] titles = ["Name", "Size", "Kind"], cells = ["n0", "s0", "k0"];
        for (int column = 0; column < 3; column++)
        {
            SemanticNode title = host.Find(titles[column], Role.ColumnHeader);
            SemanticNode cell = host.Find(cells[column], Role.TableCell);
            await Assert.That(cell.Bounds.X).IsEqualTo(title.Bounds.X).Within(0.5f).Because(titles[column]);
            await Assert.That(cell.Bounds.Width).IsEqualTo(title.Bounds.Width).Within(0.5f).Because(titles[column]);
            await Assert.That(title.Bounds.Width).IsGreaterThanOrEqualTo(app.TableState.Columns[column].MinWidth)
                .Because(titles[column]);
        }

        await Assert.That(host.Find("Kind", Role.ColumnHeader).Bounds.Right).IsLessThanOrEqualTo(table.Bounds.Right);
        // In proportion: Name stays twice Size.
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width
            / host.Find("Size", Role.ColumnHeader).Bounds.Width)
            .IsEqualTo(2f).Within(0.05f);
        await Assert.That(string.Join("\n", host.Check().FindAll(problem => problem.Code is "cut-off" or "text-fit")))
            .IsEqualTo("");

        // Where there's room they keep their widths.
        app.BoxWidth = 500;
        app.Post(new SubMsg(3)); // any message renders again
        host.Settle();
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(200f);
    }

    [Test]
    public async Task AHeaderThatScrollsWithItsRowsIsNotCuttingThemOff()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LayoutTests.FitApp { Sideways = true };
        using HeadlessHost host = LayoutTests.Open(app, fonts);
        host.Settle();
        // The columns keep their 400 px and scroll; the header's titles past its edge scroll with them.
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(200f);
        await Assert.That(string.Join("\n", host.Check().FindAll(problem => problem.Code is "cut-off" or "off-window")))
            .IsEqualTo("");
    }

    // An id on a table names the whole control, so ScrollToRow and Focus by that id go on to its rows, which are
    // the list that scrolls and takes the focus.
    [Test]
    public async Task ScrollToRowAndFocusFindATableByItsKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new KeyedTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        host.Click("Last", Role.Button);
        host.Settle();
        await Assert.That(string.Join("\n", host.TakeNotes())).IsEqualTo("");
        string last = TableApp.Name(KeyedTableApp.Rows - 1);
        SemanticNode cell = host.Find(last, Role.TableCell);
        SemanticNode table = host.Find("Files", Role.Table);
        await Assert.That(cell.Bounds.Bottom).IsLessThanOrEqualTo(table.Bounds.Bottom);
        await Assert.That(cell.Bounds.Y).IsGreaterThanOrEqualTo(table.Bounds.Y);
        SemanticNode focused = host.Semantics().First(node => node.Is(SemanticState.Focused));
        await Assert.That(focused).IsEqualTo(host.Semantics()[cell.Parent]);
    }

    // Letters typed on a table with TypeAhead choose the row they name, as in a file manager: it is selected,
    // focused and scrolled to, the app hears it, the same letter again steps to the next, and a bubble shows what
    // was typed until a second after the last letter.
    [Test]
    public async Task TypingOnATableChoosesTheRowItNames()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        host.Click(TypeAheadTableApp.Name(0), Role.TableCell);
        host.Settle();
        await Assert.That(host.TextInput.Active).IsTrue().Because("a table with type-ahead takes text input");
        int heard = app.Heard;

        host.Type("ci");
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(180);
        await Assert.That(app.TableState.IsSelected(180) && app.TableState.SelectedCount == 1).IsTrue();
        await Assert.That(app.Heard).IsGreaterThan(heard);
        SemanticNode cell = host.Find(TypeAheadTableApp.Name(180), Role.TableCell);
        SemanticNode table = host.Find("Fruit", Role.Table);
        await Assert.That(cell.Bounds.Y).IsGreaterThanOrEqualTo(table.Bounds.Y);
        await Assert.That(cell.Bounds.Bottom).IsLessThanOrEqualTo(table.Bounds.Bottom);
        SemanticNode focused = host.Semantics().First(node => node.Is(SemanticState.Focused));
        await Assert.That(focused).IsEqualTo(host.Semantics()[cell.Parent]);
        await Assert.That(host.Semantics().Any(node => node.Role == Role.Status && node.Name == "ci")).IsTrue();

        host.Advance(1.2);
        await Assert.That(host.Semantics().Any(node => node.Role == Role.Status)).IsFalse()
            .Because("the bubble goes a second after the last letter");

        host.Type("b");
        host.Advance(0.2);
        host.Type("b");
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(61).Because("a letter again steps to the next it starts");
        await Assert.That(host.Semantics().Any(node => node.Role == Role.Status && node.Name == "bb")).IsTrue();

        host.Advance(1.2);
        host.Type("zz");
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(61).Because("a name no row has leaves the row");
    }

    // Ctrl+Shift+click adds the anchor's range to what is selected, as Explorer does, rather than replacing it; a
    // double click opens its row whatever is held, a Ctrl one after its first click did the toggling.
    [Test]
    public async Task CtrlShiftClickAddsARangeAndAModifiedDoubleClickOpens()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        System.Numerics.Vector2 Cell(int row) => host.Find(TypeAheadTableApp.Name(row), Role.TableCell).Bounds.Center;

        host.Click(TypeAheadTableApp.Name(0), Role.TableCell);
        host.Click(Cell(3).X, Cell(3).Y, KeyModifiers.Ctrl);
        host.Click(Cell(5).X, Cell(5).Y, KeyModifiers.Ctrl | KeyModifiers.Shift);
        host.Settle();
        string selected = string.Join(' ', Enumerable.Range(0, 8).Where(app.TableState.IsSelected));
        await Assert.That(selected).IsEqualTo("0 3 4 5");
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(4);

        app.Actions.Clear();
        host.Click(Cell(7).X, Cell(7).Y, KeyModifiers.Ctrl, clicks: 1);
        host.Click(Cell(7).X, Cell(7).Y, KeyModifiers.Ctrl, clicks: 2);
        host.Settle();
        await Assert.That(app.Actions).Contains(TableAction.Activate);
        await Assert.That(app.TableState.IsSelected(7) && app.TableState.IsSelected(0)).IsTrue()
            .Because("the second click of a Ctrl double click doesn't toggle the row off again");

        app.Actions.Clear();
        host.Click(Cell(2).X, Cell(2).Y, KeyModifiers.Shift, clicks: 1);
        host.Click(Cell(2).X, Cell(2).Y, KeyModifiers.Shift, clicks: 2);
        host.Settle();
        await Assert.That(app.Actions).Contains(TableAction.Activate);
    }

    // A headless script clicks with keys held, "click x y ctrl+shift" or "click "name" tablecell ctrl", to try the
    // selection a person makes with them.
    [Test]
    public async Task AScriptClicksWithKeysHeld()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        System.Numerics.Vector2 third = host.Find(TypeAheadTableApp.Name(2), Role.TableCell).Bounds.Center;
        string script = $"click \"{TypeAheadTableApp.Name(0)}\" tablecell\n"
            + $"click \"{TypeAheadTableApp.Name(4)}\" tablecell ctrl\n"
            + $"click {third.X} {third.Y} ctrl+shift\n";
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader(script), output, interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
        string selected = string.Join(' ', Enumerable.Range(0, 8).Where(app.TableState.IsSelected));
        await Assert.That(selected).IsEqualTo("0 2 3 4");
    }

    // With SpaceToggles, Space flips the focused row's selection, as in a list of files to tick; without, it selects
    // the row alone.
    [Test]
    public async Task SpaceTogglesTheFocusedRowWhenAsked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        host.Click(TypeAheadTableApp.Name(0), Role.TableCell);
        host.Key(Keys.Space);
        await Assert.That(app.TableState.IsSelected(0)).IsTrue().Because("plain Space selects the row");

        app.TableState.SpaceToggles = true;
        host.Key(Keys.Space);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(0);
        host.Key(Keys.Space);
        await Assert.That(app.TableState.IsSelected(0) && app.TableState.SelectedCount == 1).IsTrue();
    }

    // A first letter looks from the row after the focused one, selected or not, so the row the table is on isn't
    // the match for its own initial.
    [Test]
    public async Task AFirstLetterStepsPastTheFocusedRowEvenUnselected()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        System.Numerics.Vector2 first = host.Find(TypeAheadTableApp.Name(0), Role.TableCell).Bounds.Center;
        host.Click(first.X, first.Y);
        host.Click(first.X, first.Y, KeyModifiers.Ctrl); // deselected, still focused
        host.Settle();
        await Assert.That(app.TableState.SelectedCount == 0 && app.TableState.FocusRow == 0).IsTrue();

        host.Type("a");
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(1);
    }

    // Type-ahead landing on a row out of view scrolls it to the middle of the table, not to its bottom edge.
    [Test]
    public async Task TypeAheadCentresARowThatWasOutOfView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        host.Click(TypeAheadTableApp.Name(0), Role.TableCell);
        host.Settle();

        host.Type("d");
        host.Settle();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(240);
        SemanticNode cell = host.Find(TypeAheadTableApp.Name(240), Role.TableCell);
        SemanticNode table = host.Find("Fruit", Role.Table);
        float header = host.Find("Name", Role.ColumnHeader).Bounds.Bottom;
        float middle = (header + table.Bounds.Bottom) / 2;
        await Assert.That(Math.Abs(cell.Bounds.Center.Y - middle)).IsLessThan(app.TableState.RowHeight);

        host.Type("x"); // "dx" names nothing; the row stays
        host.Advance(1.2);
        host.Type("d"); // the next date, in view already: no scroll
        host.Settle();
        float before = cell.Bounds.Y;
        await Assert.That(app.TableState.FocusRow).IsEqualTo(241);
        SemanticNode next = host.Find(TypeAheadTableApp.Name(240), Role.TableCell);
        await Assert.That(next.Bounds.Y).IsEqualTo(before).Because("a row in view isn't moved to the middle");
    }

    // A sortable column's header says what a click on it does, "Sort by Name", as a file manager's does.
    [Test]
    public async Task ASortableHeaderHasASortByTooltip()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TypeAheadTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        host.Settle();
        System.Numerics.Vector2 header = host.Find("Size", Role.ColumnHeader).Bounds.Center;
        host.PointerMove(header.X, header.Y);
        host.Advance(1.5);
        await Assert.That(host.Find("Sort by Size", Role.Tooltip)).IsNotNull();
        await Assert.That(new TableState(new TableColumn("Kind", Sortable: false)).HeaderTooltip(0)).IsNull();
        await Assert.That(new TableState(new TableColumn("Kind", Tooltip: "")).HeaderTooltip(0)).IsNull();
        await Assert.That(new TableState(new TableColumn("Kind", Tooltip: "Sort by type")).HeaderTooltip(0))
            .IsEqualTo("Sort by type");
    }

    // A row's own fill, such as a stripe, is for when it isn't selected: a selected striped row shows the selection
    // as a selected plain one does.
    [Test]
    public async Task ASelectedRowKeepsTheSelectionColourOverItsOwnFill()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StripedTableApp();
        app.TableState.Reset(20);
        app.TableState.Select(0);
        app.TableState.Select(1);
        using var striped = new HeadlessHost(
            app,
            new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });
        striped.Settle();
        RgbaImage shot = striped.Capture();
        int Probe(int row)
        {
            SemanticNode node = Row(striped, row);
            Span<byte> pixel = shot.Pixel((int)node.Bounds.Right - 20, (int)node.Bounds.Center.Y);
            return (pixel[0] << 16) | (pixel[1] << 8) | pixel[2];
        }

        await Assert.That(Probe(1)).IsEqualTo(Probe(0));
        await Assert.That(Probe(3)).IsNotEqualTo(Probe(2));
    }

    // Columns that reach their MinWidth keep it and the others give what they couldn't, so the row fits the table.
    [Test]
    public async Task ColumnsAtTheirMinimumLeaveTheRestOfTheShortfallToTheOthers()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NarrowTableApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = NarrowTableApp.Width, Height = 300, Fonts = fonts });
        host.Settle();
        SemanticNode table = host.Find("Found", Role.Table);
        string[] headers = ["Name", "Location", "Size", "Packed", "Modified", "Type"];
        float total = 0;
        foreach (string header in headers)
        {
            total += host.Find(header, Role.ColumnHeader).Bounds.Width;
        }

        await Assert.That(host.Find("Type", Role.ColumnHeader).Bounds.Right).IsLessThanOrEqualTo(table.Bounds.Right);
        await Assert.That(total).IsEqualTo(NarrowTableApp.Width - 8f).Within(1f);
        await Assert.That(host.Find("Size", Role.ColumnHeader).Bounds.Width).IsEqualTo(60f);
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsGreaterThan(120f);
        await Assert.That(string.Join("\n", host.Check().FindAll(problem => problem.Code is "cut-off")))
            .IsEqualTo("");
    }

    // A selectable table is one Tab stop, which passed over the fields in its rows.
    [Test]
    public async Task TabGoesToTheFieldsInASelectableTablesRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new FieldTableApp(), new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Before", Role.Button);
        host.Key(Keys.Tab);
        string row = Focused(host);
        List<string> forward = [];
        for (int stop = 0; stop < 5; stop++)
        {
            host.Key(Keys.Tab);
            forward.Add(Focused(host));
        }

        await Assert.That(string.Join(",", forward)).IsEqualTo("Name 0,Town 0,Name 1,Town 1,After");
        List<string> back = [];
        for (int stop = 0; stop < 6; stop++)
        {
            host.Key(Keys.Tab, KeyModifiers.Shift);
            back.Add(Focused(host));
        }

        await Assert.That(string.Join(",", back)).IsEqualTo($"Town 1,Name 1,Town 0,Name 0,{row},Before");
    }

    private static string Focused(HeadlessHost host) =>
        host.Semantics().Last(node => node.Is(SemanticState.Focused)).Name;
}

internal sealed partial class FieldTableApp : App
{
    private readonly TableState _table = new(new TableColumn("Name", 200), new TableColumn("Town", 200));
    private readonly TextEditor[] _names = [new("Ada"), new("Ben")];
    private readonly TextEditor[] _towns = [new("Leeds"), new("York")];

    protected override void Render()
    {
        Button("Before", NothingCommand);
        using (Container list = Table(_table, 2, NothingCommand, id: "table", label: "People").Height(200))
        {
            foreach (int row in list.RowsOnScreen)
            {
                using (TableRow(_table, row))
                {
                    TextField(_names[row], label: $"Name {row}");
                    TextField(_towns[row], label: $"Town {row}");
                }
            }
        }

        Button("After", NothingCommand);
    }

    [Command]
    private void Nothing()
    {
    }
}
