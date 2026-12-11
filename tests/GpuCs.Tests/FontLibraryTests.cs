using GpuCs.Text;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

/// <summary>The faces a default font library registers.</summary>
public class FontLibraryTests
{
    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    // Checksums, code and a hex viewer are set in a monospace face, as CSS's ui-monospace: each app looked for one in
    // the system's font folders itself. The default library has one as FontId.Monospace, where "i" and "W" are one
    // width, as they aren't in the UI face.
    [Test]
    public async Task TheDefaultFontsHaveAMonospaceFace()
    {
        var files = new UiFontFiles
        {
            Regular = Path.Combine(FontDir, "NotoSans-Regular.ttf"),
            Monospace = Path.Combine(FontDir, "NotoSansMono-Regular.ttf"),
        };
        using FontLibrary fonts = FontLibrary.CreateDefault(files)!;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("iW", FontId.Monospace, 16, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsEqualTo(glyphs[1].Advance);
        shaper.Shape("iW", FontId.Regular, 16, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsLessThan(glyphs[1].Advance);
    }

    // A file highlighted in the monospace face has bold headings and italic comments: WithBold turned every face but
    // the UI's four into the sans bold, and WithItalic left them upright. The family keeps its own bold, and leans its
    // upright faces where it has no italic (Noto Sans Mono), as a browser does.
    [Test]
    public async Task TheMonospaceFamilyKeepsItsFaceWhenBoldOrItalic()
    {
        var files = new UiFontFiles
        {
            Regular = Path.Combine(FontDir, "NotoSans-Regular.ttf"),
            Monospace = Path.Combine(FontDir, "NotoSansMono-Regular.ttf"),
        };
        using FontLibrary fonts = FontLibrary.CreateDefault(files)!;
        await Assert.That(FontId.Monospace.WithBold()).IsEqualTo(FontId.MonospaceBold);
        await Assert.That(FontId.Monospace.WithItalic()).IsEqualTo(FontId.MonospaceItalic);
        await Assert.That(FontId.MonospaceBold.WithItalic()).IsEqualTo(FontId.MonospaceBoldItalic);
        await Assert.That(FontId.MonospaceItalic.WithBold()).IsEqualTo(FontId.MonospaceBoldItalic);
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("iW", FontId.Monospace.WithBold(), 16, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsEqualTo(glyphs[1].Advance);

        shaper.Shape("l", FontId.Monospace, 48, ref glyphs);
        uint letter = glyphs[0].Glyph;
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        await Assert.That(Lean(raster, FontId.Monospace, letter)).IsLessThan(2);
        await Assert.That(Lean(raster, FontId.MonospaceItalic, letter)).IsGreaterThan(5);
    }

    // An app's code face, IBM Plex Mono with a Medium for its bold, was found only when renamed -Bold (found porting
    // the app). The app names its monospace bold now; here a proportional face, so its advances tell which face was used.
    [Test]
    public async Task AnAppNamesItsMonospaceBold()
    {
        var files = new UiFontFiles
        {
            Regular = Path.Combine(FontDir, "NotoSans-Regular.ttf"),
            Monospace = Path.Combine(FontDir, "NotoSansMono-Regular.ttf"),
            MonospaceBold = Path.Combine(FontDir, "NotoSans-SemiBold.ttf"),
        };
        using FontLibrary fonts = FontLibrary.CreateDefault(files)!;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("iW", FontId.MonospaceBold, 16, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsLessThan(glyphs[1].Advance);
        shaper.Shape("iW", FontId.Monospace, 16, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsEqualTo(glyphs[1].Advance);
    }

    // How far right the ink of a glyph's top row starts against its bottom row's, in pixels.
    private static int Lean(FreeTypeRasterizer raster, FontId font, uint glyph)
    {
        raster.TryRasterize(font, glyph, 48, 0, out GlyphImage image);
        return FirstInk(image, 0) - FirstInk(image, image.Height - 1);
    }

    private static int FirstInk(GlyphImage image, int row)
    {
        for (int x = 0; x < image.Width; x++)
        {
            if (image.Pixels[(row * image.Pitch) + x] > 128)
            {
                return x;
            }
        }

        return -1;
    }
}
