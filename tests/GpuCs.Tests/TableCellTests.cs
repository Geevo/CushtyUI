using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A table that chooses cells, as a spreadsheet does, rather than rows.
public class TableCellTests
{
    private static HeadlessHost Open(TableApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });

    private static string Cell(TableApp app) => $"{app.TableState.FocusRow}:{app.TableState.FocusColumn}";

    private static string Pixel(RgbaImage image, float x, float y)
    {
        Span<byte> pixel = image.Pixel((int)x, (int)y);
        return $"{pixel[0]},{pixel[1]},{pixel[2]}";
    }

    [Test]
    public async Task AClickPicksACellAndTheArrowsMoveAcrossAndDown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.CellSelection = true;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click(TableApp.Size(0));
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("0:1");
        await Assert.That(app.Last).IsEqualTo(TableAction.Select);
        await Assert.That(host.Find(TableApp.Size(0), Role.TableCell).Is(SemanticState.Selected)).IsTrue();
        await Assert.That(host.Find(TableApp.Name(0), Role.TableCell).Is(SemanticState.Selected)).IsFalse();

        host.Key(Keys.Right);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("0:2");
        host.Key(Keys.Down, KeyModifiers.Shift);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("1:1");
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(host.Find(TableApp.Size(1), Role.TableCell).Is(SemanticState.Selected)).IsTrue();

        // Ctrl adds no row, and Ctrl+A selects none: one cell is chosen at a time.
        host.Click(TableApp.Name(3), modifiers: KeyModifiers.Ctrl);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("3:0");
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task LeftAndRightGoInTheOrderTheColumnsAreShown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.CellSelection = true;
        app.TableState.MovableColumns = true;
        app.TableState.MoveColumn(2, 0);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode kind = host.Find("Kind", Role.ColumnHeader);
        SemanticNode first = host.Find(TableApp.Name(0));
        host.Click(kind.Bounds.X + 10, first.Bounds.Y + (first.Bounds.Height / 2));
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("0:2");
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("0:0");
        host.Key(Keys.Left);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("0:2");
    }

    [Test]
    public async Task TheRingGoesRoundTheChosenCellAndItsRowIsNotFilled()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.CellSelection = true;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click(TableApp.Name(1));
        host.PointerMove(4, TableApp.Height - 4);
        host.Key(Keys.Right);
        host.Settle();
        await Assert.That(Cell(app)).IsEqualTo("1:1");

        RgbaImage image = host.Capture();
        SemanticNode size = host.Find(TableApp.Size(1), Role.TableCell);
        SemanticNode below = host.Find(TableApp.Size(2), Role.TableCell);
        float middle = size.Bounds.Y + (size.Bounds.Height / 2);
        float belowMiddle = below.Bounds.Y + (below.Bounds.Height / 2);

        // The ring on the cell's left side, unlike the fill inside it, and the cell filled; the row's first cell, where
        // a row's ring would be, and its other cells as an unchosen row's.
        await Assert.That(Pixel(image, size.Bounds.X + 0.5f, middle))
            .IsNotEqualTo(Pixel(image, size.Bounds.X + 6, middle));
        await Assert.That(Pixel(image, size.Bounds.X + 6, middle))
            .IsNotEqualTo(Pixel(image, size.Bounds.X + 6, belowMiddle));
        SemanticNode name = host.Find(TableApp.Name(1), Role.TableCell);
        await Assert.That(Pixel(image, name.Bounds.X + 0.5f, middle))
            .IsEqualTo(Pixel(image, name.Bounds.X + 0.5f, belowMiddle));
        SemanticNode kind = host.Find("Kind", Role.ColumnHeader);
        float empty = kind.Bounds.X + kind.Bounds.Width - 12;
        await Assert.That(Pixel(image, empty, middle)).IsEqualTo(Pixel(image, empty, belowMiddle));
        await Assert.That(app.AppTree.FocusRingShown).IsTrue();

        // The focus leaves the table, nothing in it changing: the ring goes with it, the cell still filled.
        host.Key(Keys.Tab, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(host.Find("Before", Role.Button).Is(SemanticState.Focused)).IsTrue();
        RgbaImage away = host.Capture();
        await Assert.That(Pixel(away, size.Bounds.X + 0.5f, middle)).IsEqualTo(Pixel(away, size.Bounds.X + 6, middle));

        // A click picks the last cell, with no ring, and Right, staying on it, shows the ring round it.
        SemanticNode last = host.Find("Kind", Role.ColumnHeader);
        host.Click(last.Bounds.X + 30, belowMiddle);
        host.Settle();
        RgbaImage clicked = host.Capture();
        await Assert.That(Cell(app)).IsEqualTo("2:2");
        await Assert.That(Pixel(clicked, last.Bounds.X + 0.5f, belowMiddle))
            .IsEqualTo(Pixel(clicked, last.Bounds.X + 6, belowMiddle));
        host.Key(Keys.Right);
        host.Settle();
        RgbaImage ringed = host.Capture();
        await Assert.That(Cell(app)).IsEqualTo("2:2");
        await Assert.That(Pixel(ringed, last.Bounds.X + 0.5f, belowMiddle))
            .IsNotEqualTo(Pixel(ringed, last.Bounds.X + 6, belowMiddle));

        // Down focuses the next row before the render that chooses its cell: the ring is the cell's once it has.
        host.Key(Keys.Down);
        host.Settle();
        RgbaImage moved = host.Capture();
        SemanticNode third = host.Find(TableApp.Name(3), Role.TableCell);
        SemanticNode fourth = host.Find(TableApp.Name(4), Role.TableCell);
        float thirdMiddle = third.Bounds.Y + (third.Bounds.Height / 2);
        float fourthMiddle = fourth.Bounds.Y + (fourth.Bounds.Height / 2);
        await Assert.That(Cell(app)).IsEqualTo("3:2");
        await Assert.That(Pixel(moved, third.Bounds.X + 0.5f, thirdMiddle))
            .IsEqualTo(Pixel(moved, fourth.Bounds.X + 0.5f, fourthMiddle));
        await Assert.That(Pixel(moved, last.Bounds.X + 0.5f, thirdMiddle))
            .IsNotEqualTo(Pixel(moved, last.Bounds.X + 6, thirdMiddle));
    }

    // Ctrl+Space took the cell's row off while the cell stayed chosen and heard as selected: none selected, one
    // shown.
    [Test]
    [Arguments(KeyModifiers.Ctrl)]
    [Arguments(KeyModifiers.None)]
    public async Task SpaceLeavesTheChosenCellsRowSelected(KeyModifiers modifiers)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.CellSelection = true;
        app.TableState.SpaceToggles = true;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click(TableApp.Size(0));
        host.Settle();
        host.Key(Keys.Space, modifiers);
        host.Settle();
        await Assert.That(app.TableState.SelectedCount).IsEqualTo(1);
        await Assert.That(app.TableState.IsSelected(0)).IsTrue();
        await Assert.That(host.Find(TableApp.Size(0), Role.TableCell).Is(SemanticState.Selected)).IsTrue();
    }

    // A table made with no columns, its rows still there.
    private sealed class NoColumnsApp : ComponentApp<int>
    {
        public readonly TableState TableState = new() { CellSelection = true };

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Container<int> grid = Table(TableState, 5, 1).Id(1).Label("Nothing"))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (TableRow(TableState, row))
                    {
                    }
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // A cell was chosen in the first column shown, which a table of none hasn't: Down threw.
    [Test]
    public async Task ATableOfNoColumnsMovesAlongItsRowsWithNoCellChosen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoColumnsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.PointerMove(100, 40);
        host.PointerDown(100, 40);
        host.PointerUp(100, 40);
        host.Key(Keys.Down);
        host.Key(Keys.Right);
        host.Key(Keys.Left);
        host.Settle();
        await Assert.That(app.TableState.FocusColumn).IsEqualTo(-1);
        await Assert.That(app.TableState.FocusRow).IsGreaterThan(0);
    }
}
