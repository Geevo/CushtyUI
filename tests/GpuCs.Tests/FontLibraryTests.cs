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
}
