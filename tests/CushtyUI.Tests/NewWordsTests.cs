using CushtyUI.Hosting;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A label given new words, as a number that counts is every frame, is laid out as a label made with them is, whatever
// it said before: in any script, with letters from a second font, in one line or several.
public class NewWordsTests
{
    private static readonly string[] Said =
    [
        "12.25", "98.75", "", " ", "Hello there", "two words  ", "a\tb", "one\ntwo", "one\r\ntwo\n", "office AV Wa",
        "\u05E9\u05DC\u05D5\u05DD 123 ", "\u6F22\u5B57 and back", "\u0E44\u0E17\u0E22", "e\u0301te\u0301",
        "\U0001F600 ok", "\u0645\u0631\u062D\u0628\u0627", "a longer label that has to wrap somewhere along the way",
    ];

    private static string Laid(TextLayout layout, FontShaper shaper, float width)
    {
        LayoutGlyph[] placed = [];
        int count = layout.Place(shaper, width, 40, ref placed);
        var text = new System.Text.StringBuilder();
        text.Append($"{layout.MaxContentWidth} {layout.Width} {layout.Height} {layout.LineHeight}; ");
        foreach (TextLine line in layout.Lines)
        {
            text.Append($"{line.Start}+{line.Count} {line.CharStart}-{line.CharEnd} {line.Width} {line.Baseline}; ");
        }

        foreach (LayoutGlyph glyph in placed.AsSpan(0, count))
        {
            text.Append($"{glyph.Glyph} {glyph.X} {glyph.Y} {glyph.Advance} {glyph.Cluster} {glyph.Level}; ");
        }

        return text.ToString();
    }

    [Test]
    public async Task NewWordsAreLaidOutAsInANewLabel()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using FontShaper shaper = fonts.CreateShaper();
        var random = new Random(5);
        var styles = new TextStyle[]
        {
            new() { Font = FontId.Regular, Size = 13 },
            new() { Font = FontId.Regular, Size = 13, LineHeight = 1.5f, Align = TextAlign.Center },
            new() { Font = FontId.Regular, Size = 11, LetterSpacing = 1, Ellipsis = true },
            new() { Font = FontId.Regular, Size = 13, Wrap = true, Align = TextAlign.End },
            new() { Font = FontId.Regular, Size = 13, Direction = TextDirection.RightToLeft },
        };
        string? wrong = null;
        foreach (TextStyle style in styles)
        {
            var kept = new TextLayout();
            for (int step = 0; step < 400 && wrong == null; step++)
            {
                string words = Said[random.Next(Said.Length)];
                kept.Layout(shaper, words, style, 90);
                var made = new TextLayout();
                made.Layout(shaper, words, style, 90);
                string expected = Laid(made, shaper, 90);
                string got = Laid(kept, shaper, 90);
                wrong = got == expected ? null : $"{words}: {got}, in a new label {expected}";
            }
        }

        await Assert.That(wrong).IsNull();
    }
}
