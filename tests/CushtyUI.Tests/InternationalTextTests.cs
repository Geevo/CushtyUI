using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// Font fallback, bidi and UAX #14 line breaking through the real HarfBuzz/FriBiDi/libunibreak/fontconfig
/// stack. Skipped (passes trivially) when no system font is found.
/// </summary>
[NotInParallel] // allocation counters
public class InternationalTextTests
{
    private static TextStyle Style(bool wrap = false, bool ellipsis = false) =>
        new() { Font = FontId.Regular, Size = 16, Wrap = wrap, Ellipsis = ellipsis };

    private static int[] VisualClusters(TextLayout layout, int line)
    {
        TextLine textLine = layout.Lines[line];
        var clusters = new int[textLine.Count];
        for (int i = 0; i < textLine.Count; i++)
        {
            clusters[i] = layout.Glyphs[textLine.Start + i].Cluster;
        }

        return clusters;
    }

    private static string Join(int[] values) => string.Join(",", values);

    private static int RasterWidth(FontRasterizer raster, FontId font, uint glyph) =>
        raster.TryRasterize(font, glyph, 16, 0, out GlyphImage image) ? image.Width : -1;

    [Test]
    public async Task CharactersTheUiFontLacksAreDrawnWithAFallbackFont()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "日本 ✓", "CJK and symbol font");
        using FontShaper shaper = fonts.CreateShaper();
        using FontRasterizer raster = fonts.CreateRasterizer();

        var glyphs = new ShapedGlyph[16];
        int count = shaper.Shape("Hi 日本 ✓", FontId.Regular, 16, ref glyphs);
        await Assert.That(count).IsEqualTo(7);
        await Assert.That(GlyphIds.Font(glyphs[0].Glyph, FontId.Regular)).IsEqualTo(FontId.Regular);
        // Only what the UI font lacks needs another: a UI font may have a ✓ of its own.
        FontFace ui = FontFace.Open(File.ReadAllBytes(fonts.Paths.First()), 0, out _)!;
        foreach (int index in new[] { 3, 4, 6 }) // 日, 本, ✓
        {
            FontId font = GlyphIds.Font(glyphs[index].Glyph, FontId.Regular);
            char character = "Hi 日本 ✓"[index];
            if (ui.GlyphIndex(character) == 0)
            {
                await Assert.That(font).IsNotEqualTo(FontId.Regular).Because($"'{character}'");
            }

            await Assert.That(GlyphIds.Glyph(glyphs[index].Glyph)).IsNotEqualTo(0u); // not .notdef
            await Assert.That(RasterWidth(raster, font, GlyphIds.Glyph(glyphs[index].Glyph))).IsGreaterThan(4);
        }

        await Assert.That(glyphs[3].Advance).IsGreaterThan(12f); // an ideograph is about 1 em wide
        await Assert.That(shaper.CanRender('✓', FontId.Regular)).IsTrue();
    }

    [Test]
    public async Task HebrewInsideEnglishIsReversedForDisplay()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "abc אבג def", Style(), 0);

        await Assert.That(layout.Lines[0].Rtl).IsFalse();
        await Assert.That(Join(VisualClusters(layout, 0))).IsEqualTo("0,1,2,3,6,5,4,7,8,9,10");
        for (int i = 1; i < layout.GlyphCount; i++)
        {
            await Assert.That(layout.Glyphs[i].X).IsGreaterThan(layout.Glyphs[i - 1].X);
        }
    }

    [Test]
    public async Task ARightToLeftParagraphAlignsRightAndPutsItsStartOnTheRight()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "مرحبا بالعالم", "Arabic font");
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "مرحبا بالعالم", Style(), 0); // "hello world", Arabic

        TextLine line = layout.Lines[0];
        await Assert.That(line.Rtl).IsTrue();
        int[] clusters = VisualClusters(layout, 0);
        await Assert.That(clusters[^1]).IsEqualTo(0);                     // the first letter is drawn rightmost
        await Assert.That(clusters[0]).IsGreaterThanOrEqualTo(10);        // the last letters leftmost
        await Assert.That(layout.AlignOffset(0, 500)).IsEqualTo(500 - line.Width);
        // caret before the text: its right edge
        await Assert.That(layout.CaretX(0, 0)).IsEqualTo(line.Width).Within(0.01f);
        await Assert.That(layout.CaretX(13, 0)).IsEqualTo(0f).Within(0.01f);          // after it: its left edge
        // a click right of the text: its start
        await Assert.That(layout.HitTestLine(0, line.Width + 5)).IsEqualTo(0);
        await Assert.That(layout.HitTestLine(0, -5)).IsEqualTo(13);                  // left of it: its end

        // Arabic letters join: shaped forms differ from the isolated ones.
        var isolated = new ShapedGlyph[8];
        var joined = new ShapedGlyph[8];
        shaper.Shape("ب", FontId.Regular, 16, ref isolated);
        shaper.Shape("ببب", FontId.Regular, 16, ref joined);
        await Assert.That(joined[1].Glyph).IsNotEqualTo(isolated[0].Glyph);
    }

    // A line of code that starts with a Hebrew string ran right to left: it aligned right and its quote marks moved.
    [Test]
    public async Task ASetDirectionOverridesTheFirstStrongCharacter()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        TextStyle leftToRight = Style() with { Direction = TextDirection.LeftToRight };
        layout.Layout(shaper, "שנה = year;", leftToRight, 0);
        await Assert.That(layout.Lines[0].Rtl).IsFalse();
        await Assert.That(layout.AlignOffset(0, 500)).IsEqualTo(0f);
        // The Hebrew word, reversed, comes first on the left.
        await Assert.That(Join(VisualClusters(layout, 0)[..3])).IsEqualTo("2,1,0");

        TextStyle rightToLeft = Style() with { Direction = TextDirection.RightToLeft };
        layout.Layout(shaper, "year = 2026", rightToLeft, 0);
        await Assert.That(layout.Lines[0].Rtl).IsTrue();
        await Assert.That(layout.AlignOffset(0, 500)).IsEqualTo(500 - layout.Lines[0].Width);

        layout.Layout(shaper, "שנה = year;", Style(), 0);
        await Assert.That(layout.Lines[0].Rtl).IsTrue();
    }

    internal sealed class CodeApp : App<int>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1)).Pad(20);
            using (Column(id: 1, role: Role.Group, label: "Code").Width(400))
            {
                var style = new RichTextStyle { CodeFill = new ColorF(0, 0, 0, 1) };
                CodeBlock("\"שלום\" + name;\nnext();", style: style);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ACodeLineStartingWithAHebrewStringStartsAtTheLeft()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "שלום", "Hebrew font");
        using var host = new HeadlessHost(
            new CodeApp(), new HeadlessOptions { Width = 500, Height = 200, Fonts = fonts });
        host.Settle();
        RectF code = host.Find("Code").Bounds;
        RgbaImage image = host.Capture();
        // The leftmost lit pixel of the first line: just inside the block's 12 px padding, not 300 px along.
        int leftmost = int.MaxValue;
        for (int y = (int)code.Y + 10; y < (int)code.Y + 26; y++)
        {
            for (int x = (int)code.X; x < (int)code.Right; x++)
            {
                if (image.Pixel(x, y)[0] > 80)
                {
                    leftmost = Math.Min(leftmost, x);
                    break;
                }
            }
        }

        await Assert.That(leftmost - code.X).IsLessThan(20f);
    }

    internal sealed class NameApp : App<int>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1)).Pad(20);
            Text("שלום.txt", id: 1, role: Role.Group, label: "Name")
                .Width(400)
                .TextColor(new ColorF(1, 1, 1, 1));
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // The leftmost lit pixel of a file's name, from its box's left edge.
    private static float NameStart(FontLibrary fonts, Theme theme)
    {
        using var host = new HeadlessHost(
            new NameApp { Theme = theme }, new HeadlessOptions { Width = 500, Height = 100, Fonts = fonts });
        host.Settle();
        RectF name = host.Find("Name").Bounds;
        RgbaImage image = host.Capture();
        int leftmost = int.MaxValue;
        for (int y = (int)name.Y; y < (int)name.Bottom; y++)
        {
            for (int x = (int)name.X; x < (int)name.Right; x++)
            {
                if (image.Pixel(x, y)[0] > 80)
                {
                    leftmost = Math.Min(leftmost, x);
                    break;
                }
            }
        }

        return leftmost - name.X;
    }

    // An app port showing archive names had to set each text's direction, or a Hebrew name aligned right and showed
    // as "txt.שלום": a page's text is left to right unless its theme or the text says otherwise, as a browser's is.
    [Test]
    public async Task TextIsLeftToRightUnlessTheThemeSaysOtherwise()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "שלום", "Hebrew font");
        float byDefault = NameStart(fonts, Theme.Dark);
        float auto = NameStart(fonts, Theme.Dark with { TextDirection = TextDirection.Auto });
        await Assert.That(byDefault).IsLessThan(4f);
        await Assert.That(auto).IsGreaterThan(200f);
    }

    [Test]
    public async Task NumbersInsideRightToLeftTextStayLeftToRight()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "שנה 2026", Style(), 0); // "year 2026"
        await Assert.That(layout.Lines[0].Rtl).IsTrue();
        // Visual: 2026, space, then הנש (the Hebrew word reversed) on the right.
        await Assert.That(Join(VisualClusters(layout, 0))).IsEqualTo("4,5,6,7,3,2,1,0");
    }

    [Test]
    public async Task CjkWrapsBetweenIdeographsAndLatinWrapsAfterHyphens()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "日本語のテキストを折り返す", "CJK font");
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "日本語のテキストを折り返す", Style(wrap: true), 16 * 4.5f);
        // 13 ideographs/kana at 16 px each, 4 to a 72 px line; UAX #14 allows a break between any two here.
        await Assert.That(layout.LineCount).IsEqualTo(4);
        for (int i = 0; i < layout.LineCount; i++)
        {
            await Assert.That(layout.Lines[i].Width).IsLessThanOrEqualTo(16 * 4.5f);
        }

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
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        if (!shaper.SupportsThaiBreaking)
        {
            Skip.Test("this build has no Thai breaking");
        }

        const string Thai = "ภาษาไทยเขียนติดกัน"; // "Thai is written joined up": ภาษา|ไทย|เขียน|ติด|กัน
        var breaks = new byte[Thai.Length];
        shaper.LineBreaks(Thai, breaks);
        var allowed = new List<int>();
        for (int i = 0; i < breaks.Length - 1; i++)
        {
            if (breaks[i] == LineBreak.Allow)
            {
                allowed.Add(i + 1);
            }
        }

        await Assert.That(string.Join(",", allowed)).IsEqualTo("4,7,12,15");

        // Wrapped narrow, every line starts at a word.
        var layout = new TextLayout();
        layout.Layout(shaper, Thai, Style(wrap: true), 0);
        layout.Layout(shaper, Thai, Style(wrap: true), layout.MaxContentWidth * 0.45f);
        await Assert.That(layout.LineCount).IsGreaterThan(1);
        for (int line = 1; line < layout.LineCount; line++)
        {
            await Assert.That(allowed.Contains(layout.Lines[line].CharStart)).IsTrue();
        }
    }

    [Test]
    [Arguments("ພາສາລາວ", "4")]          // Lao "Lao language": ພາສາ|ລາວ
    [Arguments("ខ្ញុំស្រលាញ់អ្នក", "5,12")]   // Khmer "I love you": ខ្ញុំ|ស្រលាញ់|អ្នក
    [Arguments("ខ្ញុំទៅផ្សារ", "5,7")]       // Khmer "I go to the market": ខ្ញុំ|ទៅ|ផ្សារ
    [Arguments("မြန်မာစာ", "6")]          // Myanmar "Burmese script": မြန်မာ|စာ
    [Arguments("ພາສາລາວ ខ្ញុំទៅផ្សារ", "4,8,13,15")] // a space between runs still breaks
    public async Task DictionaryScriptsWrapBetweenWords(string text, string expected)
    {
        using FontLibrary fonts = Headless.SystemFonts();
        if (!FontShaper.SupportsDictionaryBreaking)
        {
            Skip.Test("this build has no dictionary line breaking");
        }

        using FontShaper shaper = fonts.CreateShaper();
        var breaks = new byte[text.Length];
        shaper.LineBreaks(text, breaks);
        var allowed = new List<int>();
        for (int i = 0; i < breaks.Length - 1; i++)
        {
            if (breaks[i] == LineBreak.Allow)
            {
                allowed.Add(i + 1);
            }
        }

        await Assert.That(string.Join(",", allowed)).IsEqualTo(expected);
    }

    // A hand-made CBDT font (Fonts/make_cbdt_test_font.py): U+1F600 with a 32 ppem strike (left half red,
    // right half blue) and a 64 ppem strike (green). Pixels are premultiplied BGRA.
    private static readonly string CbdtFont = Path.Combine(AppContext.BaseDirectory, "Fonts", "CbdtTest.ttf");

    private static (int W, int H, byte[] Pixels) Raster(FontRasterizer raster, FontId font, uint glyph, float size)
    {
        if (!raster.TryRasterize(font, glyph, size, 0, out GlyphImage image) || !image.Color)
        {
            return (0, 0, []);
        }

        return (image.Width, image.Height, image.Pixels.ToArray());
    }

    [Test]
    public async Task ColourBitmapEmojiComeFromTheNearestStrikeScaledToSize()
    {
        using FontLibrary fonts = Headless.TextFontAlone();
        if (!FontLibrary.ColorBitmapsSupported)
        {
            Skip.Test("this build draws no colour bitmap fonts");
        }

        fonts.DiscoverFallbacks = false;
        await Assert.That(fonts.AddFallback(CbdtFont, emoji: true)).IsTrue();
        using FontShaper shaper = fonts.CreateShaper();
        using FontRasterizer raster = fonts.CreateRasterizer();

        var glyphs = new ShapedGlyph[8];
        int count = shaper.Shape("a😀", FontId.Regular, 16, ref glyphs);
        await Assert.That(count).IsEqualTo(2);
        FontId font = GlyphIds.Font(glyphs[1].Glyph, FontId.Regular);
        uint glyph = GlyphIds.Glyph(glyphs[1].Glyph);
        await Assert.That(font).IsNotEqualTo(FontId.Regular);
        await Assert.That(glyph).IsEqualTo(1u);
        await Assert.That(glyphs[1].Advance).IsEqualTo(16f); // hmtx: 1 em

        // 16 px: the 32 strike halved. Left column red (B,G,R,A = 0,0,255,255), right column blue.
        var (width, height, px) = Raster(raster, font, glyph, 16);
        await Assert.That(width).IsEqualTo(16);
        await Assert.That(height).IsEqualTo(16);
        await Assert.That(px[(8 * 16 + 0) * 4 + 2]).IsEqualTo((byte)255);
        await Assert.That(px[(8 * 16 + 0) * 4 + 0]).IsEqualTo((byte)0);
        await Assert.That(px[(8 * 16 + 15) * 4 + 0]).IsEqualTo((byte)255);
        await Assert.That(px[(8 * 16 + 15) * 4 + 3]).IsEqualTo((byte)255);

        // 12 px: a non-integer shrink averages the columns either side of the colour edge.
        (width, height, px) = Raster(raster, font, glyph, 12);
        await Assert.That(width).IsEqualTo(12);
        await Assert.That(px[(6 * 12 + 0) * 4 + 2]).IsEqualTo((byte)255);
        await Assert.That(px[(6 * 12 + 11) * 4 + 0]).IsEqualTo((byte)255);
        await Assert.That(px[(6 * 12 + 5) * 4 + 3]).IsEqualTo((byte)255); // opaque throughout

        // 40 px: the smallest strike at least that large (64, green).
        (width, height, px) = Raster(raster, font, glyph, 40);
        await Assert.That(width).IsEqualTo(40);
        await Assert.That(px[(20 * 40 + 20) * 4 + 1]).IsEqualTo((byte)255);
        await Assert.That(px[(20 * 40 + 20) * 4 + 2]).IsEqualTo((byte)0);

        // 100 px: bigger than every strike, so the largest is stretched.
        (width, _, px) = Raster(raster, font, glyph, 100);
        await Assert.That(width).IsEqualTo(100);
        await Assert.That(px[(50 * 100 + 50) * 4 + 1]).IsEqualTo((byte)255);

        // An outline glyph after a bitmap one still gets its own size.
        (width, _, _) = Raster(raster, font, glyph, 16);
        await Assert.That(RasterWidth(raster, FontId.Regular, GlyphIds.Glyph(glyphs[0].Glyph))).IsGreaterThan(4);
    }

    [Test]
    public async Task ColourBitmapGlyphsGoToTheColourAtlasPage()
    {
        using FontLibrary fonts = Headless.TextFontAlone();
        if (!FontLibrary.ColorBitmapsSupported)
        {
            Skip.Test("this build draws no colour bitmap fonts");
        }

        fonts.DiscoverFallbacks = false;
        fonts.AddFallback(CbdtFont, emoji: true);
        using FontShaper shaper = fonts.CreateShaper();
        using FontRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[8];
        shaper.Shape("😀", FontId.Regular, 20, ref glyphs);
        var cache = new GlyphCache(raster);
        GlyphEntry entry = cache.Get(GlyphIds.Font(glyphs[0].Glyph, FontId.Regular), GlyphIds.Glyph(glyphs[0].Glyph),
            20, 0);
        await Assert.That(entry.Color).IsTrue();
        await Assert.That((int)entry.Width).IsEqualTo(20);
        await Assert.That(cache.Color).IsNotNull();
    }

    [Test]
    public async Task NaturalLineHeightFitsTheTallestFontOnEachLine()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var latin = new TextLayout();
        var mixed = new TextLayout();
        latin.Layout(shaper, "Hello", Style(), 0);
        mixed.Layout(shaper, "Hello 日本", Style(), 0);
        FontMetrics metrics = shaper.GetMetrics(FontId.Regular, 16);
        await Assert.That(latin.LineHeight).IsEqualTo(metrics.LineHeight).Within(0.01f);
        await Assert.That(latin.Lines[0].Height).IsEqualTo(metrics.LineHeight).Within(0.01f);
        if (GlyphIds.Font(mixed.Glyphs[^1].Glyph, FontId.Regular) == FontId.Regular)
        {
            Skip.Test("no CJK font installed");
        }

        // The line fits the taller of the two fonts above the baseline and below it, with the UI font's line gap:
        // taller than a Latin line where the CJK font reaches further (Microsoft YaHei, Noto Sans CJK), as tall where
        // its ascent and descent fall within the UI font's (Hiragino beside Arial on macOS), its tall line gap unused.
        FontMetrics cjk = shaper.GetMetrics(GlyphIds.Font(mixed.Glyphs[^1].Glyph, FontId.Regular), 16);
        float fitted = MathF.Max(metrics.Ascent, cjk.Ascent) + MathF.Max(metrics.Descent, cjk.Descent)
            + metrics.LineGap;
        await Assert.That(mixed.Lines[0].Height).IsEqualTo(fitted).Within(0.01f);
        if (cjk.Ascent > metrics.Ascent || cjk.Descent > metrics.Descent)
        {
            await Assert.That(mixed.Lines[0].Height).IsGreaterThan(latin.Lines[0].Height);
        }

        await Assert.That(mixed.Height).IsEqualTo(mixed.Lines[0].Height);
        await Assert.That(mixed.Glyphs[0].Y).IsGreaterThanOrEqualTo(latin.Glyphs[0].Y); // baseline moved down to fit it

        // Per line: a Latin line keeps the UI font's height, the CJK line fits its font, and they stack.
        var lines = new TextLayout();
        lines.Layout(shaper, "Hello\n日本語\nWorld", Style(), 0);
        await Assert.That(lines.LineCount).IsEqualTo(3);
        TextLine first = lines.Lines[0], second = lines.Lines[1], third = lines.Lines[2];
        await Assert.That(first.Height).IsEqualTo(metrics.LineHeight).Within(0.01f);
        await Assert.That(third.Height).IsEqualTo(metrics.LineHeight).Within(0.01f);
        await Assert.That(second.Height).IsEqualTo(mixed.Lines[0].Height).Within(0.01f);
        await Assert.That(second.Top).IsEqualTo(first.Top + first.Height).Within(0.001f);
        await Assert.That(third.Top).IsEqualTo(second.Top + second.Height).Within(0.001f);
        await Assert.That(lines.Height).IsEqualTo(third.Top + third.Height).Within(0.001f);
        foreach (TextLine line in lines.Lines.ToArray())
        {
            await Assert.That(line.Baseline).IsGreaterThan(line.Top);
            await Assert.That(lines.Glyphs[line.Start].Y).IsEqualTo(line.Baseline).Within(0.001f);
        }
        // Hit testing follows the uneven lines.
        await Assert.That(lines.LineAt(second.Top + 0.5f)).IsEqualTo(1);
        await Assert.That(lines.LineAt(second.Top - 0.5f)).IsEqualTo(0);
        await Assert.That(lines.LineAt(third.Top + 1)).IsEqualTo(2);
        await Assert.That(lines.HitTest(0, third.Top + 1)).IsEqualTo(lines.Lines[2].CharStart);

        // An explicit line height is kept, for every line.
        TextStyle fixedHeight = Style() with { LineHeight = 1.2f };
        lines.Layout(shaper, "Hello\n日本語\nWorld", fixedHeight, 0);
        await Assert.That(lines.LineHeight).IsEqualTo(16 * 1.2f).Within(0.01f);
        foreach (TextLine line in lines.Lines.ToArray())
        {
            await Assert.That(line.Height).IsEqualTo(16 * 1.2f).Within(0.01f);
        }

        await Assert.That(lines.Height).IsEqualTo(3 * 16 * 1.2f).Within(0.01f);
    }

    [Test]
    public async Task EmojiSequencesAndFlagsAreOneGlyphFromAnEmojiFont()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[16];
        int count = shaper.Shape("👨‍👩‍👧‍👦", FontId.Regular, 16, ref glyphs); // man ZWJ woman ZWJ girl ZWJ boy
        if (GlyphIds.Font(glyphs[0].Glyph, FontId.Regular) == FontId.Regular)
        {
            Skip.Test("no emoji font installed");
        }

        string emojiFont = fonts.Paths.ElementAt(GlyphIds.Font(glyphs[0].Glyph, FontId.Regular).Value);
        if (!emojiFont.Contains("Emoji", StringComparison.OrdinalIgnoreCase))
        {
            Skip.Test("only a symbol font, in which sequences can't join");
        }

        await Assert.That(count).IsEqualTo(1);
        FontId fallback = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        await Assert.That(RasterWidth(raster, fallback, GlyphIds.Glyph(glyphs[0].Glyph))).IsGreaterThan(8);
        count = shaper.Shape("🇯🇵", FontId.Regular, 16, ref glyphs);
        await Assert.That(count).IsEqualTo(1);
    }

    [Test]
    public async Task EmojiArePaintedInColourFromACOLRFont()
    {
        if (!FontLibrary.ColorGlyphsSupported)
        {
            Skip.Test("this build draws no COLR glyphs (no cairo)");
        }

        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[16];
        int count = shaper.Shape("\U0001F600", FontId.Regular, 32, ref glyphs); // grinning face
        FontId font = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        if (!fonts.Paths.ElementAt(font.Value).Contains("COLR", StringComparison.OrdinalIgnoreCase))
        {
            Skip.Test("no COLR emoji font installed");
        }

        await Assert.That(count).IsEqualTo(1);
        var (ok, color, width, height, top, opaque, yellow, premultiplied) = Inspect(raster, font,
            GlyphIds.Glyph(glyphs[0].Glyph));
        await Assert.That(ok && color && premultiplied).IsTrue();
        // Roughly an em square, sitting on the baseline.
        await Assert.That(width).IsBetween(26, 36);
        await Assert.That(height).IsBetween(26, 36);
        await Assert.That(top).IsBetween(22, 32);
        // A yellow face: opaque pixels with red and green well above blue.
        await Assert.That(opaque).IsGreaterThan(width * height / 3);
        await Assert.That(yellow).IsGreaterThan(opaque / 3);
    }

    private static (bool Ok, bool Color, int Width, int Height, int Top, int Opaque, int Yellow, bool Premultiplied)
        Inspect(FontRasterizer raster, FontId font, uint glyph)
    {
        if (!raster.TryRasterize(font, glyph, 32, 0, out GlyphImage image) || !image.Color)
        {
            return default;
        }

        int yellow = 0, opaque = 0;
        bool premultiplied = true;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int offset = y * image.Pitch + x * 4; // BGRA
                byte blue = image.Pixels[offset], green = image.Pixels[offset + 1], red = image.Pixels[offset + 2],
                    alpha = image.Pixels[offset + 3];
                if (alpha == 255)
                {
                    opaque++;
                }

                if (alpha == 255 && red > 200 && green > 150 && blue < 100)
                {
                    yellow++;
                }

                if (red > alpha || green > alpha || blue > alpha)
                {
                    premultiplied = false;
                }
            }
        }

        return (true, true, image.Width, image.Height, image.Top, opaque, yellow, premultiplied);
    }

    [Test]
    public async Task SpacesAndSymbolsNextToEmojiStayInTextFonts()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[32];
        // The emoji is seen first, so the emoji font is registered before any symbol font.
        int count = shaper.Shape("\U0001F600 \u2714 \u2764\uFE0F", FontId.Regular, 16, ref glyphs); // 😀 ✔ ❤️
        FontId emoji = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        if (emoji == FontId.Regular
            || !fonts.Paths.ElementAt(emoji.Value).Contains("Emoji", StringComparison.OrdinalIgnoreCase))
        {
            Skip.Test("no emoji font installed");
        }

        var spaceOnly = new ShapedGlyph[4];
        shaper.Shape(" ", FontId.Regular, 16, ref spaceOnly);
        await Assert.That(count).IsEqualTo(5); // 😀, space, ✔, space, ❤️ (the selector joins its base)
        // The space after the emoji is the UI font's (an emoji font's space is emoji-wide).
        await Assert.That(GlyphIds.Font(glyphs[1].Glyph, FontId.Regular)).IsEqualTo(FontId.Regular);
        await Assert.That(glyphs[1].Advance).IsEqualTo(spaceOnly[0].Advance);
        // ✔ defaults to text presentation: a text font, not the emoji font that also covers it.
        FontId check = GlyphIds.Font(glyphs[2].Glyph, FontId.Regular);
        await Assert.That(check).IsNotEqualTo(emoji);
        // ❤ with U+FE0F asks for emoji presentation.
        await Assert.That(GlyphIds.Font(glyphs[4].Glyph, FontId.Regular)).IsEqualTo(emoji);
    }

    // What an emoji font doesn't join, a joiner between two faces that make no sequence or a selector it has no
    // variant for, leaves no glyph: kept, each was the font's space with no advance, a glyph a caret and a count meet
    // (Apple Color Emoji's ❤ U+FE0F was two).
    [Test]
    public async Task WhatAnEmojiFontDoesNotJoinLeavesNoGlyph()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        int count = shaper.Shape("\U0001F600\u200D\U0001F600", FontId.Regular, 16, ref glyphs); // 😀 ZWJ 😀
        FontId emoji = GlyphIds.Font(glyphs[0].Glyph, FontId.Regular);
        if (!fonts[emoji.Value].Emoji)
        {
            Skip.Test("no emoji font installed");
        }

        await Assert.That(count).IsEqualTo(2);
        await Assert.That(GlyphIds.Font(glyphs[1].Glyph, FontId.Regular)).IsEqualTo(emoji);
        await Assert.That(glyphs[1].X).IsEqualTo(glyphs[0].Advance);

        count = shaper.Shape("\U0001F600\uFE0E", FontId.Regular, 16, ref glyphs); // 😀 asked for as text
        await Assert.That(count).IsEqualTo(1);
    }

    [Test]
    public async Task ArabicBrokenMidWordKeepsItsJoinedForms()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        const string Word = "بببببببببببب"; // one long word of joining letters
        var whole = new ShapedGlyph[32];
        int count = shaper.Shape(Word, FontId.Regular, 16, ref whole);
        var layout = new TextLayout();
        layout.Layout(shaper, Word, Style(wrap: true), 0);
        layout.Layout(shaper, Word, Style(wrap: true), layout.MaxContentWidth * 0.5f);
        await Assert.That(layout.LineCount).IsGreaterThan(1);
        // The paragraph is shaped whole and then broken (CSS Text: shaping is kept across a soft wrap), so
        // every glyph keeps the medial/final form it has in the unbroken word. A font may draw a letter as more than
        // one glyph (a Mac's Arabic does), each of them the word's.
        for (int i = 0; i < layout.GlyphCount; i++)
        {
            LayoutGlyph glyph = layout.Glyphs[i];
            bool inWord = false;
            for (int j = 0; j < count; j++)
            {
                inWord |= whole[j].Cluster == glyph.Cluster && whole[j].Glyph == glyph.Glyph;
            }

            await Assert.That(inWord).IsTrue().Because($"glyph {glyph.Glyph} of letter {glyph.Cluster}");
        }
    }

    [Test]
    public async Task EllipsisKeepsTheStartOfRightToLeftText()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, "שלום עולם ומה שלומך היום", "Hebrew font");
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        layout.Layout(shaper, "שלום עולם ומה שלומך היום", Style(ellipsis: true), 0);
        var placed = new LayoutGlyph[64];
        float width = layout.Width * 0.5f;
        int count = layout.Place(shaper, width, 20, ref placed);
        int minX = 0, maxX = 0;
        bool hasStart = false;
        for (int i = 0; i < count; i++)
        {
            if (placed[i].X < placed[minX].X)
            {
                minX = i;
            }

            if (placed[i].X > placed[maxX].X)
            {
                maxX = i;
            }

            hasStart |= placed[i].Cluster == 0 && placed[i].Glyph != 0;
        }

        await Assert.That(hasStart).IsTrue();                          // the first letter survives
        // the ellipsis (no character of its own, leftmost)
        await Assert.That(placed[minX].Cluster).IsEqualTo(-1);
        await Assert.That(placed[maxX].X + placed[maxX].Advance).IsLessThanOrEqualTo(width + 0.5f);
    }

    // The side cut was the page's: a Hebrew title on an English page lost its first words, and an English one on a
    // right-to-left page. The end that gives way is the words' own; a line with both ways in it ends as its page does.
    [Test]
    [Arguments("שלום עולם ומה שלומך היום", TextDirection.LeftToRight, true)]
    [Arguments("Meeting notes for the week.", TextDirection.RightToLeft, false)]
    [Arguments("Meeting notes for the week", TextDirection.LeftToRight, false)]
    [Arguments("Notes שלום עולם ומה שלומך", TextDirection.LeftToRight, false)]
    [Arguments("שלום עולם ומה Meeting notes", TextDirection.RightToLeft, true)]
    public async Task AnEllipsisCutsTheWordsOwnEnd(string text, TextDirection page, bool onLeft)
    {
        using FontLibrary fonts = Headless.SystemFonts();
        Headless.SkipUnlessDrawn(fonts, text, "Hebrew font");
        using FontShaper shaper = fonts.CreateShaper();
        await Assert.That(EllipsisIsOnLeft(EllipsisAt.End)).IsEqualTo(onLeft);
        await Assert.That(EllipsisIsOnLeft(EllipsisAt.Start)).IsNotEqualTo(onLeft);

        bool EllipsisIsOnLeft(EllipsisAt at)
        {
            var layout = new TextLayout();
            layout.Layout(shaper, text, Style(ellipsis: true) with { Direction = page, EllipsisAt = at }, 0);
            var placed = new LayoutGlyph[64];
            int count = layout.Place(shaper, layout.Width * 0.5f, 20, ref placed);
            return placed.Take(count).MinBy(glyph => glyph.X).Cluster == -1;
        }
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task MixedScriptLayoutAllocatesNothingOnceWarm()
    {
        using FontLibrary fonts = Headless.SystemFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        string first = "Inbox: שלום עולם 2026 — 日本語のテキスト ✓ مرحبا", second = "Inbox: مرحبا 2027 — 折り返す ✓ שלום עולם";
        for (int i = 0; i < 4; i++)
        {
            layout.Layout(shaper, first, Style(wrap: true), 200);
            layout.Layout(shaper, second, Style(wrap: true), 120);
        }

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            layout.Layout(shaper, first, Style(wrap: true), 200);
            layout.Layout(shaper, second, Style(wrap: true), 120);
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
