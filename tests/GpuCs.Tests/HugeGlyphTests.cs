using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A glyph bigger than the atlas can ever hold is drawn, from a smaller raster scaled up, at the size it was asked
/// for: an "I" at 6,000 px is 4,284 px tall, past the coverage page's 4,096, and was left out.
/// </summary>
public class HugeGlyphTests
{
    private const float Size = 6000;
    private const int Margin = 40;

    [Test]
    public async Task AGlyphTallerThanTheAtlasIsDrawnAtItsSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        (int left, int width, int height, int top, float ascent) = Outline(fonts);
        await Assert.That(height).IsGreaterThan(4096); // past the page, or this tests nothing

        // The line's top moved up so the letter's top is Margin px into the window.
        var page = new HugeGlyphPage { Top = Margin - (ascent - top) };
        int windowHeight = height + (4 * Margin);
        var options = new HeadlessOptions { Width = left + width + (4 * Margin), Height = windowHeight, Fonts = fonts };
        using var host = new HeadlessHost(page, options);
        host.Settle();
        (int inkWidth, int inkHeight) = InkBox(host.Capture());

        // Drawn from a raster about four times smaller, so its edges may land a few pixels off FreeType's own.
        await Assert.That(Math.Abs(inkHeight - height)).IsLessThanOrEqualTo(8);
        await Assert.That(Math.Abs(inkWidth - width)).IsLessThanOrEqualTo(8);
    }

    // The letter's bitmap at full size, as FreeType draws it on its own, and the font's ascent.
    private static (int Left, int Width, int Height, int Top, float Ascent) Outline(FontLibrary fonts)
    {
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer rasterizer = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("I", FontId.Regular, Size, ref glyphs);
        rasterizer.TryRasterize(FontId.Regular, GlyphIds.Glyph(glyphs[0].Glyph), Size, 0, out GlyphImage image);
        return (image.Left, image.Width, image.Height, image.Top, shaper.GetMetrics(FontId.Regular, Size).Ascent);
    }

    // The width and height of what differs from the window's background by more than half.
    private static (int Width, int Height) InkBox(RgbaImage image)
    {
        int background = image.Pixel(0, 0)[0];
        int left = int.MaxValue, right = -1, top = int.MaxValue, bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (Math.Abs(image.Pixel(x, y)[0] - background) > 128)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        return right < 0 ? (0, 0) : (right - left + 1, bottom - top + 1);
    }
}

internal sealed class HugeGlyphPage : UiApp
{
    public float Top;

    protected override void Render(Ui<Command> ui)
    {
        ui.Text("I").FontSize(6000).Absolute(40, Top);
    }
}
