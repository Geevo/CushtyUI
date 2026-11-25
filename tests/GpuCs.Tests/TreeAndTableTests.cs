using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct ListsMsg(int Kind);

// A tree of folders beside a 100,000-row table, in a splitter.
internal sealed class ListsApp : UiApp<ListsMsg>
{
    public const int Width = 720, Height = 400;
    public readonly SplitState Split = new(200, 120, 160);
    public readonly TreeState Folders = new();
    public readonly TableState Table = new(
        new TableColumn("Name", 160),
        new TableColumn("Size", 90, Align: TextAlign.End),
        new TableColumn("Kind", 100, Sortable: false));
    public readonly bool[] Open = new bool[2];
    public readonly TreeRow[] Rows = new TreeRow[16];
    public int Count, Messages;

    private static readonly string[] Children = ["a1.txt", "a2.txt", "b1.txt", "b2.txt", "b3.txt"];

    public ListsApp() => Flatten();

    public void Flatten()
    {
        Count = 0;
        Rows[Count++] = new TreeRow("Alpha", 0, true, Open[0]);
        if (Open[0])
        {
            Rows[Count++] = new TreeRow(Children[0], 1);
            Rows[Count++] = new TreeRow(Children[1], 1);
        }

        Rows[Count++] = new TreeRow("Beta", 0, true, Open[1]);
        if (Open[1])
        {
            for (int i = 2; i < 5; i++)
            {
                Rows[Count++] = new TreeRow(Children[i], 1);
            }
        }

        Rows[Count++] = new TreeRow("Gamma");
    }

    protected override void Render(Ui<ListsMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        using (ui.Split(Split, new ListsMsg(1)).Key(1).Grow(1).Label("Panes").Begin())
        {
            using (ui.Column().Key(1).Fill(ui.Theme.Surface).Begin())
            {
                ui.TreeView(Folders, Rows, Count, new ListsMsg(2)).Key(1).Label("Folders");
            }

            using (ui.Column().Key(2).Begin())
            using (ChildScope<ListsMsg> rows = ui.Table(Table, TableApp.Rows, new ListsMsg(3))
                .Key(1)
                .Label("Files")
                .Begin())
            {
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (ui.TableRow(Table, row).Begin())
                    {
                        ui.Text(TableApp.Name(row)).Key(1);
                        ui.Text(TableApp.Size(row)).Key(2);
                        ui.Text("File").Key(3).TextColor(ui.Theme.MutedText);
                    }
                }
            }
        }
    }

    protected override void Update(UiContext ctx, ListsMsg msg)
    {
        Messages++;
        if (msg.Kind == 2 && Folders.Action is TreeAction.Expand or TreeAction.Collapse)
        {
            string label = Rows[Folders.Target].Label;
            int folder = label == "Alpha" ? 0 : label == "Beta" ? 1 : -1;
            if (folder >= 0)
            {
                Open[folder] = Folders.Action == TreeAction.Expand;
                Flatten();
            }
        }
    }
}

public class TreeAndTableTests
{
    private static HeadlessHost Open(ListsApp app, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions
        {
            Width = ListsApp.Width,
            Height = ListsApp.Height,
            Scale = scale,
            Fonts = fonts,
        });

    private static void Press(
        HeadlessHost host,
        SemanticNode node,
        float dx = -1,
        KeyModifiers mods = KeyModifiers.None) =>
        host.Click(
            dx < 0 ? node.Bounds.X + node.Bounds.Width / 2 : node.Bounds.X + dx,
            node.Bounds.Y + node.Bounds.Height / 2,
            mods);

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task ATreeBesideATableMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListsApp { Theme = dark ? Theme.Dark : Theme.Light };
        app.Open[0] = true;
        app.Flatten();
        app.Folders.Selected = 2;
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.Click("Size", Role.ColumnHeader);
        host.Settle();
        host.Click("Size", Role.ColumnHeader); // descending: the arrow points down
        host.Settle();
        Press(host, host.Find(TableApp.Name(1), Role.TableCell), 20);
        host.Settle();
        Press(host, host.Find(TableApp.Name(3), Role.TableCell), 20, KeyModifiers.Shift);
        host.Settle();
        host.Key(Keys.Down, KeyModifiers.Ctrl); // a key shows the focus ring, on row 4, without selecting it
        host.Settle();
        host.PointerMove(ListsApp.Width - 2, ListsApp.Height - 2);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"lists-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeASeparatorATreeAndATable()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new ListsApp(), new HeadlessOptions
        {
            Width = ListsApp.Width,
            Height = ListsApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "lists");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    [Test]
    public async Task NothingIsDrawnOnceTheListsAreStill()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Press(host, host.Find("Alpha", Role.TreeItem), 60);
        host.Key(Keys.Right);
        host.Key(Keys.Down);
        Press(host, host.Find(TableApp.Name(2), Role.TableCell), 20);
        host.Key(Keys.End);
        host.Settle();
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);
    }

    /// <summary>
    /// Under NativeAOT: dragging the divider, resizing a column, sorting, moving through the tree and the table with
    /// keys and clicks, and scrolling the 100,000 rows allocate nothing once warm.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task SplittersTreesAndTablesAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode divider = host.Find("Panes", Role.Separator);
        SemanticNode alpha = host.Find("Alpha", Role.TreeItem), size = host.Find("Size", Role.ColumnHeader);
        SemanticNode name = host.Find("Name", Role.ColumnHeader);
        float dx = divider.Bounds.X + 2, dy = divider.Bounds.Y + 100;
        float edge = name.Bounds.Right - 3, ey = name.Bounds.Y + name.Bounds.Height / 2;
        float bodyX = ListsApp.Width - 200, bodyY = ListsApp.Height / 2;
        void Round()
        {
            host.PointerMove(dx, dy);
            host.PointerDown(dx, dy);
            for (int i = 1; i <= 8; i++)
            {
                host.PointerMove(dx + i * 5, dy);
            }

            for (int i = 7; i >= 0; i--)
            {
                host.PointerMove(dx + i * 5, dy);
            }

            host.PointerUp(dx, dy);
            host.Settle();
            host.PointerMove(edge, ey);
            host.PointerDown(edge, ey);
            for (int i = 1; i <= 6; i++)
            {
                host.PointerMove(edge + i * 6, ey);
            }

            for (int i = 5; i >= 0; i--)
            {
                host.PointerMove(edge + i * 6, ey);
            }

            host.PointerUp(edge, ey);
            host.Settle();
            Press(host, size);
            host.Settle();
            Press(host, alpha, 60);
            host.Key(Keys.Right);   // opens Alpha
            host.Key(Keys.Down);
            host.Key(Keys.Down);
            host.Key(Keys.Left);    // to Alpha
            host.Key(Keys.Left);    // closes it
            host.Key('g');          // finds Gamma
            host.Key(Keys.Home);
            host.Settle();
            host.Click(bodyX, bodyY);
            host.Key(Keys.Down, KeyModifiers.Shift);
            host.Key(Keys.Down);
            host.Key(Keys.PageDown);
            host.Key(Keys.A, KeyModifiers.Ctrl);
            host.Key(Keys.End);
            host.Settle();
            host.Key(Keys.Home);
            host.Settle();
            for (int i = 0; i < 20; i++)
            {
                host.Wheel(bodyX, bodyY, 0, -3);
            }

            host.Settle();
            for (int i = 0; i < 20; i++)
            {
                host.Wheel(bodyX, bodyY, 0, 3);
            }

            host.Settle();
        }

        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Open[0]).IsFalse();
        await Assert.That(app.Table.FocusRow).IsEqualTo(0);
        await Assert.That(app.Split.Position).IsEqualTo(200f);
        await Assert.That(app.Table.Widths[0]).IsEqualTo(160f);
        await Allocations.AssertNone(bytes);
    }
}
