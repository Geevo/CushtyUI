using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Body text is drawn with more ink than FreeType's coverage gives it, more for light text on dark than for dark
/// on light. Drawn as is, coverage moved each pixel from the background towards the text's colour by exactly the
/// share of it the outline covers, so a stem about a pixel wide, landing across two pixels half covered each, read
/// grey and soft at 13 px, and light text on dark the more so, blending in the swapchain's sRGB-encoded values
/// thinning it.
/// </summary>
public class TextInkTests
{
    private const string Line = "Settings and models: the quick brown fox";
    private const float Size = 13;

    [Test]
    public async Task BodyTextIsDrawnWithMoreInkThanItsCoverageAndLightTextWithMore()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        float coverage = Coverage(fonts);
        float dark = Ink(fonts, ColorF.FromRgb(0xFFFFFF), ColorF.FromRgb(0x1A1A1A)) / coverage;
        float light = Ink(fonts, ColorF.FromRgb(0x141414), ColorF.FromRgb(0xEDEDED)) / coverage;

        // Without the correction both come to 1, to within the line's glyphs landing on other subpixel offsets.
        await Assert.That(dark).IsGreaterThan(1.08f);
        await Assert.That(light).IsGreaterThan(dark + 0.04f);

        // And not so much that the text turns bold.
        await Assert.That(light).IsLessThan(1.6f);
    }

    // The line's coverage as FreeType rasterises it, in fully covered pixels.
    private static float Coverage(FontLibrary fonts)
    {
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer rasterizer = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[64];
        int count = shaper.Shape(Line, FontId.Regular, Size, ref glyphs);
        float total = 0;
        for (int i = 0; i < count; i++)
        {
            float subpixel = glyphs[i].X - MathF.Floor(glyphs[i].X);
            if (!rasterizer.TryRasterize(FontId.Regular, GlyphIds.Glyph(glyphs[i].Glyph), Size, subpixel,
                out GlyphImage image))
            {
                continue;
            }

            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    total += image.Pixels[(y * Math.Abs(image.Pitch)) + x] / 255f;
                }
            }
        }

        return total;
    }

    // The line drawn in one colour on another, in fully inked pixels: how far each pixel moved from the background
    // towards the text's colour.
    private static float Ink(FontLibrary fonts, ColorF fill, ColorF text)
    {
        var page = new TextInkPage { Fill = fill, Ink = text };
        using var host = new HeadlessHost(page, new HeadlessOptions { Width = 360, Height = 40, Fonts = fonts });
        host.Settle();
        RgbaImage image = host.Capture();
        float background = image.Pixel(0, 0)[1];
        float span = (text.G * 255) - background;
        float total = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                total += Math.Clamp((image.Pixel(x, y)[1] - background) / span, 0, 1);
            }
        }

        return total;
    }
}

internal sealed class TextInkPage : ComponentApp
{
    public ColorF Fill;
    public ColorF Ink;

    protected override void Render()
    {
        using (Column().Grow().Fill(Fill).Pad(8))
        {
            Text("Settings and models: the quick brown fox").FontSize(13).TextColor(Ink);
        }
    }
}
