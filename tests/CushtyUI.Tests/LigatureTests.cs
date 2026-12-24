using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// A font added with its ligatures off shapes each character as itself: a code editor shows <c>&lt;=</c> and
/// <c>=&gt;</c> as typed in JetBrains Mono, which joins them by default.
/// </summary>
public class LigatureTests
{
    private static string Font => Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSans-Regular.ttf");

    [Test]
    public async Task AFontWithItsLigaturesOffShapesFiAsTwoGlyphs()
    {
        using var fonts = new FontLibrary();
        FontId joined = fonts.Add(Font);
        FontId apart = fonts.Add(Font, ligatures: false);
        await Assert.That(apart).IsNotEqualTo(joined);
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        await Assert.That(shaper.Shape("fi", joined, 16, ref glyphs)).IsEqualTo(1);
        await Assert.That(shaper.Shape("fi", apart, 16, ref glyphs)).IsEqualTo(2);
    }

    [Test]
    public async Task AddingTheSameFontTheSameWayAgainGivesTheSameId()
    {
        using var fonts = new FontLibrary();
        FontId first = fonts.Add(Font, ligatures: false);
        await Assert.That(fonts.Add(Font, ligatures: false)).IsEqualTo(first);
    }
}
