using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>The surface of glass: haze that veils the backdrop, grain, and bumps that bend it.</summary>
public class GlassSurfaceTests
{
    private const int Size = 160;

    // One glass pane over vertical black and white stripes 6 px wide, or over plain white.
    private static RgbaImage Render(GlassStyle style, bool stripes = true)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(stripes ? new ColorF(0, 0, 0) : new ColorF(1, 1, 1));
            for (int stripe = 0; stripes && stripe < Size / 12; stripe++)
            {
                ui.Box().Key(stripe + 1).Absolute(stripe * 12, 0).Size(6, Size).Fill(new ColorF(1, 1, 1));
            }

            ui.Box().Key(100).Absolute(20, 20).Size(120, 120).Radius(12).Glass(style);
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = Size, Height = Size, Fonts = fonts });
        app.Rerender();
        host.Settle();
        return host.Capture();
    }

    private static GlassStyle Plain() => Theme.Dark.Glass with
    {
        Tint = new ColorF(0, 0, 0, 0),
        Blur = 0,
        Depth = 0,
        LensWidth = 1,
        Chroma = 0,
        Saturation = 1,
        MinContrast = 0,
        Rim = new ColorF(1, 1, 1, 0),
    };

    // The mean of the red channel over a 40 px square in the middle of the pane.
    private static double Mean(RgbaImage image)
    {
        double sum = 0;
        for (int y = 60; y < 100; y++)
        {
            for (int x = 60; x < 100; x++)
            {
                sum += image.Pixel(x, y)[0];
            }
        }

        return sum / (40 * 40);
    }

    private static int Changed(RgbaImage first, RgbaImage second)
    {
        int count = 0;
        for (int y = 60; y < 100; y++)
        {
            for (int x = 60; x < 100; x++)
            {
                if (Math.Abs(first.Pixel(x, y)[0] - second.Pixel(x, y)[0]) > 24)
                {
                    count++;
                }
            }
        }

        return count;
    }

    [Test]
    public async Task HazeVeilsTheBackdropTowardsTheRimColour()
    {
        double clear = Mean(Render(Plain()));
        double hazy = Mean(Render(Plain() with { Haze = 0.5f, Rim = new ColorF(1, 1, 1, 0) }));
        // Half the stripes are white and the rest black; haze 0.5 lifts the black to mid grey, white stays white.
        await Assert.That(hazy - clear).IsGreaterThan(50);
    }

    [Test]
    public async Task GrainRoughensAFlatSurface()
    {
        RgbaImage smooth = Render(Plain() with { Haze = 0.5f });
        RgbaImage grainy = Render(Plain() with { Haze = 0.5f, Grain = 0.3f });
        await Assert.That(Changed(smooth, grainy)).IsGreaterThan(100);
    }

    [Test]
    public async Task TextureBendsWhatIsBehind()
    {
        RgbaImage flat = Render(Plain());
        RgbaImage bumpy = Render(Plain() with { Texture = 14, TextureScale = 7 });
        await Assert.That(Changed(flat, bumpy)).IsGreaterThan(200);
    }

    [Test]
    public async Task AMagnifyingPaneReadsNearerItsMiddle()
    {
        RgbaImage flat = Render(Plain());
        RgbaImage lens = Render(Plain() with { Magnify = 0.25f });
        await Assert.That(Changed(flat, lens)).IsGreaterThan(200);
    }

    [Test]
    public async Task AFlatPaneKeepsItsContrastMinimumToTheEdge()
    {
        // A pane with no lens over white, under the dark theme's light text: the minimum darkens it all, edge too,
        // where it used to fade out in the outer 10 px and leave a pale ring.
        RgbaImage image = Render(Plain() with { MinContrast = 4.5f }, stripes: false);
        int edge = image.Pixel(23, 80)[0];
        int inner = image.Pixel(60, 80)[0];
        await Assert.That(Math.Abs(edge - inner)).IsLessThanOrEqualTo(6);
    }

    [Test]
    public async Task APaneWithNoSurfaceDrawsAsBefore()
    {
        RgbaImage first = Render(Plain());
        RgbaImage again = Render(Plain() with { Haze = 0, Texture = 0, Grain = 0 });
        await Assert.That(Changed(first, again)).IsEqualTo(0);
    }
}
