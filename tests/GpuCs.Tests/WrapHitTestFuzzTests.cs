using System.Text;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Seeded random paragraphs of letters, spaces, zero-width characters (a zero-width space, joiners, a soft hyphen,
/// a combining accent), hard breaks and emoji, wrapped at random widths: wherever a line is clicked, the caret lands
/// on that line, between characters, and a line's end is on that line too.
/// </summary>
public class WrapHitTestFuzzTests
{
    private static readonly string[] Pieces =
    [
        "a", "b", "w", "m", " ", "  ", "​", "‌", "‍", "⁠", "­", "é", "\n", "\U0001F600",
    ];

    [Test]
    public async Task ACaretHitOnALineStaysOnIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        var layout = new TextLayout();
        var problems = new List<string>();
        for (int seed = 0; seed < 2000 && problems.Count < 10; seed++)
        {
            var random = new Random(seed);
            var text = new StringBuilder();
            int pieces = random.Next(1, 40);
            for (int i = 0; i < pieces; i++)
            {
                text.Append(Pieces[random.Next(Pieces.Length)]);
            }

            string paragraph = text.ToString();
            float wrapWidth = random.Next(8, 120);
            layout.Layout(shaper, paragraph, new TextStyle { Size = 16, Wrap = true }, wrapWidth);
            string problem = Check(layout, paragraph);
            if (problem.Length > 0)
            {
                problems.Add($"seed {seed}, width {wrapWidth}, {Escaped(paragraph)}: {problem}");
            }
        }

        await Assert.That(string.Join("\n", problems)).IsEmpty();
    }

    private static string Check(TextLayout layout, string text)
    {
        for (int line = 0; line < layout.LineCount; line++)
        {
            TextLine textLine = layout.Lines[line];
            // A line broken inside a word ends where the next starts, one index a caret there draws on the next
            // line. One that wrapped at a space or a zero-width space ends before it, an index of its own.
            bool sharesItsEnd = line < layout.LineCount - 1 && textLine.CharEnd == layout.Lines[line + 1].CharStart;
            if (sharesItsEnd && textLine.CharEnd > textLine.CharStart && IsSpace(text[textLine.CharEnd - 1]))
            {
                return $"line {line} wrapped at the space at {textLine.CharEnd - 1} but ends after it";
            }

            if (!sharesItsEnd && layout.LineOf(textLine.CharEnd) != line)
            {
                return $"line {line}'s end {textLine.CharEnd} is on line {layout.LineOf(textLine.CharEnd)}";
            }

            for (float x = -4; x <= textLine.Width + 4; x += 0.75f)
            {
                int index = layout.HitTestLine(line, x);
                if (index < textLine.CharStart || index > textLine.CharEnd)
                {
                    return $"x {x} on line {line} gives {index}, outside {textLine.CharStart} to {textLine.CharEnd}";
                }

                if (index > 0 && index < text.Length && char.IsLowSurrogate(text[index]))
                {
                    return $"x {x} on line {line} gives {index}, inside a surrogate pair";
                }

                if (!sharesItsEnd && layout.LineOf(index) != line)
                {
                    return $"x {x} on line {line} gives {index}, on line {layout.LineOf(index)}";
                }
            }
        }

        return "";
    }

    private static bool IsSpace(char character) => character is ' ' or '\u200B';

    private static string Escaped(string text)
    {
        var escaped = new StringBuilder();
        foreach (char character in text)
        {
            escaped.Append(character is >= ' ' and < '\u007F' ? character.ToString() : $"\\u{(int)character:X4}");
        }

        return escaped.ToString();
    }
}
