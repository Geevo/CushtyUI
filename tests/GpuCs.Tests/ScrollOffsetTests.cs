using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A scroller's offset read in a command and put back later, as a file manager keeps each folder's place in its
// history: Back goes to the rows as they were scrolled, not only to the focused one.
public class ScrollOffsetTests
{
    private sealed class PlacesApp : UiApp<TableMsg>
    {
        public readonly TableState Table = new(
            new TableColumn("Name", 180, Share: 1),
            new TableColumn("Size", 100, Align: TextAlign.End));
        public int Count = 1000;

        protected override void Render(Ui<TableMsg> ui)
        {
            ui.Root.AlignItems(Align.Stretch);
            using (Element<TableMsg> grid = ui.Table(Table, Count, new TableMsg(1))
                .Id("files").Label("Files").Height(300))
            {
                VirtualWindow rows = grid.RowsOnScreen;
                for (int row = rows.First; row < rows.End; row++)
                {
                    using (ui.TableRow(Table, row))
                    {
                        ui.Text(TableApp.Name(row)).Id(1);
                        ui.Text(TableApp.Size(row)).Id(2);
                    }
                }
            }

            using (ui.Column(id: "notes").Height(200).Scroll(ScrollMode.Vertical))
            {
                for (int line = 0; line < 60; line++)
                {
                    ui.Text(TableApp.Name(line), id: line);
                }
            }
        }

        protected override void Update(UiContext ui, TableMsg message)
        {
        }
    }

    [Test]
    public async Task AnOffsetReadIsPutBackLater()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlacesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 600, Fonts = fonts });
        host.Settle();
        RectF table = app.BoundsOf("files");
        host.Wheel(table.X + 100, table.Y + 150, 0, 400);
        host.Settle();
        Vector2 kept = app.ScrollOffsetOf("files");
        RectF notes = app.BoundsOf("notes");
        host.Wheel(notes.X + 100, notes.Y + 100, 0, 120);
        host.Settle();
        Vector2 keptNotes = app.ScrollOffsetOf("notes");
        await Assert.That(kept.Y).IsGreaterThan(200);
        await Assert.That(keptNotes.Y).IsGreaterThan(50);
        string topRow = TopName(app, table);

        // Elsewhere, then back: the rows are where they were, the ones at the top realised.
        app.ScrollTo("files", 0);
        app.ScrollTo("notes", 0);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("files").Y).IsEqualTo(0);
        await Assert.That(app.ScrollOffsetOf("notes").Y).IsEqualTo(0);
        app.ScrollTo("files", kept.Y);
        app.ScrollTo("notes", keptNotes.Y);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("files").Y).IsEqualTo(kept.Y).Within(0.5f);
        await Assert.That(app.ScrollOffsetOf("notes").Y).IsEqualTo(keptNotes.Y).Within(0.5f);
        await Assert.That(TopName(app, table)).IsEqualTo(topRow);

        // Past the end it stops at the end, as a scroller does; a key nothing has is said so.
        app.ScrollTo("files", 1e7f);
        host.Settle();
        float end = (1000 * app.Table.RowHeight) + 8 - (table.Height - 33);
        await Assert.That(app.ScrollOffsetOf("files").Y).IsLessThanOrEqualTo(end + 40);
        await Assert.That(host.Find(TableApp.Name(999)).Bounds.Bottom).IsLessThanOrEqualTo(table.Bottom + 1);
        app.ScrollTo("nothing", 10);
        host.Settle();
        await Assert.That(string.Join("\n", app.RequestMisses)).Contains("ScrollTo(\"nothing\")");
    }

    // The name of the row whose middle is nearest under the table's header, as a person sees it.
    private static string TopName(PlacesApp app, RectF table)
    {
        for (int row = 0; row < app.Count; row++)
        {
            bool shown = app.Tree.TryGetBounds(TableApp.Name(row), out RectF bounds);
            if (shown && bounds.Y + (bounds.Height / 2) > table.Y + 40)
            {
                return TableApp.Name(row);
            }
        }

        return "";
    }
}
