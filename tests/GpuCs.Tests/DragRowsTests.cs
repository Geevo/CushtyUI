using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Several rows of a table selected, dragged by one of them.
public class DragRowsTests
{
    private enum Ask
    {
        Picked,
        Dropped,
    }

    private sealed class RowsApp : App<Ask>
    {
        public readonly TableState Rows = new(new TableColumn("Name", 200));
        public int DroppedRows = -1;
        public int Told;

        protected override void Render()
        {
            Root.Fill(Colors.Background);
            using (Row(id: "bin").Size(200, 40).OnDrop(Ask.Dropped))
            {
                Text("Bin");
            }

            using (Container<Ask> list = Table(Rows, 20, Ask.Picked, id: "table"))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (TableRow(Rows, row).Draggable(row))
                    {
                        Text(TableApp.Name(row));
                    }
                }
            }
        }

        protected override void Update(UiContext ctx, Ask message)
        {
            if (message == Ask.Dropped)
            {
                DroppedRows = Rows.SelectedCount;
            }
            else
            {
                Told++;
            }
        }
    }

    private static HeadlessHost Open(RowsApp app, FontLibrary fonts)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts });
        host.Settle();
        host.Click(TableApp.Name(1));
        host.Click(TableApp.Name(3), modifiers: KeyModifiers.Shift);
        return host;
    }

    [Test]
    public async Task ADragByOneOfSeveralSelectedCarriesThemAll()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Drag(TableApp.Name(2), "Bin");
        await Assert.That(app.DroppedRows).IsEqualTo(3);
        await Assert.That(app.Rows.SelectedCount).IsEqualTo(3);
    }

    [Test]
    public async Task AClickOnOneOfThemSelectsItAloneWhenLetGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using HeadlessHost host = Open(app, fonts);
        int told = app.Told;
        host.Click(TableApp.Name(2));
        await Assert.That(app.Rows.SelectedCount).IsEqualTo(1);
        await Assert.That(app.Rows.IsSelected(2)).IsTrue();
        await Assert.That(app.Told).IsGreaterThan(told);
    }

    [Test]
    public async Task ADragByARowNotSelectedSelectsItFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using HeadlessHost host = Open(app, fonts);
        host.Drag(TableApp.Name(6), "Bin");
        await Assert.That(app.DroppedRows).IsEqualTo(1);
        await Assert.That(app.Rows.IsSelected(6)).IsTrue();
    }
}
