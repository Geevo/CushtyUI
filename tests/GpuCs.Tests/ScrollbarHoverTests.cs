using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A thin overlay scrollbar is hard to grab with a mouse. A theme can have it widen towards the content and light up
/// with the pointer over it (<see cref="Theme.ScrollbarHoverThickness"/>, <see cref="Theme.ScrollbarHover"/>), and
/// the wider bar takes a press as far in as it's drawn; by default a bar stays as <c>Scrollbars()</c> made it.
/// </summary>
public class ScrollbarHoverTests
{
    private static readonly ColorF Black = new(0, 0, 0, 1);

    private static readonly Theme Widening = Theme.Dark with
    {
        ScrollbarHoverThickness = 14,
        ScrollbarHover = new ColorF(1, 1, 1, 0.9f),
    };

    internal sealed class ListApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: 1, role: Role.List, label: "Files")
                .Size(200, 300)
                .Scroll(ScrollMode.Vertical)
                .Fill(Black)
                .Scrollbars())
            {
                for (int i = 0; i < 60; i++)
                {
                    ui.Text($"Row {i}", key: i).Height(30);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    private static HeadlessHost Open(FontLibrary fonts, Theme theme) =>
        new(new ListApp { Theme = theme }, new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });

    // How wide the thumb is drawn on the line at y, counted in from the list's right edge, and its brightest red.
    private static (int Width, int Brightest) Thumb(RgbaImage image, RectF list, int y)
    {
        int width = 0;
        int brightest = 0;
        for (int x = (int)list.Right - 1; x > (int)list.Right - 30; x--)
        {
            int red = image.Pixel(x, y)[0];
            if (red > 30)
            {
                width++;
                brightest = Math.Max(brightest, red);
            }
        }

        return (width, brightest);
    }

    [Test]
    public async Task ABarWidensAndLightsWithThePointerOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Widening);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        int lineY = (int)list.Y + 20;
        (int restWidth, int restBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(restWidth).IsBetween(5, 7);

        host.PointerMove(list.Right - 5, lineY);
        host.Settle();
        (int hoverWidth, int hoverBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(hoverWidth).IsBetween(13, 15);
        await Assert.That(hoverBright).IsGreaterThan(restBright + 100);

        host.PointerMove(list.Center.X, list.Center.Y);
        host.Settle();
        (int backWidth, int backBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(backWidth).IsEqualTo(restWidth);
        await Assert.That(backBright).IsEqualTo(restBright);
    }

    [Test]
    public async Task AWidenedBarTakesAPressAsFarInAsItsDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Widening);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        float firstY = host.Find("Row 0").Bounds.Y;
        // 13 px in from the edge: inside the widened thumb, outside a 6 px bar's reach.
        float x = list.Right - 13;
        host.PointerMove(x, list.Y + 20);
        host.Settle();
        host.DragTo(x, list.Y + 20, x, list.Y + 120);
        host.Settle();
        await Assert.That(host.Find("Row 0").Bounds.Y).IsLessThan(firstY - 100);
    }

    [Test]
    public async Task ByDefaultABarStaysAsItIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Theme.Dark);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        int lineY = (int)list.Y + 20;
        (int Width, int Brightest) rest = Thumb(host.Capture(), list, lineY);
        host.PointerMove(list.Right - 5, lineY);
        host.Settle();
        await Assert.That(Thumb(host.Capture(), list, lineY)).IsEqualTo(rest);

        float x = list.Right - 13;
        float firstY = host.Find("Row 0").Bounds.Y;
        host.DragTo(x, list.Y + 20, x, list.Y + 120);
        host.Settle();
        await Assert.That(host.Find("Row 0").Bounds.Y).IsEqualTo(firstY);
    }
}
