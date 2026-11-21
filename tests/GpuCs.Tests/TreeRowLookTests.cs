using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// An editor's file tree, as an editor's Explorer draws one: dense rows, each file's icon in its kind's colour.
/// </summary>
public class TreeRowLookTests
{
    private sealed class FilesApp(float rowHeight) : UiApp<int>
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

    private static HeadlessHost Open(FilesApp app, FontLibrary fonts) =>
        new(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });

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
                    red++;
            }
        }
        return red;
    }
}
