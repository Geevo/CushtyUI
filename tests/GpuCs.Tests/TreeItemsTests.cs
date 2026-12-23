using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A folder and its files, each row the app's own: a method in colour, a name, and a source for a drag if it's a file.
internal sealed partial class OwnRowsApp : App
{
    public readonly TreeState State = new();
    public readonly TreeRow[] Rows =
    [
        new("Folder", 0, HasChildren: true, Expanded: true, Id: 1),
        new("One", 1, Id: 2),
        new("Two", 1, Id: 3),
    ];

    public int Changes;

    protected override void Render()
    {
        using (Container<Command> tree = TreeItems(State, Rows, Rows.Length, ChangedCommand).Label("Files"))
        {
            foreach (int row in tree.RowsOnScreen)
            {
                bool file = !Rows[row].HasChildren;
                using (TreeItem(State, row).Draggable(file ? Rows[row].Id : null))
                {
                    if (file)
                    {
                        Text("GET").Small().TextColor(Colors.Success);
                    }

                    Text(Rows[row].Label).Grow();
                    Text($"{row}").Muted();
                }
            }
        }
    }

    [Command]
    private void Changed() => Changes++;
}

public class TreeItemsTests
{
    [Test]
    public async Task ATreesRowsHoldWhatTheAppPutsInThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OwnRowsApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        IReadOnlyList<SemanticNode> items = [.. host.Semantics().Where(node => node.Role == Role.TreeItem)];
        await Assert.That(items.Count).IsEqualTo(3);
        await Assert.That(items[0].Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(items[1].Is(SemanticState.Expandable)).IsFalse();
        await Assert.That(items[1].Name).Contains("GET").And.Contains("One");
        await Assert.That(items[0].Name).DoesNotContain("GET");

        // Clicks and keys go to the tree as TreeView's rows' do.
        host.Click(items[1].Bounds.X + 60, items[1].Bounds.Y + 5);
        host.Settle();
        await Assert.That(app.State.Selected).IsEqualTo(1);
        await Assert.That(app.Changes).IsEqualTo(1);
        host.Key(Keys.Down);
        host.Settle();
        await Assert.That(app.State.Selected).IsEqualTo(2);
        await Assert.That(app.Changes).IsEqualTo(2);
    }

    [Test]
    public async Task ATreeItemGoesInsideItsTree()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.TreeItem(new TreeState(), 0), _ => { });
        await Assert.That(() =>
        {
            using var host = new HeadlessHost(app, new HeadlessOptions { Width = 100, Height = 100, Fonts = fonts });
            host.Settle();
        }).Throws<InvalidOperationException>();
    }
}
