using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct TbMsg(int Kind);

internal sealed class TableApp : UiApp<TbMsg>
{
    public const int Width = 480, Height = 320;
    public readonly TableState Table = new(new TableColumn("Name", 180), new TableColumn("Size", 100, Align: TextAlign.End),
        new TableColumn("Kind", 120, Sortable: false));
    public const int Rows = 100_000;
    public int Count = Rows;
    public int Sorts, Resizes, Activated = -1;
    public TableAction Last;

    protected override void Render(Ui<TbMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        using (ui.Row().Key(1).Padding(8).Begin())
            ui.Button(new TbMsg(9), "Before").Key(1);
        using (ChildScope<TbMsg> rows = ui.Table(Table, Count, new TbMsg(1)).Key(2).Label("Files").Begin())
            for (int r = rows.First; r < rows.End; r++)
                using (ui.TableRow(Table, r).Begin())
                {
                    ui.Text(Name(r)).Key(1);
                    ui.Text(Size(r)).Key(2);
                    ui.Text("File").Key(3);
                }
    }

    public static string Name(int r) => NameCache[r] ??= $"file{r:000000}";
    public static string Size(int r) => SizeCache[r] ??= $"{r % 977} KB";
    private static readonly string?[] NameCache = new string?[100_000], SizeCache = new string?[100_000];

    protected override void Update(UiContext ctx, TbMsg msg)
    {
        if (msg.Kind != 1) return;
        Last = Table.Action;
        if (Table.Action == TableAction.Sort) Sorts++;
        if (Table.Action == TableAction.Resize) Resizes++;
        if (Table.Action == TableAction.Activate) Activated = Table.Target;
    }
}

public class TableTests
{
    private static HeadlessHost Open(TableApp app, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Scale = scale, Fonts = fonts });

    private static SemanticNode Row(HeadlessHost host, int r)
    {
        SemanticNode cell = host.Find(TableApp.Name(r), Role.TableCell);
        return host.Semantics()[cell.Parent];
    }

    private static void ClickRow(HeadlessHost host, int r, KeyModifiers mods = KeyModifiers.None, byte clicks = 1)
    {
        SemanticNode row = Row(host, r);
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
        await Assert.That(app.Table.SortColumn).IsEqualTo(1);
        await Assert.That(app.Table.SortDescending).IsFalse();
        await Assert.That(host.Find("Size", Role.ColumnHeader).Description).IsEqualTo("sorted ascending");
        host.Click("Size", Role.ColumnHeader);
        host.Settle();
        await Assert.That(app.Table.SortDescending).IsTrue();
        host.Click("Kind", Role.ColumnHeader); // not sortable
        host.Settle();
        await Assert.That(app.Table.SortColumn).IsEqualTo(1);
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
        await Assert.That(app.Table.IsSelected(1)).IsTrue();
        await Assert.That(app.Table.SelectedCount).IsEqualTo(1);
        await Assert.That(Row(host, 1).Is(SemanticState.Selected)).IsTrue();
        await Assert.That(Row(host, 1).Is(SemanticState.Focused)).IsTrue();
        ClickRow(host, 4, KeyModifiers.Shift);
        await Assert.That(app.Table.SelectedCount).IsEqualTo(4);
        ClickRow(host, 2, KeyModifiers.Ctrl);
        await Assert.That(app.Table.IsSelected(2)).IsFalse();
        await Assert.That(app.Table.SelectedCount).IsEqualTo(3);
        ClickRow(host, 6);
        await Assert.That(app.Table.SelectedCount).IsEqualTo(1);
        ClickRow(host, 6, clicks: 2);
        await Assert.That(app.Activated).IsEqualTo(6);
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
        await Assert.That(app.Table.FocusRow).IsEqualTo(1);
        await Assert.That(app.Table.IsSelected(1)).IsTrue();
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Table.SelectedCount).IsEqualTo(3);
        host.Key(Keys.Down, KeyModifiers.Ctrl); // moves without selecting
        host.Key(Keys.Space, KeyModifiers.Ctrl); // and adds that row
        host.Settle();
        await Assert.That(app.Table.FocusRow).IsEqualTo(4);
        await Assert.That(app.Table.SelectedCount).IsEqualTo(4);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Table.SelectedCount).IsEqualTo(100_000);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Table.FocusRow).IsEqualTo(99_999);
        await Assert.That(app.Table.SelectedCount).IsEqualTo(1);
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
        await Assert.That(app.Table.Widths[0]).IsEqualTo(220f);
        host.PointerMove(edge - 400, y); // not under the minimum
        host.PointerUp(edge - 400, y);
        host.Settle();
        await Assert.That(app.Table.Widths[0]).IsEqualTo(40f);
        await Assert.That(host.Find("Name", Role.ColumnHeader).Bounds.Width).IsEqualTo(40f);
        await Assert.That(host.Find(TableApp.Name(0), Role.TableCell).Bounds.Width).IsLessThanOrEqualTo(40f);
        await Assert.That(app.Resizes).IsGreaterThan(0);
        await Assert.That(app.Sorts).IsEqualTo(0); // the edge isn't the title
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
        app.Table.ScrollSideways = sideways;
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 320, Fonts = fonts });
        host.Settle();
        float Left(int id) => host.Snapshot.TryGetBounds(id, out RectF r) ? r.X : float.NaN;
        int title = host.Find("Kind", Role.ColumnHeader).VisualId;
        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        int row = Row(host, 0).VisualId, cell = -1;
        for (int i = 0; i < nodes.Count; i++)
            if (nodes[i].Name == "File" && nodes[i].Parent >= 0 && nodes[nodes[i].Parent].VisualId == row) { cell = nodes[i].VisualId; break; }
        await Assert.That(cell).IsGreaterThan(0);
        float start = Left(title);
        await Assert.That(Left(cell)).IsEqualTo(start);
        host.Wheel(150, 200, 120, 0);
        for (int f = 0; f < 30; f++)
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
        else await Assert.That(Left(title)).IsEqualTo(start);
    }
}
