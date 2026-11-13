using GpuCs.Text;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

/// <summary>
/// Font fallback, bidi and UAX #14 line breaking through the real HarfBuzz/FriBiDi/libunibreak/fontconfig
/// stack. Skipped (passes trivially) when no system font is found.
/// </summary>
[NotInParallel] // allocation counters
public class InternationalTextTests
{
    private static TextStyle Style(bool wrap = false, bool ellipsis = false) => new() { Font = FontId.Regular, Size = 16, Wrap = wrap, Ellipsis = ellipsis };

    private static int[] VisualClusters(TextLayout layout, int line)
    {
        TextLine l = layout.Lines[line];
        var clusters = new int[l.Count];
        for (int i = 0; i < l.Count; i++) clusters[i] = layout.Glyphs[l.Start + i].Cluster;
        return clusters;
    }

    private static string Join(int[] values) => string.Join(",", values);

    private static int RasterWidth(FreeTypeRasterizer raster, FontId font, uint glyph) =>
        raster.TryRasterize(font, glyph, 16, 0, out GlyphImage image) ? image.Width : -1;

    [Test]
    public async Task CharactersTheUiFontLacksAreDrawnWithAFallbackFont()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();

        var glyphs = new ShapedGlyph[16];
        int n = shaper.Shape("Hi 日本 ✓", FontId.Regular, 16, ref glyphs);
        await Assert.That(n).IsEqualTo(7);
        await Assert.That(GlyphIds.Font(glyphs[0].Glyph, FontId.Regular)).IsEqualTo(FontId.Regular);
        foreach (int i in new[] { 3, 4, 6 }) // 日, 本, ✓
        {
            FontId font = GlyphIds.Font(glyphs[i].Glyph, FontId.Regular);
            await Assert.That(font).IsNotEqualTo(FontId.Regular);
            await Assert.That(GlyphIds.Glyph(glyphs[i].Glyph)).IsNotEqualTo(0u); // not .notdef
            await Assert.That(RasterWidth(raster, font, GlyphIds.Glyph(glyphs[i].Glyph))).IsGreaterThan(4);
        }
        await Assert.That(glyphs[3].Advance).IsGreaterThan(12f); // an ideograph is about 1 em wide
        await Assert.That(shaper.CanRender('✓', FontId.Regular)).IsTrue();
    }

    [Test]
    public async Task HebrewInsideEnglishIsReversedForDisplay()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "abc אבג def", Style(), 0);

        await Assert.That(layout.Lines[0].Rtl).IsFalse();
        await Assert.That(Join(VisualClusters(layout, 0))).IsEqualTo("0,1,2,3,6,5,4,7,8,9,10");
        for (int i = 1; i < layout.GlyphCount; i++) await Assert.That(layout.Glyphs[i].X).IsGreaterThan(layout.Glyphs[i - 1].X);
    }

    [Test]
    public async Task ARightToLeftParagraphAlignsRightAndPutsItsStartOnTheRight()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "مرحبا بالعالم", Style(), 0); // "hello world", Arabic

        TextLine line = layout.Lines[0];
        await Assert.That(line.Rtl).IsTrue();
        int[] clusters = VisualClusters(layout, 0);
        await Assert.That(clusters[^1]).IsEqualTo(0);                     // the first letter is drawn rightmost
        await Assert.That(clusters[0]).IsGreaterThanOrEqualTo(10);        // the last letters leftmost
        await Assert.That(layout.AlignOffset(0, 500)).IsEqualTo(500 - line.Width);
        await Assert.That(layout.CaretX(0, 0)).IsEqualTo(line.Width).Within(0.01f);   // caret before the text: its right edge
        await Assert.That(layout.CaretX(13, 0)).IsEqualTo(0f).Within(0.01f);          // after it: its left edge
        await Assert.That(layout.HitTestLine(0, line.Width + 5)).IsEqualTo(0);       // a click right of the text: its start
        await Assert.That(layout.HitTestLine(0, -5)).IsEqualTo(13);                  // left of it: its end

        // Arabic letters join: shaped forms differ from the isolated ones.
        var isolated = new ShapedGlyph[8];
        var joined = new ShapedGlyph[8];
        shaper.Shape("ب", FontId.Regular, 16, ref isolated);
        shaper.Shape("ببب", FontId.Regular, 16, ref joined);
        await Assert.That(joined[1].Glyph).IsNotEqualTo(isolated[0].Glyph);
    }

    [Test]
    public async Task NumbersInsideRightToLeftTextStayLeftToRight()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "שנה 2026", Style(), 0); // "year 2026"
        await Assert.That(layout.Lines[0].Rtl).IsTrue();
        // Visual: 2026, space, then הנש (the Hebrew word reversed) on the right.
        await Assert.That(Join(VisualClusters(layout, 0))).IsEqualTo("4,5,6,7,3,2,1,0");
    }

    [Test]
    public async Task CjkWrapsBetweenIdeographsAndLatinWrapsAfterHyphens()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        if (!shaper.SupportsLineBreaking) return;
        var layout = new TextLayout();
        layout.Layout(shaper, "日本語のテキストを折り返す", Style(wrap: true), 16 * 4.5f);
        // 13 ideographs/kana at 16 px each, 4 to a 72 px line; UAX #14 allows a break between any two here.
        await Assert.That(layout.LineCount).IsEqualTo(4);
        for (int i = 0; i < layout.LineCount; i++) await Assert.That(layout.Lines[i].Width).IsLessThanOrEqualTo(16 * 4.5f);
        await Assert.That(layout.Lines[1].CharStart).IsEqualTo(4);

        layout.Layout(shaper, "well-known", Style(wrap: true), layout.Width); // force a re-layout
        float full = layout.MaxContentWidth;
        layout.Layout(shaper, "well-known", Style(wrap: true), full - 4);
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.Lines[1].CharStart).IsEqualTo(5); // "well-" | "known"
    }

    [Test]
    public async Task ThaiWrapsBetweenDictionaryWords()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        if (!shaper.SupportsThaiBreaking) return;
        const string text = "ภาษาไทยเขียนติดกัน"; // "Thai is written joined up": ภาษา|ไทย|เขียน|ติด|กัน
        var breaks = new byte[text.Length];
        shaper.LineBreaks(text, breaks);
        var allowed = new List<int>();
        for (int i = 0; i < breaks.Length - 1; i++) if (breaks[i] == LineBreak.Allow) allowed.Add(i + 1);
        await Assert.That(string.Join(",", allowed)).IsEqualTo("4,7,12,15");

        // Wrapped narrow, every line starts at a word.
        var layout = new TextLayout();
        layout.Layout(shaper, text, Style(wrap: true), 0);
        layout.Layout(shaper, text, Style(wrap: true), layout.MaxContentWidth * 0.45f);
        await Assert.That(layout.LineCount).IsGreaterThan(1);
        for (int l = 1; l < layout.LineCount; l++) await Assert.That(allowed.Contains(layout.Lines[l].CharStart)).IsTrue();
    }

    [Test]
    public async Task NaturalLineHeightFitsTheTallestFallbackFont()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var latin = new TextLayout();
        var mixed = new TextLayout();
        latin.Layout(shaper, "Hello", Style(), 0);
        mixed.Layout(shaper, "Hello 日本", Style(), 0);
        FontMetrics m = shaper.GetMetrics(FontId.Regular, 16);
        await Assert.That(latin.LineHeight).IsEqualTo(m.LineHeight).Within(0.01f);
        if (GlyphIds.Font(mixed.Glyphs[^1].Glyph, FontId.Regular) == FontId.Regular) return; // no CJK font installed
        await Assert.That(mixed.LineHeight).IsGreaterThan(latin.LineHeight); // the CJK font is taller
        await Assert.That(mixed.Glyphs[0].Y).IsGreaterThanOrEqualTo(latin.Glyphs[0].Y); // baseline moved down to fit it

        // An explicit line height is kept.
        TextStyle fixedHeight = Style() with { LineHeight = 1.2f };
        mixed.Layout(shaper, "Hello 日本", fixedHeight, 0);
        await Assert.That(mixed.LineHeight).IsEqualTo(16 * 1.2f).Within(0.01f);
    }

    [Test]
    public async Task EmojiSequencesAndFlagsAreOneGlyphFromAnEmojiFont()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[16];
        int n = shaper.Shape("👨‍👩‍👧‍👦", FontId.Regular, 16, ref glyphs); // man ZWJ woman ZWJ girl ZWJ boy
        if (GlyphIds.Font(glyphs[0].Glyph, FontId.Regular) == FontId.Regular) return; // no emoji font installed
        string emojiFont = fonts.Paths.ElementAt(GlyphIds.Font(glyphs[0].Glyph, FontId.Regular).Value);
        if (!emojiFont.Contains("Emoji", StringComparison.OrdinalIgnoreCase)) return; // only a symbol font: sequences can't join
        await Assert.That(n).IsEqualTo(1);
        await Assert.That(RasterWidth(raster, GlyphIds.Font(glyphs[0].Glyph, FontId.Regular), GlyphIds.Glyph(glyphs[0].Glyph))).IsGreaterThan(8);
        n = shaper.Shape("🇯🇵", FontId.Regular, 16, ref glyphs);
        await Assert.That(n).IsEqualTo(1);
    }

    [Test]
    public async Task EmojiArePaintedInColourFromACOLRFont()
    {
        if (!FontLibrary.ColorGlyphsSupported) return; // no cairo
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[16];
        int n = shaper.Shape("\U0001F600", FontId.Regular, 32, ref glyphs); // grinning face
        FontId font = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        if (!fonts.Paths.ElementAt(font.Value).Contains("COLR", StringComparison.OrdinalIgnoreCase)) return; // no COLR emoji font
        await Assert.That(n).IsEqualTo(1);
        var (ok, color, width, height, top, opaque, yellow, premultiplied) = Inspect(raster, font, GlyphIds.Glyph(glyphs[0].Glyph));
        await Assert.That(ok && color && premultiplied).IsTrue();
        // Roughly an em square, sitting on the baseline.
        await Assert.That(width).IsBetween(26, 36);
        await Assert.That(height).IsBetween(26, 36);
        await Assert.That(top).IsBetween(22, 32);
        // A yellow face: opaque pixels with red and green well above blue.
        await Assert.That(opaque).IsGreaterThan(width * height / 3);
        await Assert.That(yellow).IsGreaterThan(opaque / 3);
    }

    private static (bool Ok, bool Color, int Width, int Height, int Top, int Opaque, int Yellow, bool Premultiplied) Inspect(
        FreeTypeRasterizer raster, FontId font, uint glyph)
    {
        if (!raster.TryRasterize(font, glyph, 32, 0, out GlyphImage image) || !image.Color) return default;
        int yellow = 0, opaque = 0;
        bool premultiplied = true;
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                int o = y * image.Pitch + x * 4; // BGRA
                byte b = image.Pixels[o], g = image.Pixels[o + 1], r = image.Pixels[o + 2], a = image.Pixels[o + 3];
                if (a == 255) opaque++;
                if (a == 255 && r > 200 && g > 150 && b < 100) yellow++;
                if (r > a || g > a || b > a) premultiplied = false;
            }
        return (true, true, image.Width, image.Height, image.Top, opaque, yellow, premultiplied);
    }

    [Test]
    public async Task SpacesAndSymbolsNextToEmojiStayInTextFonts()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[32];
        // The emoji is seen first, so the emoji font is registered before any symbol font.
        int n = shaper.Shape("\U0001F600 \u2714 \u2764\uFE0F", FontId.Regular, 16, ref glyphs); // 😀 ✔ ❤️
        FontId emoji = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        if (emoji == FontId.Regular || !fonts.Paths.ElementAt(emoji.Value).Contains("Emoji", StringComparison.OrdinalIgnoreCase)) return;
        var spaceOnly = new ShapedGlyph[4];
        shaper.Shape(" ", FontId.Regular, 16, ref spaceOnly);
        await Assert.That(n).IsEqualTo(5); // 😀, space, ✔, space, ❤️ (the selector joins its base)
        // The space after the emoji is the UI font's (an emoji font's space is emoji-wide).
        await Assert.That(GlyphIds.Font(glyphs[1].Glyph, FontId.Regular)).IsEqualTo(FontId.Regular);
        await Assert.That(glyphs[1].Advance).IsEqualTo(spaceOnly[0].Advance);
        // ✔ defaults to text presentation: a text font, not the emoji font that also covers it.
        FontId check = GlyphIds.Font(glyphs[2].Glyph, FontId.Regular);
        await Assert.That(check).IsNotEqualTo(emoji);
        // ❤ with U+FE0F asks for emoji presentation.
        await Assert.That(GlyphIds.Font(glyphs[4].Glyph, FontId.Regular)).IsEqualTo(emoji);
    }

    [Test]
    public async Task ArabicBrokenMidWordKeepsItsJoinedForms()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        const string word = "بببببببببببب"; // one long word of joining letters
        var whole = new ShapedGlyph[32];
        int n = shaper.Shape(word, FontId.Regular, 16, ref whole);
        var layout = new TextLayout();
        layout.Layout(shaper, word, Style(wrap: true), 0);
        layout.Layout(shaper, word, Style(wrap: true), layout.MaxContentWidth * 0.5f);
        await Assert.That(layout.LineCount).IsGreaterThan(1);
        // The paragraph is shaped whole and then broken (CSS Text: shaping is kept across a soft wrap), so
        // every glyph keeps the medial/final form it has in the unbroken word.
        for (int i = 0; i < layout.GlyphCount; i++)
        {
            LayoutGlyph g = layout.Glyphs[i];
            uint expected = 0;
            for (int j = 0; j < n; j++) if (whole[j].Cluster == g.Cluster) expected = whole[j].Glyph;
            await Assert.That(g.Glyph).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task EllipsisKeepsTheStartOfRightToLeftText()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "שלום עולם ומה שלומך היום", Style(ellipsis: true), 0);
        var placed = new LayoutGlyph[64];
        float width = layout.Width * 0.5f;
        int n = layout.Place(shaper, width, 20, ref placed);
        int minX = 0, maxX = 0;
        bool hasStart = false;
        for (int i = 0; i < n; i++)
        {
            if (placed[i].X < placed[minX].X) minX = i;
            if (placed[i].X > placed[maxX].X) maxX = i;
            hasStart |= placed[i].Cluster == 0 && placed[i].Glyph != 0;
        }
        await Assert.That(hasStart).IsTrue();                          // the first letter survives
        await Assert.That(placed[minX].Cluster).IsEqualTo(0);           // the ellipsis (cluster 0, leftmost)
        await Assert.That(placed[maxX].X + placed[maxX].Advance).IsLessThanOrEqualTo(width + 0.5f);
    }

    [Test]
    public async Task MixedScriptLayoutAllocatesNothingOnceWarm()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) return;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        string a = "Inbox: שלום עולם 2026 — 日本語のテキスト ✓ مرحبا", b = "Inbox: مرحبا 2027 — 折り返す ✓ שלום עולם";
        for (int i = 0; i < 4; i++)
        {
            layout.Layout(shaper, a, Style(wrap: true), 200);
            layout.Layout(shaper, b, Style(wrap: true), 120);
        }
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            layout.Layout(shaper, a, Style(wrap: true), 200);
            layout.Layout(shaper, b, Style(wrap: true), 120);
        }
        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsEqualTo(0L);
    }
}
