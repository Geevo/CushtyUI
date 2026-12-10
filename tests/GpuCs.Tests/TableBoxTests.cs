using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A table's selection box: a press on a row but not on a control in it, or under the rows, that moves on draws a box
// and selects the rows it spans, as a file manager's details view does, scrolling them at their edge.
public class TableBoxTests
{
    private sealed class BoxApp : ComponentApp<TableMsg>
    {
        public readonly TableState TableState = new(
            new TableColumn("Name", 180, Share: 1),
            new TableColumn("Size", 100, Align: TextAlign.End));
        public readonly PointerDrag NameDrag = new();
        public int Count = 18;
        public bool NameDrags;
        public bool Off;
        public bool Asking;
        public int Drags;
        public int Opened = -1;
        public readonly List<string> Actions = [];

        protected override void Render()
        {
            Element<TableMsg> table = Table(TableState, Count, new TableMsg(1)).Id(1).Label("Files").Disabled(Off);
            using (Container<TableMsg> open = Within(table))
            {
                VirtualWindow rows = open.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (TableRow(TableState, row))
                    {
                        Element<TableMsg> name = Text(TableApp.Name(row)).Id(1);
                        if (NameDrags)
                        {
                            name.OnDrag(NameDrag, new TableMsg(2)); // dragged out, as files are
                        }

                        Text(TableApp.Size(row)).Id(2);
                    }
                }
            }

            if (Asking)
            {
                using (Dialog(id: 2, label: "Copying"))
                {
                    Button("Done", new TableMsg(3)).Id(1);
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
            Actions.Add(TableState.Boxing ? $"{TableState.Action} held" : TableState.Action.ToString());
            if (message.Kind == 2)
            {
                Drags++;
            }
            else if (TableState.Action == TableAction.Activate)
            {
                Opened = TableState.FocusRow;
            }
        }
    }

    private static HeadlessHost Host(UiApp<TableMsg> app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 480, Height = 720, Fonts = fonts });

    // The middle of a row's size cell, away from its name.
    private static (float X, float Y) SizeCell(HeadlessHost host, int row)
    {
        RectF bounds = host.Find(TableApp.Size(row)).Bounds;
        return (bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    private static bool BoxShown(BoxApp app) => app.Tree.TryGetBounds("gpu-cs.table.box", out _);

    [Test]
    public async Task ADragFromARowSelectsTheRowsTheBoxSpans()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 1);
        (float x1, float y1) = SizeCell(host, 5);
        host.DragTo(x0, y0, x1 - 60, y1, release: false);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(5);
        await Assert.That(app.TableState.IsSelected(0) || app.TableState.IsSelected(6)).IsFalse();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(5);
        await Assert.That(BoxShown(app)).IsTrue();
        await Assert.That(app.Tree.TryGetBounds("gpu-cs.table.box", out RectF box)).IsTrue();
        await Assert.That(box.Width).IsEqualTo(60).Within(1);
        await Assert.That(box.Height).IsEqualTo(y1 - y0).Within(1);

        // Back up the rows: those it leaves are deselected.
        (float x2, float y2) = SizeCell(host, 3);
        host.PointerMove(x2, y2);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        host.PointerUp(x2, y2);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        await Assert.That(BoxShown(app)).IsFalse();
    }

    // A box held while its table was turned off, or a dialog opened over it, went on selecting the rows the pointer
    // moved over, as the table would take no press then, and took the focus from the dialog's button.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABoxHeldWhenItsTableIsTurnedOffOrADialogOpensSelectsNoMore(bool dialog)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 1);
        (float x1, float y1) = SizeCell(host, 3);
        host.DragTo(x0, y0, x1, y1, release: false);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        app.Off = !dialog;
        app.Asking = dialog;
        app.Invalidate();
        host.Settle();
        string focusedBefore = MenuBarHost.Focused(host);
        app.Actions.Clear();
        (float x2, float y2) = SizeCell(host, 8);
        host.PointerMove(x2, y2);
        host.Settle();
        host.PointerUp(x2, y2);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        await Assert.That(app.Actions).IsEmpty();
        await Assert.That(BoxShown(app)).IsFalse();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo(focusedBefore);
        if (dialog)
        {
            await Assert.That(focusedBefore).IsEqualTo("Done");
        }
    }

    // An app that starts work on the focused row (a preview) couldn't tell a box was held, so started it for each row
    // the box crossed, and nothing came when the box was let go without changing the selection.
    [Test]
    public async Task AnAppCanTellABoxIsHeldAndWhenItIsLetGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 1);
        (float x1, float y1) = SizeCell(host, 3);
        host.DragTo(x0, y0, x1, y1, release: false);
        host.Settle();
        await Assert.That(app.TableState.Boxing).IsTrue();
        await Assert.That(app.Actions).Contains("Select held"); // each row the box crosses
        app.Actions.Clear();
        host.PointerMove(x1 - 10, y1); // within the same rows: nothing changes
        host.Settle();
        host.PointerUp(x1 - 10, y1);
        host.Settle();
        await Assert.That(app.TableState.Boxing).IsFalse();
        await Assert.That(string.Join(", ", app.Actions)).IsEqualTo("Select");
        await Assert.That(app.TableState.FocusRow).IsEqualTo(3);
    }

    // The keyboard goes on from the row at the box's end, down or up, as it does from a row clicked.
    [Test]
    [Arguments(1, 5, 6)]
    [Arguments(5, 1, 0)]
    public async Task TheKeyboardGoesOnFromTheRowAtTheBoxsEnd(int from, int to, int next)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, from);
        (float x1, float y1) = SizeCell(host, to);
        host.DragTo(x0, y0, x1 - 60, y1);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(5);
        await Assert.That(app.TableState.FocusRow).IsEqualTo(to);

        host.Key(next > to ? Keys.Down : Keys.Up);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(app.TableState.IsSelected(next)).IsTrue();
    }

    [Test]
    public async Task APressThatMovesAFewPixelsIsStillAClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x, float y) = SizeCell(host, 4);
        host.DragTo(x, y, x + 3, y + 2);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(app.TableState.IsSelected(4)).IsTrue();
        await Assert.That(BoxShown(app)).IsFalse();
    }

    [Test]
    public async Task ABoxWithCtrlAddsToTheSelection()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x, float y) = SizeCell(host, 10);
        host.Click(x, y);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 1);
        (float x1, float y1) = SizeCell(host, 3);
        host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x0, Y = y0 });
        host.Post(new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            Button = PointerButton.Left,
            X = x0,
            Y = y0,
            Clicks = 1,
            Modifiers = KeyModifiers.Ctrl,
        });
        host.Pump();
        for (int step = 1; step <= 8; step++)
        {
            host.Advance(1.0 / 60);
            host.Post(new PlatformEvent
            {
                Kind = PlatformEventKind.PointerMove,
                X = x0 + ((x1 - x0) * step / 8),
                Y = y0 + ((y1 - y0) * step / 8),
            });
            host.Pump();
        }

        host.PointerUp(x1, y1);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(4);
        await Assert.That(app.TableState.IsSelected(10)).IsTrue();

        // Without Ctrl, the box is the selection.
        host.DragTo(x0, y0, x1, y1);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        await Assert.That(app.TableState.IsSelected(10)).IsFalse();
    }

    [Test]
    public async Task ABoxFromUnderTheRowsSelectsThoseItReaches()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x, float y) = SizeCell(host, 2);
        host.Click(x, y);
        host.Settle();
        (float x0, float last) = SizeCell(host, 17);
        float under = last + 80;
        (_, float y1) = SizeCell(host, 15);

        // A press under the rows clears the selection.
        host.Click(x0, under);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(0);

        host.DragTo(x0, under, x0 - 40, y1);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(3);
        await Assert.That(app.TableState.IsSelected(15) && app.TableState.IsSelected(17)).IsTrue();
        await Assert.That(app.TableState.FocusRow).IsEqualTo(15);
    }

    // A name cell the app drags (out to another app, as a file) keeps its drag; the rest of the row draws a box.
    [Test]
    public async Task ARowsOwnDragKeepsThePressAndTheRestOfTheRowBoxes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp { NameDrags = true };
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        RectF name = host.Find(TableApp.Name(1)).Bounds;
        (float x1, float y1) = SizeCell(host, 5);
        host.DragTo(name.X + 10, name.Y + (name.Height / 2), name.X + 10, y1);
        host.Settle();
        await Assert.That(app.Drags).IsGreaterThan(0);
        await Assert.That(app.TableState.SelectedCount).IsLessThanOrEqualTo(1);

        int drags = app.Drags;
        (float x0, float y0) = SizeCell(host, 1);
        host.DragTo(x0, y0, x1, y1);
        host.Settle();
        await Assert.That(app.Drags).IsEqualTo(drags);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(5);
    }

    // The system counts quick presses a few px apart as a double click, so a press on a row just after one on the row
    // above came as the second click of one: it opens nothing, and a third quick press on it is its double click.
    [Test]
    public async Task TwoQuickPressesOnNeighbouringRowsAreNotADoubleClick()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x, float above) = SizeCell(host, 4);
        (_, float below) = SizeCell(host, 5);
        host.Click(x, above);
        host.Click(x, below, clicks: 2);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(-1);
        await Assert.That(app.TableState.IsSelected(5)).IsTrue();

        host.Click(x, below, clicks: 3);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(5);

        // A press with none just before it keeps the count it came with, as a double click a test sends does.
        app.Opened = -1;
        host.Advance(3);
        host.Click(x, above, clicks: 2);
        host.Settle();
        await Assert.That(app.Opened).IsEqualTo(4);
    }

    [Test]
    public async Task ATableWithoutTheBoxSelectsOnlyTheRowPressed()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp();
        app.TableState.SelectionBox = false;
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 1);
        (float x1, float y1) = SizeCell(host, 5);
        host.DragTo(x0, y0, x1, y1);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(BoxShown(app)).IsFalse();
    }

    // Held at the bottom edge, the rows scroll and the box keeps its corner on the row it started on.
    [Test]
    public async Task ABoxHeldAtTheBottomEdgeScrollsTheRows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BoxApp { Count = 1000 };
        using HeadlessHost host = Host(app, fonts);
        host.Settle();
        (float x0, float y0) = SizeCell(host, 2);
        host.DragTo(x0, y0, x0, 716, release: false);
        host.Advance(1);
        int selected = app.TableState.SelectedCount;
        int focus = app.TableState.FocusRow;
        await Assert.That(app.TableState.IsSelected(2)).IsTrue();
        await Assert.That(app.TableState.IsSelected(1)).IsFalse();
        // 720 px shows about 24 rows; a second at the edge brings in about 30 more.
        await Assert.That(focus).IsGreaterThan(30);
        await Assert.That(selected).IsEqualTo(focus - 1);

        host.PointerUp(x0, 716);
        host.Advance(0.5);
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(selected).Within(1);
        await Assert.That(BoxShown(app)).IsFalse();
    }
}
