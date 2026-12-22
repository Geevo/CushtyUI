using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.UI;

namespace GpuCs.Tests;

// A tree and a table whose right click and drop are theirs, for whichever row it is.
internal sealed partial class ShelvesApp : App
{
    public static readonly TreeRow[] Branches =
        [new("Alpha", HasChildren: true, Expanded: true), new("Beta", 1), new("Gamma", 1), new("Delta")];

    public static readonly string[] Files = ["one.txt", "two.txt", "three.txt"];
    public readonly TreeState Folders = new();
    public readonly TableState List = new(new TableColumn("Name", 200));
    public readonly List<string> Heard = [];

    protected override void Render()
    {
        using (Row().FillWidth().Grow())
        {
            using (Column().Width(200))
            {
                using (Row().Height(30).Draggable(7))
                {
                    Text("Parcel");
                }

                TreeView(Folders, Branches, Branches.Length, SelectCommand, id: "tree", label: "Folders")
                    .OnContextMenu(FolderMenuCommand)
                    .OnDrop(FolderDropCommand);
            }

            using (Container table = Table(List, Files.Length, id: "table", label: "Files").Width(240)
                .OnContextMenu(FileMenuCommand)
                .OnDrop(FileDropCommand))
            {
                foreach (int file in table.RowsOnScreen)
                {
                    using (TableRow(List, file, label: Files[file]))
                    {
                        Text(Files[file]);
                    }
                }
            }
        }
    }

    [Command]
    private void Select()
    {
    }

    [Command]
    private void FolderMenu() => Heard.Add($"menu {Folders.MenuRow}");

    [Command]
    private void FolderDrop() => Heard.Add($"drop {Drag.Payload} on {Folders.DropRow} {Drag.InUpperHalf}");

    [Command]
    private void FileMenu() => Heard.Add($"file menu {List.MenuRow}");

    [Command]
    private void FileDrop() => Heard.Add($"file drop {List.DropRow}");
}

public class RowsDropAndMenuTests
{
    private static HeadlessHost Open(ShelvesApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 300, Fonts = fonts });
        host.Settle();
        return host;
    }

    // The pixel near a row's end, clear of its text.
    private static string PixelIn(HeadlessHost host, RectF row) =>
        Convert.ToHexString(host.Capture().Pixel((int)row.Right - 20, (int)(row.Y + (row.Height / 2))));

    private static (float X, float Y) MiddleOf(RectF bounds) =>
        (bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2) + 1);

    [Test]
    public async Task ARightClickOrTheMenuKeySaysWhichRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShelvesApp();
        using HeadlessHost host = Open(app, fonts);
        host.ContextClick("Gamma", Role.TreeItem);
        host.ContextClick("two.txt", Role.TableRow);
        host.Click("Beta", Role.TreeItem);
        host.Key(Keys.F10, KeyModifiers.Shift);
        SemanticNode tree = host.Find("Folders", Role.Tree);
        host.ContextClick(tree.Bounds.X + 50, tree.Bounds.Bottom - 10);
        await Assert.That(string.Join(", ", app.Heard)).IsEqualTo("menu 2, file menu 1, menu 1, menu -1");
    }

    [Test]
    public async Task ADropSaysWhichRowAndTheRowShowsTheDrag()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ShelvesApp();
        using HeadlessHost host = Open(app, fonts);
        RectF gamma = host.Find("Gamma", Role.TreeItem).Bounds;
        string before = PixelIn(host, gamma);
        (float fromX, float fromY) = MiddleOf(host.Find("Parcel", Role.Text).Bounds);
        (float toX, float toY) = MiddleOf(gamma);
        host.DragTo(fromX, fromY, toX, toY, release: false);
        host.Settle();
        await Assert.That(app.Folders.DropRow).IsEqualTo(2);
        await Assert.That(PixelIn(host, gamma)).IsNotEqualTo(before);
        host.PointerUp(toX, toY);
        host.PointerMove(1, 299);
        host.Settle();
        await Assert.That(app.Folders.DropRow).IsEqualTo(-1);
        await Assert.That(PixelIn(host, gamma)).IsEqualTo(before);

        (toX, toY) = MiddleOf(host.Find("three.txt", Role.TableRow).Bounds);
        host.DragTo(fromX, fromY, toX, toY);
        RectF tree = host.Find("Folders", Role.Tree).Bounds;
        host.DragTo(fromX, fromY, tree.X + 50, gamma.Y + 4);
        host.DragTo(fromX, fromY, tree.X + 50, tree.Bottom - 10);
        await Assert.That(string.Join(", ", app.Heard))
            .IsEqualTo("drop 7 on 2 False, file drop 2, drop 7 on 2 True, drop 7 on -1 False");
    }
}
