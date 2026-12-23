using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// One page taking another's place: what grows from the one into the other, and what the one that goes shows as it
/// fades.
/// </summary>
public sealed partial class PageChangeTests
{
    // A tile's picture grows into its page's, and back: the picture goes as part of its page, not by itself.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task APictureInAPageThatGoesGrowsIntoTheOneInThePageThatComes(bool scrolled)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PicturesApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        if (scrolled)
        {
            host.Wheel(100, 150, 0, 100);
            host.Settle();
        }

        RectF tile = host.Find("Small").Bounds;
        await Assert.That(tile.Y).IsEqualTo(scrolled ? 50f : 150f);

        app.Show(open: true);
        host.Pump();
        await AssertAt(host.Find("Big").Bounds, tile);

        host.Settle();
        RectF big = host.Find("Big").Bounds;
        await Assert.That(big.Width).IsEqualTo(200f);

        app.Show(open: false);
        host.Pump();
        await AssertAt(host.Find("Small").Bounds, big);
    }

    private static async Task AssertAt(RectF bounds, RectF expected)
    {
        await Assert.That(bounds.X).IsEqualTo(expected.X).Within(0.5f);
        await Assert.That(bounds.Y).IsEqualTo(expected.Y).Within(0.5f);
        await Assert.That(bounds.Width).IsEqualTo(expected.Width).Within(0.5f);
    }

    // The picture is there from the first frame, whole, as the rest of its page fades in beside it.
    [Test]
    public async Task APictureThatGrowsIntoItsPageDoesNotFadeInWithIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PicturesApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int whole = BlueAt(host, "Small");

        app.Show(open: true);
        host.Pump();
        host.Advance(0.02);
        await Assert.That(BlueAt(host, "Big")).IsEqualTo(whole);
        int coming = BlueAt(host, "Beside");

        host.Settle();
        await Assert.That(BlueAt(host, "Big")).IsEqualTo(whole);
        await Assert.That(BlueAt(host, "Beside")).IsEqualTo(whole);
        await Assert.That(coming).IsLessThan(whole / 2);
    }

    private static int BlueAt(HeadlessHost host, string name)
    {
        RectF bounds = host.Find(name).Bounds;
        int x = (int)(bounds.X + (bounds.Width / 2));
        int y = (int)(bounds.Y + (bounds.Height / 2));
        return host.Capture().Pixel(x, y)[2];
    }

    // The rows on screen fade out with their list, however far down it is.
    [Test]
    [Arguments(0)]
    [Arguments(3000)]
    public async Task AListThatGoesFadesWithTheRowsItShowed(int scroll)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Wheel(100, 150, 0, scroll);
        host.Settle();
        await Assert.That(RowPixels(host.Capture())).IsGreaterThan(5000);

        app.Hide();
        host.Pump();
        host.Advance(0.02);
        await Assert.That(RowPixels(host.Capture())).IsGreaterThan(5000);
    }

    // Pixels redder than they are green: the rows' fill, faded or not.
    private static int RowPixels(RgbaImage image)
    {
        int count = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                count += pixel[0] > pixel[1] + 30 ? 1 : 0;
            }
        }

        return count;
    }

    private sealed class PicturesApp : App
    {
        private bool _open;

        public void Show(bool open)
        {
            _open = open;
            Invalidate();
        }

        protected override void Render()
        {
            Root.Pad(0).Gap(0);
            if (_open)
            {
                using (Column(id: "album").Grow().PadTop(20))
                {
                    Box(label: "Big").Role(Role.Image).Size(200).Fill(Colors.Accent).Morph("cover");
                    Box(label: "Beside").Role(Role.Image).Size(50).Fill(Colors.Accent);
                }

                return;
            }

            using (Column(id: "grid").Grow().MinHeight(0).ScrollY())
            {
                Box().Height(150).KeepSize();
                Box(label: "Small").Role(Role.Image).Size(60).KeepSize().Fill(Colors.Accent).Morph("cover");
                Box().Height(1000).KeepSize();
            }
        }
    }

    private sealed class ListApp : App
    {
        private bool _hidden;

        public void Hide()
        {
            _hidden = true;
            Invalidate();
        }

        protected override void Render()
        {
            Root.Pad(0).Gap(0).Fill(ColorF.White);
            if (_hidden)
            {
                return;
            }

            using (Column(id: "page").Grow().MinHeight(0))
            using (Container list = Column(id: "list", role: Role.List, label: "Names").Grow().Virtualize(1000, 30))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    Box(id: row).Height(30).Fill(new ColorF(1, 0, 0));
                }
            }
        }
    }
}
