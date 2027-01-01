using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A dashboard of 2,000 numbers changing among a thousand values shaped each one again with HarfBuzz every frame, a
// millisecond of each, the app's thread then too busy to keep up with a 240 Hz display. The shaper keeps what short
// texts shaped to and gives it back for the same text, font, size and direction.
public class ShapeCacheTests
{
    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Test]
    public async Task TheSameTextShapedAgainComesFromTheCacheAsItWasShaped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontShaper fresh = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        var expected = new ShapedGlyph[4];
        shaper.Shape("Office 365", FontId.Regular, 16, ref glyphs);
        int count = shaper.Shape("Office 365", FontId.Regular, 16, ref glyphs);
        int expectedCount = fresh.Shape("Office 365", FontId.Regular, 16, ref expected);

        await Assert.That(shaper.Cache.Hits).IsEqualTo(1);
        await Assert.That(count).IsEqualTo(expectedCount);
        await Assert.That(glyphs.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, expectedCount))).IsTrue();
    }

    [Test]
    public async Task RepeatedRowsReuseTheWholeRunAndLongParagraphsBypassTheCache()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var expected = new ShapedGlyph[4];
        var actual = new ShapedGlyph[4];
        string row = new string('x', 127) + "A";
        int count = shaper.Shape(row, FontId.Monospace, 16, ref expected);
        shaper.Shape(row[..127] + "B", FontId.Monospace, 16, ref actual);
        int kept = shaper.Shape(row, FontId.Monospace, 16, ref actual);

        await Assert.That(shaper.Lines.Hits).IsEqualTo(1);
        await Assert.That(kept).IsEqualTo(count);
        await Assert.That(actual.AsSpan(0, kept).SequenceEqual(expected.AsSpan(0, count))).IsTrue();

        shaper.Shape(row + "!", FontId.Monospace, 16, ref actual);
        shaper.Shape(row + "!", FontId.Monospace, 16, ref actual);
        await Assert.That(shaper.Lines.Hits).IsEqualTo(1);
        await Assert.That(shaper.Lines.Added).IsEqualTo(2);
    }

    [Test]
    public async Task APageOfLongLinesLeavesItsLabelsKept()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("Office", FontId.Regular, 16, ref glyphs);
        for (int line = 0; line < 400; line++) // more than a cache holds
        {
            shaper.Shape($"{line:D5} Office status".PadRight(ShapeCache.MaxText, 'a'), FontId.Regular, 16, ref glyphs);
        }

        shaper.Shape("Office", FontId.Regular, 16, ref glyphs);

        await Assert.That(shaper.Cache.Hits).IsEqualTo(1);
    }

    [Test]
    public async Task ASingleLineShapesLikeTheSameTextAfterAnEmptyRun()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var expected = new ShapedGlyph[4];
        var actual = new ShapedGlyph[4];
        string[] texts =
        [
            "Office AV ffi 123", "0123 ?!.. 1234 []", new string('w', 160), "Office 1234 abc\tX",
            "Office 1234 abc\u0301", "Office 1234 abc\u05D0", "Office 1234 abc\U0001F600",
        ];
        foreach (string text in texts)
        {
            TextRun[] runs = [new(0, FontId.Regular, 16), new(text.Length, FontId.Regular, 16)];
            foreach (TextDirection direction in Enum.GetValues<TextDirection>())
            {
                int count = shaper.Shape(text, runs, direction, ref expected);
                bool rightToLeft = shaper.LastParagraphRtl;
                int kept = shaper.Shape(text, runs.AsSpan(1), direction, ref actual);

                await Assert.That(shaper.LastParagraphRtl).IsEqualTo(rightToLeft);
                await Assert.That(kept).IsEqualTo(count);
                await Assert.That(actual.AsSpan(0, kept).SequenceEqual(expected.AsSpan(0, count))).IsTrue();
            }
        }
    }

    [Test]
    public async Task AnotherSizeFontOrDirectionIsShapedForItself()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        shaper.Shape("Wo", FontId.Regular, 16, ref glyphs);
        float small = glyphs[0].Advance;
        shaper.Shape("Wo", FontId.Regular, 32, ref glyphs);
        await Assert.That(glyphs[0].Advance).IsEqualTo(small * 2).Within(0.5f);

        shaper.Shape("Wo", FontId.Monospace, 16, ref glyphs);
        float mono = glyphs[0].Advance;
        await Assert.That(mono).IsNotEqualTo(small);

        var run = new TextRun(2, FontId.Regular, 16);
        shaper.Shape("Wo", new ReadOnlySpan<TextRun>(ref run), TextDirection.RightToLeft, ref glyphs);
        await Assert.That(glyphs[0].Level).IsNotEqualTo((byte)0);
        await Assert.That(shaper.Cache.Hits).IsEqualTo(0);
    }

    [Test]
    public async Task RightToLeftTextFromTheCacheStillSaysItRunsRightToLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        shaper.Shape("\u05E9\u05DC\u05D5\u05DD", FontId.Regular, 16, ref glyphs);
        shaper.Shape("abc", FontId.Regular, 16, ref glyphs);
        await Assert.That(shaper.LastParagraphRtl).IsFalse();

        shaper.Shape("\u05E9\u05DC\u05D5\u05DD", FontId.Regular, 16, ref glyphs);
        await Assert.That(shaper.Cache.Hits).IsEqualTo(1);
        await Assert.That(shaper.LastParagraphRtl).IsTrue();
    }

    // A counter shows new text every frame: past its limits the cache starts over in the room it has, allocating
    // nothing, and what it gives back is still right.
    [Test, NotInParallel] // allocation counters
    public async Task PastItsLimitsItStartsOverWithoutAllocating()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontShaper fresh = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[16];
        var expected = new ShapedGlyph[16];
        Span<char> text = stackalloc char[16];
        "fi".CopyTo(text); // joined, so not put together from its letters
        for (int number = 0; number < 6000; number++)
        {
            number.TryFormat(text[2..], out int length);
            shaper.Shape(text[..(length + 2)], FontId.Regular, 13, ref glyphs);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int number = 6000; number < 20000; number++)
        {
            number.TryFormat(text[2..], out int length);
            shaper.Shape(text[..(length + 2)], FontId.Regular, 13, ref glyphs);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        int count = shaper.Shape("fi19999", FontId.Regular, 13, ref glyphs);
        int expectedCount = fresh.Shape("fi19999", FontId.Regular, 13, ref expected);

        await Assert.That(allocated).IsEqualTo(0);
        await Assert.That(shaper.Cache.Hits).IsEqualTo(1);
        await Assert.That(glyphs.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, expectedCount))).IsTrue();
    }

    // What a text shapes to depends on the fonts there are: a font id with no font yet is drawn in the first, and in
    // its own once it's added.
    [Test]
    public async Task AFontAddedEmptiesIt()
    {
        using var fonts = new FontLibrary();
        fonts.Add(Path.Combine(FontDir, "NotoSans-Regular.ttf"));
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        var bold = new FontId(1);
        int count = shaper.Shape("Wom", bold, 16, ref glyphs);
        float before = glyphs.AsSpan(0, count).ToArray().Sum(glyph => glyph.Advance);
        fonts.Add(Path.Combine(FontDir, "NotoSans-SemiBold.ttf"));
        count = shaper.Shape("Wom", bold, 16, ref glyphs);
        float after = glyphs.AsSpan(0, count).ToArray().Sum(glyph => glyph.Advance);

        await Assert.That(shaper.Cache.Hits).IsEqualTo(0);
        await Assert.That(after).IsGreaterThan(before);
    }
}
