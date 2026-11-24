using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Where gpu-cs hands memory to native code or takes a value from outside: each test here is a way in that read
/// freed memory, wrote past a buffer or let a NaN through before.
/// </summary>
public class NativeBoundaryTests
{
    // The library unmapped its fonts on Dispose while a shaper and a rasterizer still read them: the next text
    // they hadn't seen read unmapped memory and ended the process. A rasterizer keeps its own reference to the
    // mapping and goes on drawing; a shaper, asking the library for each run's font, is told it's disposed.
    [Test]
    public async Task NothingReadsAFontAfterItsLibraryIsDisposed()
    {
        FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null)
        {
            Console.WriteLine("No system fonts found; skipping.");
            return;
        }
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[64];
        shaper.Shape("a", FontId.Regular, 16, ref glyphs);
        raster.TryRasterize(FontId.Regular, glyphs[0].Glyph, 16, 0, out _);
        shaper.Shape("Quiz wharf vex", FontId.Regular, 16, ref glyphs);
        uint unseen = glyphs[1].Glyph;

        fonts.Dispose();
        bool drawn = raster.TryRasterize(FontId.Regular, unseen, 16, 0, out GlyphImage image);
        int width = image.Width;

        await Assert.That(drawn).IsTrue();
        await Assert.That(width).IsGreaterThan(0);
        await Assert.That(() => shaper.Shape("Jumpy", FontId.Regular, 16, ref glyphs))
            .Throws<ObjectDisposedException>();
    }

    // libunibreak wrote a byte for each character through a pointer to the span, past the end of a shorter one.
    [Test]
    public async Task LineBreaksNeedAByteForEachCharacter()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();

        await Assert.That(() => shaper.LineBreaks("a long line of words", new byte[4])).Throws<ArgumentException>();
    }

    // NaN passed Math.Clamp: a screen reader setting the colour square's value to NaN made the colour NaN.
    [Test]
    public async Task AColourRefusesNaN()
    {
        var color = new ColorState(new ColorF(0.2f, 0.4f, 0.6f, 1));
        ColorF before = color.Color;

        bool squareChanged = color.SetSv(float.NaN, 0.5f);
        bool colorChanged = color.Set(new ColorF(float.NaN, 0, 0, 1));

        await Assert.That(squareChanged).IsFalse();
        await Assert.That(colorChanged).IsFalse();
        await Assert.That(color.Color).IsEqualTo(before);
    }
}
