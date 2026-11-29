using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct TreeViewMsg(int Kind);

// Three folders: Alpha (two files), Beta (200 files: more than fit), Gamma (empty).
internal sealed class TreeApp : UiApp<TreeViewMsg>
{
    public const int Width = 400, Height = 300;
    public readonly TreeState Files = new();
    public readonly bool[] Open = new bool[3];
    public TreeRow[] Rows = new TreeRow[256];
    public int Count;
    public int Activated = -1, Messages;
    public bool Ids; // rows carry ids: they move when a folder opens or closes

    public TreeApp() => Flatten();

    public void Flatten()
    {
        Count = 0;
        Rows[Count++] = new TreeRow("Alpha", 0, true, Open[0], Id: Id(0));
        if (Open[0])
        {
            Rows[Count++] = new TreeRow("a1.txt", 1, Id: Id(1));
            Rows[Count++] = new TreeRow("a2.txt", 1, Id: Id(2));
        }

        Rows[Count++] = new TreeRow("Beta", 0, true, Open[1], Id: Id(3));
        if (Open[1])
        {
            for (int i = 0; i < 200; i++)
            {
                Rows[Count++] = new TreeRow($"b{i:000}.txt", 1, Id: Id(10 + i));
            }
        }

        Rows[Count++] = new TreeRow("Gamma", 0, false, Id: Id(4));
    }

    private int Id(int id) => Ids ? id : -1;

    private int Folder(int row)
    {
        string label = Rows[row].Label;
        return label == "Alpha" ? 0 : label == "Beta" ? 1 : -1;
    }

    protected override void Render(Ui<TreeViewMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        using (ui.Row().Key(1).Padding(8).Begin())
        {
            ui.Button(new TreeViewMsg(9), "Before").Key(1);
        }

        ui.TreeView(Files, Rows, Count, new TreeViewMsg(1)).Key(2).Label("Files");
    }

    protected override void Update(UiContext ctx, TreeViewMsg msg)
    {
        if (msg.Kind != 1)
        {
            return;
        }

        Messages++;
        switch (Files.Action)
        {
            case TreeAction.Expand or TreeAction.Collapse when Folder(Files.Target) is int folder and >= 0:
                Open[folder] = Files.Action == TreeAction.Expand;
                Flatten();
                break;
            case TreeAction.Activate:
                Activated = Files.Target;
                break;
        }
    }
}

public class TreeViewTests
{
    // A screen reader's expand and collapse on a tree's folder did nothing (TryExpand knew menus and expanders, not
    // tree rows), though Right and Left open and close it. They ask the tree as those keys do.
    [Test]
    public async Task AScreenReaderOpensAndClosesAFolder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = TreeApp.Width, Height = TreeApp.Height, Fonts = fonts, Render = false });
        host.Settle();
        var actions = (ISemanticActions)app;
        await Assert.That(actions.Expand(host.Find("Alpha", Role.TreeItem).VisualId, true)).IsTrue();
        host.Settle();
        await Assert.That(app.Open[0]).IsTrue();
        await Assert.That(host.Find("Alpha", Role.TreeItem).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(actions.Expand(host.Find("Alpha", Role.TreeItem).VisualId, false)).IsTrue();
        host.Settle();
        await Assert.That(app.Open[0]).IsFalse();
        await Assert.That(actions.Expand(host.Find("Gamma", Role.TreeItem).VisualId, true)).IsFalse(); // no children
    }

    private static HeadlessHost Open(TreeApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = TreeApp.Width, Height = TreeApp.Height, Fonts = fonts });

    private static SemanticNode Item(HeadlessHost host, string name) => host.Find(name, Role.TreeItem);

    private static int Count(HeadlessHost host, Role role)
    {
        int count = 0;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == role)
            {
                count++;
            }
        }

        return count;
    }

    [Test]
    public async Task RowsReadAsTreeItemsAndTheChevronOpensAFolder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        await Assert.That(host.Find("Files", Role.Tree).Role).IsEqualTo(Role.Tree);
        SemanticNode alpha = Item(host, "Alpha");
        await Assert.That(alpha.Level).IsEqualTo(1);
        await Assert.That(alpha.Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(alpha.Is(SemanticState.Expanded)).IsFalse();
        await Assert.That(Item(host, "Gamma").Is(SemanticState.Expandable)).IsFalse();

        host.Click(alpha.Bounds.X + 4 + 8, alpha.Bounds.Y + alpha.Bounds.Height / 2); // the chevron
        host.Settle();
        await Assert.That(app.Open[0]).IsTrue();
        await Assert.That(Item(host, "Alpha").Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(Item(host, "a1.txt").Level).IsEqualTo(2);
        await Assert.That(app.Files.Selected).IsEqualTo(-1); // the chevron doesn't select

        SemanticNode a2 = Item(host, "a2.txt");
        host.Click(a2.Bounds.X + 60, a2.Bounds.Y + 4);
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(2);
        await Assert.That(Item(host, "a2.txt").Is(SemanticState.Selected)).IsTrue();
        await Assert.That(Item(host, "a2.txt").Is(SemanticState.Focused)).IsTrue();
        host.Click(a2.Bounds.X + 60, a2.Bounds.Y + 4, clicks: 2);
        host.Settle();
        await Assert.That(app.Activated).IsEqualTo(2);
    }

    // Clicks a person makes: beside the small arrow, a quick third click, and a click on a folder's name.
    [Test]
    public async Task APressBesideTheChevronOpensAThirdClickDoesNotActivateAgainAndOpenOnClickOpensOnTheName()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode alpha = Item(host, "Alpha");
        host.Click(alpha.Bounds.X + 1, alpha.Bounds.Bottom - 2); // left of the arrow and below it, still its target
        host.Settle();
        await Assert.That(app.Open[0]).IsTrue();
        await Assert.That(app.Files.Selected).IsEqualTo(-1);

        SemanticNode a2 = Item(host, "a2.txt");
        float x = a2.Bounds.X + 60, y = a2.Bounds.Y + 4;
        host.Click(x, y);
        host.Click(x, y, clicks: 2);
        await Assert.That(app.Activated).IsEqualTo(2);
        app.Activated = -1;
        host.Click(x, y, clicks: 3); // a click again, not a second activation
        host.Settle();
        await Assert.That(app.Activated).IsEqualTo(-1);
        await Assert.That(app.Files.Selected).IsEqualTo(2);

        SemanticNode beta = Item(host, "Beta");
        host.Click(beta.Bounds.X + 60, beta.Bounds.Y + 4); // off: the name selects
        host.Settle();
        await Assert.That(app.Open[1]).IsFalse();
        await Assert.That(app.Files.Selected).IsEqualTo(3);
        app.Files.OpenOnClick = true;
        host.Click(beta.Bounds.X + 60, beta.Bounds.Y + 4); // on: the name opens, and each click again closes
        host.Settle();
        await Assert.That(app.Open[1]).IsTrue();
        await Assert.That(app.Files.Selected).IsEqualTo(3);
        host.Click(beta.Bounds.X + 60, beta.Bounds.Y + 4, clicks: 2);
        host.Settle();
        await Assert.That(app.Open[1]).IsFalse();
        await Assert.That(app.Activated).IsEqualTo(-1);
    }

    [Test]
    public async Task ArrowsMoveOpenCloseAndStepBetweenParentAndChild()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(Item(host, "Alpha").Is(SemanticState.Focused)).IsTrue(); // nothing selected: the first row
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(1);
        await Assert.That(Item(host, "Beta").Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Right); // opens
        host.Settle();
        await Assert.That(app.Open[1]).IsTrue();
        await Assert.That(Item(host, "Beta").Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Right); // steps in
        host.Settle();
        await Assert.That(Item(host, "b000.txt").Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Left); // to the parent
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(1);
        host.Key(Keys.Left); // closes
        host.Settle();
        await Assert.That(app.Open[1]).IsFalse();
        await Assert.That(app.Count).IsEqualTo(3);
        host.Key(Keys.Tab); // one stop: Tab leaves the tree
        host.Settle();
        await Assert.That(Item(host, "Beta").Is(SemanticState.Focused)).IsFalse();
        host.Key(Keys.Tab, KeyModifiers.Shift); // and comes back to the selected row
        host.Settle();
        await Assert.That(Item(host, "Beta").Is(SemanticState.Focused)).IsTrue();
    }

    [Test]
    public async Task EndReachesARowFarOutsideTheWindowAndHomeComesBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        app.Open[1] = true;
        app.Flatten();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int realised = Count(host, Role.TreeItem);
        await Assert.That(realised).IsLessThan(40);
        host.Click(Item(host, "Alpha").Bounds.X + 60, Item(host, "Alpha").Bounds.Y + 4);
        host.Key(Keys.End);
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(app.Count - 1);
        SemanticNode gamma = Item(host, "Gamma");
        await Assert.That(gamma.Is(SemanticState.Focused)).IsTrue();
        await Assert.That(gamma.Is(SemanticState.Visible)).IsTrue();
        await Assert.That(gamma.Bounds.Bottom).IsLessThanOrEqualTo(TreeApp.Height);
        host.Key(Keys.PageUp);
        host.Settle();
        int page = app.Files.Selected;
        await Assert.That(page).IsLessThan(app.Count - 3);
        await Assert.That(Item(host, app.Rows[page].Label).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Home);
        host.Settle();
        await Assert.That(Item(host, "Alpha").Is(SemanticState.Focused)).IsTrue();
        await Assert.That(Item(host, "Alpha").Is(SemanticState.Visible)).IsTrue();
    }

    [Test]
    public async Task TypingFindsARowByItsLabelAndEnterActivatesIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TreeApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click(Item(host, "Alpha").Bounds.X + 60, Item(host, "Alpha").Bounds.Y + 4);
        host.Key('g');
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(2);
        host.Key('b');
        host.Advance(1.5); // a pause starts the search over
        host.Key('b');
        host.Settle();
        await Assert.That(app.Files.Selected).IsEqualTo(1);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Activated).IsEqualTo(1);
    }

    // With ids, a folder's rows slide out from under it as it opens, fading in, and tuck back as it closes, fading out
    // under ghost ids. Without ids the rows are matched by position and just appear and go.
    [Test]
    public async Task OpeningAndClosingAFolderMovesTheRowsWhenTheyHaveIds()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (bool ids in (bool[])[true, false])
        {
            var app = new TreeApp { Ids = ids };
            app.Flatten();
            using HeadlessHost host = Open(app, fonts);
            host.Settle();
            SemanticNode alpha = Item(host, "Alpha");
            host.Click(alpha.Bounds.X + 4 + 8, alpha.Bounds.Y + alpha.Bounds.Height / 2); // the chevron
            host.Advance(0.05);
            int a1 = Item(host, "a1.txt").VisualId;
            await Assert.That(host.Compositor.TryGetOnScreen(a1, host.Now, out RectF mid, out float opacity)).IsTrue();
            host.Settle();
            host.Compositor.TryGetOnScreen(a1, host.Now, out RectF place, out float settled);
            await Assert.That(settled).IsEqualTo(1f);
            if (ids)
            {
                await Assert.That(mid.Y).IsLessThan(place.Y - 4); // on its way down from under Alpha
                await Assert.That(opacity).IsLessThan(0.9f);
            }
            else
            {
                await Assert.That(mid.Y).IsEqualTo(place.Y);
                await Assert.That(opacity).IsEqualTo(1f);
            }

            host.Click(alpha.Bounds.X + 4 + 8, alpha.Bounds.Y + alpha.Bounds.Height / 2);
            host.Advance(0.05);
            await Assert.That(app.Open[0]).IsFalse();
            await Assert.That(host.Compositor.RetiringVisualCount > 0).IsEqualTo(ids); // a1 and a2 tucking away
            host.Settle();
            await Assert.That(host.Compositor.RetiringVisualCount).IsEqualTo(0);
        }
    }

    [Test]
    public async Task ARowsIconIsDrawnInItsOwnColour()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilesApp(Ui<int>.ListRowHeight);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(RedIn(shot, host.Find("Program.cs", Role.TreeItem).Bounds)).IsGreaterThan(40);
        await Assert.That(RedIn(shot, host.Find("README.md", Role.TreeItem).Bounds)).IsEqualTo(0);
    }

    // Pixels in the rectangle that are plainly red.
    private static int RedIn(RgbaImage shot, RectF box)
    {
        int red = 0;
        for (int y = (int)box.Y; y < (int)(box.Y + box.Height); y++)
        {
            for (int x = (int)box.X; x < (int)(box.X + box.Width); x++)
            {
                Span<byte> pixel = shot.Pixel(x, y);
                if (pixel[0] > 200 && pixel[1] < 60 && pixel[2] < 60)
                {
                    red++;
                }
            }
        }

        return red;
    }

    [Test]
    public async Task RowsAreAsTallAsTheTreeSays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FilesApp(22);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RectF first = host.Find("Program.cs", Role.TreeItem).Bounds;
        RectF second = host.Find("README.md", Role.TreeItem).Bounds;
        await Assert.That(first.Height).IsEqualTo(22f);
        await Assert.That(second.Y - first.Y).IsEqualTo(22f);
    }

    internal sealed class FilesApp(float rowHeight) : UiApp<int>
    {
        private static readonly VectorPath Square = VectorPath.Parse("M2 2h12v12H2z", 16);

        public readonly TreeState Files = new() { RowHeight = rowHeight };

        public readonly TreeRow[] Rows =
        [
            new("Program.cs", Icon: Square, IconColor: ColorF.FromRgb(0xFF0000)),
            new("README.md", Icon: Square),
            new("App.csproj", Icon: Square),
        ];

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            ui.TreeView(Files, Rows, Rows.Length, 1, key: 1, label: "Files");
        }

        protected override void Update(UiContext ctx, int msg)
        {
        }
    }

    internal static HeadlessHost Open(FilesApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
}
