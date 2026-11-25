using GpuCs.Text;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

// Segoe UI Emoji (COLR version 1 with version 0 records) is painted in colour by harfbuzz-raster, as the Noto and Apple
// emoji fonts are on the other platforms.
public class WindowsEmojiTests
{
    private const string SegoeEmoji = @"C:\Windows\Fonts\seguiemj.ttf";

    // (painted, in colour, width, height, distinct colours among the opaque pixels) for the first glyph of the text.
    private static (bool Ok, bool Color, int W, int H, int Colours, uint Glyph) Paint(string emoji)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault()!;
        FontId id = fonts.Add(SegoeEmoji);
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[8];
        shaper.Shape(emoji, id, 32, ref glyphs);
        bool ok = raster.TryRasterize(id, glyphs[0].Glyph, 32, 0, out GlyphImage image);
        var seen = new HashSet<uint>();
        ReadOnlySpan<byte> px = image.Pixels;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int offset = y * image.Pitch + x * 4;
                if (image.Color && px[offset + 3] > 200)
                {
                    seen.Add((uint)((px[offset] >> 4) | ((px[offset + 1] >> 4) << 4) | ((px[offset + 2] >> 4) << 8)));
                }
            }
        }

        return (ok, image.Color, image.Width, image.Height, seen.Count, glyphs[0].Glyph);
    }

    [Test]
    [Arguments("🎉")]
    [Arguments("🚀")]
    [Arguments("🦊")]
    [Arguments("🍕")]
    [Arguments("🌈")]
    [Arguments("😀")]
    public async Task EachEmojiIsPaintedInMoreThanOneColour(string emoji)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(SegoeEmoji))
        {
            Skip.Test("needs Windows' Segoe UI Emoji");
            return;
        }

        var (painted, colour, width, height, colours, glyph) = Paint(emoji);
        Console.WriteLine(
            $"{emoji} gid {glyph}: painted {painted}, colour {colour}, {width}x{height}, {colours} colours");
        await Assert.That(painted).IsTrue();
        await Assert.That(colour).IsTrue(); // painted by harfbuzz-raster, not an outline in the text colour
        await Assert.That(colours).IsGreaterThan(1); // a white silhouette would be one colour
    }

    // Which font each emoji of a line of text comes from when the app's own font lacks it, as the Gallery's Text page
    // sets it.
    private static string[] FontsFor(string text)
    {
        using FontLibrary fonts = FontLibrary.CreateDefault()!;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[64];
        int count = shaper.Shape(text, FontId.Regular, 16, ref glyphs);
        var result = new List<string>();
        for (int i = 0; i < count; i++)
        {
            uint hi = glyphs[i].Glyph >> 16;
            int font = hi == 0 ? 0 : (int)hi - 1;
            string file = Path.GetFileName(fonts.Paths.ElementAt(font));
            result.Add($"gid {glyphs[i].Glyph & 0xFFFF} in {file} (cluster {glyphs[i].Cluster})");
        }

        return [.. result];
    }

    [Test]
    public async Task AppTextTakesItsEmojiFromTheColourFontNotAMonochromeOne()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(SegoeEmoji))
        {
            Skip.Test("needs Windows' Segoe UI Emoji");
            return;
        }

        string[] used = FontsFor("Emoji: 🎉 🚀 ✨ 🦊 🍕 🌈");
        foreach (string font in used)
        {
            Console.WriteLine(font);
        }
        // All six emoji are from seguiemj.ttf. ✨ (a BMP character with emoji presentation by default) used to take
        // Segoe UI Symbol and then the run stayed in that font, which draws 🦊 🍕 🌈 as monochrome outlines.
        await Assert.That(used.Count(font => font.Contains("seguiemj.ttf"))).IsEqualTo(6);
        await Assert.That(used.Any(font => font.Contains("seguisym.ttf"))).IsFalse();
    }
}
