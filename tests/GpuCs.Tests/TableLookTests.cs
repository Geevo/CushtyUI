using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A table's rows striped, and set closer together or further apart.
public class TableLookTests
{
    private static HeadlessHost Open(TableApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = TableApp.Width, Height = TableApp.Height, Fonts = fonts });

    // A point of the row's Kind cell past its text, where only the row's fill shows.
    private static (float X, float Y) Empty(HeadlessHost host, int row)
    {
        SemanticNode kind = host.Find("Kind", Role.ColumnHeader);
        SemanticNode name = host.Find(TableApp.Name(row));
        return (kind.Bounds.X + kind.Bounds.Width - 12, name.Bounds.Y + (name.Bounds.Height / 2));
    }

    private static string Pixel(RgbaImage image, (float X, float Y) at)
    {
        Span<byte> pixel = image.Pixel((int)at.X, (int)at.Y);
        return $"{pixel[0]},{pixel[1]},{pixel[2]}";
    }

    // How far into the cell its text's first ink is, along the cell's middle and the lines either side of it.
    private static float Inset(HeadlessHost host, SemanticNode cell)
    {
        RgbaImage image = host.Capture();
        int left = (int)cell.Bounds.X + 1;
        int middle = (int)(cell.Bounds.Y + (cell.Bounds.Height / 2));
        int nearest = int.MaxValue;
        for (int y = middle - 3; y <= middle + 3; y++)
        {
            string fill = Pixel(image, (left, y));
            for (int x = left; x < cell.Bounds.X + cell.Bounds.Width && x < nearest; x++)
            {
                if (Pixel(image, (x, y)) != fill)
                {
                    nearest = x;
                }
            }
        }

        return nearest - cell.Bounds.X;
    }

    // The header was filled to its edges, over the border and the round corners of the card it's in.
    [Test]
    public async Task ACardsBorderShowsRoundTheTableInIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new TableState(new TableColumn("Name", 120));
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Pad(20).Grow())
            {
                using (ui.Card().Id("card").Grow())
                {
                    ui.Table(state, 0, Msg.None).Dispose();
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        RgbaImage image = host.Capture();
        await Assert.That(Pixel(image, (150, 20))).IsEqualTo(Pixel(image, (150, 179))); // top edge as the bottom
        await Assert.That(Pixel(image, (21, 21))).IsEqualTo(Pixel(image, (21, 178)));   // and the corner
        await Assert.That(Pixel(image, (150, 20))).IsNotEqualTo(Pixel(image, (150, 100)));
    }

    [Test]
    public async Task StripedRowsTintEveryOtherRowAndASelectedOneKeepsItsColour()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp();
        app.TableState.Striped = true;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RgbaImage striped = host.Capture();
        string first = Pixel(striped, Empty(host, 0));
        string second = Pixel(striped, Empty(host, 1));
        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(Pixel(striped, Empty(host, 2))).IsEqualTo(first);
        await Assert.That(Pixel(striped, Empty(host, 3))).IsEqualTo(second);

        // Selected, a striped row and a plain one look the same.
        (float X, float Y) plainRow = Empty(host, 2);
        host.Click(plainRow.X, plainRow.Y);
        host.Settle();
        string plainSelected = Pixel(host.Capture(), plainRow);
        (float X, float Y) stripedRow = Empty(host, 1);
        host.Advance(1);
        host.Click(stripedRow.X, stripedRow.Y);
        host.Settle();
        await Assert.That(Pixel(host.Capture(), stripedRow)).IsEqualTo(plainSelected);
        await Assert.That(plainSelected).IsNotEqualTo(second);
        await Assert.That(host.Check()).IsEmpty();
    }

    [Test]
    public async Task DensitySetsTheRowsTheHeadersHeightAndTheCellsPadding()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        float[] rows = new float[3], headers = new float[3], insets = new float[3];
        TableDensity[] densities = [TableDensity.Compact, TableDensity.Standard, TableDensity.Large];
        for (int i = 0; i < densities.Length; i++)
        {
            var app = new TableApp();
            app.TableState.Density = densities[i];
            using HeadlessHost host = Open(app, fonts);
            host.Settle();
            rows[i] = host.Find(TableApp.Name(1)).Bounds.Y - host.Find(TableApp.Name(0)).Bounds.Y;
            SemanticNode name = host.Find("Name", Role.ColumnHeader);
            headers[i] = name.Bounds.Height;
            insets[i] = Inset(host, host.Find(TableApp.Name(0)));

            // The line between two titles, 1 px in from the column's end, whatever the titles' padding.
            RgbaImage image = host.Capture();
            float middle = name.Bounds.Y + (name.Bounds.Height / 2);
            float end = name.Bounds.X + name.Bounds.Width;
            await Assert.That(Pixel(image, (end - 1, middle))).IsNotEqualTo(Pixel(image, (end - 4, middle)));
            await Assert.That(host.Check()).IsEmpty();
        }

        await Assert.That(string.Join(",", rows)).IsEqualTo("24,28,40");
        await Assert.That(string.Join(",", headers)).IsEqualTo("24,28,36");

        // The cells' text moves in with the padding, 6, 8 and 12 px a side.
        await Assert.That(insets[1] - insets[0]).IsEqualTo(2f).Within(0.5f);
        await Assert.That(insets[2] - insets[1]).IsEqualTo(4f).Within(0.5f);
    }
}
