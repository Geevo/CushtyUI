using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A page of numbers that all change shapes each one again, though it's made of the same ten digits: they're put
// together from digits shaped before. What comes out has to be what the shaper gives, to the bit.
public class LetterTableTests
{
    private const float Size = 13;
    private const int EnoughForATable = 80;

    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Test]
    [Arguments("0123456789.,-+%:/ ()$\u20AC\u00A3\u2212\u00A0\u2013")]
    [Arguments("abcdefghijklmnopqrstuvwxyzATVWY .,'1")]
    [Arguments("aeou\u00E9\u00E8\u00FC\u00F6\u00DF\u0142\u017C\u0151\u00F1\u00E7TVWY 1")]
    [Arguments("\u03B1\u03B2\u03B3\u03B4\u03AE\u03CE\u0391\u03A4\u03A5 1.")]
    [Arguments("\u0430\u0431\u0432\u0433\u0434\u0439\u0451\u0413\u0422\u0423 1.")]
    public async Task ATextPutTogetherFromItsLettersIsAsItWouldBeShaped(string characters)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontShaper shaping = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        var expected = new ShapedGlyph[4];
        var random = new Random(1);
        string? wrong = null;
        const int Texts = 6000;
        for (int i = 0; i < Texts; i++)
        {
            string text = new(random.GetItems(characters.AsSpan(), random.Next(1, 40)));
            int count = shaper.Shape(text, FontId.Regular, Size, ref glyphs);
            int expectedCount = ShapeWhole(shaping, text, ref expected);
            bool same = glyphs.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, expectedCount));
            wrong ??= same ? null : text;
        }

        await Assert.That(wrong).IsNull();
        await Assert.That(shaper.Placed).IsGreaterThan(Texts / 4);
    }

    [Test]
    public async Task LettersTheFontJoinsAreShaped()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[32];
        for (int i = 0; i < EnoughForATable; i++)
        {
            shaper.Shape($"of {i} in", FontId.Regular, Size, ref glyphs);
        }

        int placed = shaper.Placed;
        await Assert.That(shaper.Shape("of 67", FontId.Regular, Size, ref glyphs)).IsEqualTo(5);
        await Assert.That(shaper.Placed).IsEqualTo(placed + 1);
        await Assert.That(shaper.Shape("fi 67", FontId.Regular, Size, ref glyphs)).IsEqualTo(4);
        await Assert.That(shaper.Shape("e\u0301 67", FontId.Regular, Size, ref glyphs)).IsEqualTo(4);
        await Assert.That(shaper.Placed).IsEqualTo(placed + 1);
    }

    // Letters of scripts the table leaves to the shaper aren't taken for those it has a place for.
    [Test]
    public async Task ALetterOfAnotherScriptIsNoneOfThoseKnown()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontShaper shaping = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[4];
        var expected = new ShapedGlyph[4];
        for (int i = 0; i < EnoughForATable; i++)
        {
            shaper.Shape($"{i}", FontId.Regular, Size, ref glyphs);
        }

        int wrong = 0;
        for (int character = 0x590; character < char.MaxValue; character++)
        {
            string text = $"1{(char)character}";
            int count = shaper.Shape(text, FontId.Regular, Size, ref glyphs);
            int expectedCount = ShapeWhole(shaping, text, ref expected);
            wrong += glyphs.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, expectedCount)) ? 0 : 1;
        }

        await Assert.That(wrong).IsEqualTo(0);
    }

    // A page's few texts are only shaped, and a page of numbers allocates nothing once its digits are known.
    [Test, NotInParallel] // allocation counters
    public async Task OnlyAStyleWhoseTextsKeepChangingHasATableAndItThenAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[16];
        for (int i = 0; i < 20; i++)
        {
            shaper.Shape($"{i}", FontId.Regular, Size, ref glyphs);
        }

        await Assert.That(shaper.Placed).IsEqualTo(0);

        ShapeNumbers(1000, 2000);
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            ShapeNumbers(2000, 9000);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Allocations.AssertNone(allocated);
        await Assert.That(shaper.Placed).IsGreaterThan(7000);

        void ShapeNumbers(int from, int to)
        {
            Span<char> text = stackalloc char[16];
            for (int number = from; number < to; number++)
            {
                number.TryFormat(text, out int length);
                shaper.Shape(text[..length], FontId.Regular, Size, ref glyphs);
            }
        }
    }

    // Two windows in fonts of their own share the shaper: a letter is in the face its own window shows it in, though
    // both ask for the same font, and one only another window's fonts have comes from those.
    [Test]
    public async Task EachWindowsLettersAreInItsOwnFonts()
    {
        string mono = Path.Combine(FontDir, "NotoSansMono-Regular.ttf");
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        using FontShaper alone = fonts.CreateShaper();
        var theme = new UiFontFiles { Regular = mono };
        ITextShaper themed = shaper.WithFonts(theme);
        ITextShaper themedAlone = alone.WithFonts(theme);
        string? wrong = null;
        for (int i = 0; i < 2000; i++)
        {
            string text = $"{i * 7919 % 100_000} AV";
            wrong ??= SameAsWhole(shaper, alone, text) && SameAsWhole(themed, themedAlone, text) ? null : text;
        }

        await Assert.That(wrong).IsNull();
        await Assert.That(shaper.Placed).IsGreaterThan(2000);
    }

    // A letter the font hasn't comes from another, and from one listed or added since once there is one.
    [Test]
    public async Task ALetterTheFontHasntIsLookedForInItsFallbacks()
    {
        string sans = Path.Combine(FontDir, "NotoSans-Regular.ttf");
        string mono = Path.Combine(FontDir, "NotoSansMono-Regular.ttf");
        using var fonts = new FontLibrary { DiscoverFallbacks = false };
        fonts.Add(Path.Combine(FontDir, "NotoSansHebrew.ttf"));
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        for (int i = 0; i < EnoughForATable; i++)
        {
            shaper.Shape($"{i} \u044F", FontId.Regular, Size, ref glyphs);
            shaper.Shape($"{i}", FontId.Regular, Size, ref glyphs);
        }

        await Assert.That(FileOf(fonts, shaper)).IsNotEqualTo(mono);
        await Assert.That(FileOf(fonts, shaper.WithFonts(new UiFontFiles { Fallbacks = [mono] }))).IsEqualTo(mono);
        await Assert.That(FileOf(fonts, shaper.WithFonts(new UiFontFiles { Fallbacks = [sans] }))).IsEqualTo(sans);
        await Assert.That(FileOf(fonts, shaper.WithFonts(new UiFontFiles { Fallbacks = [mono] }))).IsEqualTo(mono);
    }

    [Test]
    public async Task TextInTwoScriptsMakesNoTable()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[64];
        for (int i = 0; i < 200; i++)
        {
            shaper.Shape("Inbox: \u05E9\u05DC\u05D5\u05DD, a text too long to keep", FontId.Regular, Size, ref glyphs);
        }

        await Assert.That(shaper.LetterTables).IsEqualTo(0);
    }

    // A window at rest shows no text that keeps changing: what is known of the letters goes, and is learnt again.
    [Test]
    public async Task AtRestTheLettersAreLetGo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[8];
        for (int i = 0; i < 1000; i++)
        {
            shaper.Shape($"{i}", FontId.Regular, Size, ref glyphs);
        }

        int before = shaper.LetterTables;
        shaper.RefreshFonts();
        int atRest = shaper.LetterTables;
        int placed = shaper.Placed;
        for (int i = 0; i < 1000; i++)
        {
            shaper.Shape($"{i}", FontId.Regular, Size, ref glyphs);
        }

        await Assert.That(before).IsEqualTo(1);
        await Assert.That(atRest).IsEqualTo(0);
        await Assert.That(shaper.Placed).IsGreaterThan(placed);
    }

    // The file a Cyrillic letter beside a digit, which Hebrew hasn't, is drawn from.
    private static string FileOf(FontLibrary fonts, ITextShaper shaper)
    {
        var glyphs = new ShapedGlyph[8];
        shaper.Shape("7\u044F", FontId.Regular, Size, ref glyphs);
        return fonts[GlyphIds.Font(glyphs[1].Glyph, FontId.Regular).Value].Path;
    }

    private static bool SameAsWhole(ITextShaper shaper, ITextShaper alone, string text)
    {
        var glyphs = new ShapedGlyph[64];
        var expected = new ShapedGlyph[64];
        int count = shaper.Shape(text, FontId.Regular, Size, ref glyphs);
        int expectedCount = ShapeWhole(alone, text, ref expected);
        return glyphs.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, expectedCount));
    }

    // Two runs alike are one to the shaper, and a text of two is never put together.
    private static int ShapeWhole(ITextShaper shaper, string text, ref ShapedGlyph[] glyphs)
    {
        var run = new TextRun(text.Length, FontId.Regular, Size);
        TextRun[] runs = [run, run];
        return shaper.Shape(text, runs, ref glyphs);
    }
}
