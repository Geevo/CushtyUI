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
