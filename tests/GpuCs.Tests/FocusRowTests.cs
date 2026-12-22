using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Focus("table", row): a row of a table or tree chosen, scrolled into view and focused in one call.
public class FocusRowTests
{
    private enum Ask
    {
        List,
        Focus,
        Add,
        Show,
    }

    // A table over a tree, and a button for each way a page asks for a row.
    private sealed class RowsApp : App<Ask>
    {
        public readonly TableState Files = new(new TableColumn("Name", 200));
        public readonly TreeState Folders = new();
        public readonly TreeRow[] Branches = [.. Enumerable.Range(0, 200).Select(row => new TreeRow($"Branch {row}"))];
        public string List = "table";
        public int Rows = 500;
        public int Target;
        public int SelectedInCommand;
        public int Told;
        public bool Shown = true;

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            Button("Focus", Ask.Focus);
            Button("Add", Ask.Add);
            Button("Show", Ask.Show);
            if (Shown)
            {
                using (Column(id: "above").FillWidth().Height(160))
                using (Container<Ask> list = Table(Files, Rows, Ask.List, id: "table"))
                {
                    foreach (int row in list.RowsOnScreen)
                    {
                        using (TableRow(Files, row))
                        {
                            Text(TableApp.Name(row));
                        }
                    }
                }
            }

            using (Column(id: "below").FillWidth().Height(120))
            {
                TreeView(Folders, Branches, Branches.Length, Ask.List, id: "tree", label: "Branches");
            }
        }

        protected override void Update(UiContext ctx, Ask message)
        {
            switch (message)
            {
                case Ask.List:
                    Told++;
                    return;
                case Ask.Add:
                    Rows++;
                    Target = Rows - 1;
                    break;
                case Ask.Show:
                    Shown = true;
                    break;
            }

            Focus(List, Target);
            SelectedInCommand = Files.SelectedCount;
        }
    }

    private static HeadlessHost Open(RowsApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 480, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static string Notes(HeadlessHost host) => string.Join("\n", host.TakeNotes());

    private static SemanticNode Focused(HeadlessHost host) =>
        host.Semantics().First(node => node.Is(SemanticState.Focused));

    private static async Task HasTheFocusInView(HeadlessHost host, string cell, Role list)
    {
        SemanticNode row = host.Semantics()[host.Find(cell, Role.TableCell).Parent];
        await Assert.That(Focused(host)).IsEqualTo(row);
        await Assert.That(row.Is(SemanticState.Selected)).IsTrue();
        RectF around = host.Semantics().First(node => node.Role == list).Bounds;
        await Assert.That(row.Bounds.Y >= around.Y && row.Bounds.Bottom <= around.Bottom).IsTrue();
    }

    [Test]
    public async Task ARowOutOfSightIsChosenScrolledToAndFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp { Target = 400 };
        using HeadlessHost host = Open(app, fonts);
        app.Files.SetCount(app.Rows);
        app.Files.Select(3);
        host.Click("Focus", Role.Button);
        host.Settle();

        await Assert.That(app.SelectedInCommand).IsEqualTo(1).Because("the command sees it chosen");
        await Assert.That(app.Files.IsSelected(400) && app.Files.SelectedCount == 1).IsTrue();
        await HasTheFocusInView(host, TableApp.Name(400), Role.Table);
        await Assert.That(app.Told).IsEqualTo(0).Because("the page asked, so it isn't told");
        await Assert.That(Notes(host)).IsEqualTo("");

        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(app.Files.IsSelected(400) && app.Files.IsSelected(401) && app.Files.SelectedCount == 2)
            .IsTrue()
            .Because("a Shift range starts from it");
    }

    [Test]
    public async Task ARowOrATableTheCommandAddsTakesTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Add", Role.Button);
        host.Settle();
        await HasTheFocusInView(host, TableApp.Name(500), Role.Table);

        var hidden = new RowsApp { Shown = false, Target = 7 };
        using HeadlessHost second = Open(hidden, fonts);
        second.Click("Show", Role.Button);
        second.Settle();
        await HasTheFocusInView(second, TableApp.Name(7), Role.Table);
        await Assert.That(Notes(host) + Notes(second)).IsEqualTo("");
    }

    [Test]
    public async Task ATableThatSelectsNothingOnlyMovesTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp { Target = 40 };
        app.Files.Selectable = false;
        using HeadlessHost host = Open(app, fonts);
        host.Click("Focus", Role.Button);
        host.Settle();
        await Assert.That(app.Files.SelectedCount).IsEqualTo(0);
        SemanticNode row = host.Semantics()[host.Find(TableApp.Name(40), Role.TableCell).Parent];
        await Assert.That(Focused(host)).IsEqualTo(row);
    }

    [Test]
    public async Task ATreesRowTakesTheFocusToo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp { List = "tree", Target = 150 };
        using HeadlessHost host = Open(app, fonts);
        host.Click("Focus", Role.Button);
        host.Settle();
        await Assert.That(app.Folders.Selected).IsEqualTo(150);
        await Assert.That(Focused(host).Role).IsEqualTo(Role.TreeItem);
        await Assert.That(host.Find("Branch 150", Role.TreeItem)).IsEqualTo(Focused(host));
    }

    [Test]
    [Arguments("table", 500)]
    [Arguments("table", -1)]
    [Arguments("nowhere", 1)]
    public async Task ARowThereIsntIsSaidAndChangesNothing(string list, int row)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp { List = list, Target = row };
        using HeadlessHost host = Open(app, fonts);
        host.Click("Focus", Role.Button);
        host.Settle();
        await Assert.That(app.Files.SelectedCount == 0 && app.Files.FocusRow == -1).IsTrue();
        await Assert.That(Notes(host)).Contains($"{row}): no table or tree has that id, or it has no row {row}");
    }

    [Test]
    public async Task ChoosingARowLeavesTheFocusWhereItIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Add", Role.Button);
        host.Settle();
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        SemanticNode before = Focused(host);
        app.Files.Choose(2);
        app.Files.Choose(-1);
        app.Invalidate();
        host.Settle();
        await Assert.That(Focused(host).Role).IsEqualTo(before.Role);
        await Assert.That(before.Role).IsEqualTo(Role.Button);
        await Assert.That(app.Files.IsSelected(2) && app.Files.SelectedCount == 1).IsTrue();
        await Assert.That(app.Files.FocusRow == 2 && app.Files.Anchor == 2).IsTrue();
    }
}
