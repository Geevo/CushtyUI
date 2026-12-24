using System.Runtime.Versioning;
using CushtyUI.Text;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A Mac's own fonts: San Francisco for the UI, and for a character it lacks the font the Mac's text system picks,
// asked of Core Text and read by CushtyUI's own font code.
[SupportedOSPlatform("macos")]
public sealed class MacFontTests
{
    private static void MacOnly()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("a Mac's fonts are on a Mac only");
        }
    }

    [Test]
    public async Task TheUiFontIsSanFrancisco()
    {
        MacOnly();
        using FontLibrary fonts = Headless.SystemFonts();
        string[] paths = [.. fonts.Paths];
        await Assert.That(Path.GetFileName(paths[0])).IsEqualTo("SFNS.ttf");
        await Assert.That(Path.GetFileName(paths[1])).IsEqualTo("SFNS.ttf");
        await Assert.That(Path.GetFileName(paths[2])).IsEqualTo("SFNSItalic.ttf");
        await Assert.That(fonts[0].Weight).IsEqualTo(400f);
        await Assert.That(fonts[1].Weight).IsEqualTo(600f);
    }

    // Code is in SF Mono where the Mac has it, regular and bold, upright and leaning; Menlo where it hasn't.
    [Test]
    public async Task MonospaceIsSanFranciscoMono()
    {
        MacOnly();
        if (!File.Exists("/System/Library/Fonts/SFNSMono.ttf"))
        {
            Skip.Test("no SF Mono on this Mac");
        }

        using FontLibrary fonts = Headless.SystemFonts();
        string[] paths = [.. fonts.Paths];
        await Assert.That(Path.GetFileName(paths[4])).IsEqualTo("SFNSMono.ttf");
        await Assert.That(Path.GetFileName(paths[5])).IsEqualTo("SFNSMono.ttf");
        await Assert.That(Path.GetFileName(paths[6])).StartsWith("SFNSMono");
        await Assert.That(fonts[4].Weight).IsEqualTo(400f);
        await Assert.That(fonts[5].Weight).IsEqualTo(700f);
    }

    [Test]
    [Arguments("日", "Han"), Arguments("ب", "Arabic"), Arguments("ש", "Hebrew"), Arguments("क", "Devanagari")]
    [Arguments("ก", "Thai"), Arguments("한", "Hangul"), Arguments("😀", "emoji"), Arguments("Ж", "Cyrillic")]
    public async Task EachScriptIsDrawnByTheFontTheMacPicks(string text, string script)
    {
        MacOnly();
        uint codepoint = (uint)char.ConvertToUtf32(text, 0);
        bool matched = CoreTextFonts.Match(codepoint, out string? path, out string? postScriptName);
        string named = $"{script}: {path} ({postScriptName})";
        Console.WriteLine(named);
        await Assert.That(matched).IsTrue().Because(named);
        await Assert.That(File.Exists(path)).IsTrue().Because(named);

        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        int count = shaper.Shape(text, FontId.Regular, 16, ref glyphs);
        await Assert.That(count).IsGreaterThan(0).Because(named);
        FontId font = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        string drawnBy = fonts[font.Value].Path;
        Console.WriteLine($"{script}: drawn by {drawnBy} face {fonts[font.Value].FaceIndex}, glyph {glyphs[0].Glyph}");
        await Assert.That(GlyphIds.Glyph(glyphs[0].Glyph)).IsNotEqualTo(0u).Because(named);
    }
}
