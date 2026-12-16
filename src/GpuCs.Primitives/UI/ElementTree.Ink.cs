using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A text field's own colours and line numbers: TextColors() colours stretches of its text, and LineNumbers() numbers
// its lines in a gutter at its left. Both are drawn in the field's one run of glyphs, each glyph sent with its colour
// (from the character it came from, so a right-to-left line is coloured as it reads), the numbers after the text: they
// scroll down with it and clip with it, but stay in their gutter as a long line not wrapped scrolls across, and nothing
// is laid out or drawn twice.
public sealed partial class ElementTree<TMsg>
{
    // Between a line's number and its text (logical px).
    private const float NumberGap = 12;

    // The fewest digits the gutter is wide enough for, so it doesn't widen at the tenth line.
    private const int LeastDigits = 2;

    // The digits' glyphs and advances in the font and size last asked for.
    private readonly uint[] _digitGlyphs = new uint[10];
    private readonly float[] _digitAdvances = new float[10];
    private ShapedGlyph[] _digitScratch = new ShapedGlyph[16];
    private FontId _digitFont;

    // The colours the render's fields gave with their runs (Ui.Inks), each field's a stretch of them.
    private ColorF[] _renderInks = [];
    private float _digitSize;

    /// <summary>Takes a field's runs and their colours from its description, noting when they changed.</summary>
    private void SetTextColors(int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        ref Node node = ref _nodes[index];
        IReadOnlyList<StyledRun>? runs = field.Editor != null && !field.Masked ? field.ColorRuns : null;
        int colors = runs == null ? 0 : field.InkCount;
        if (runs == null && !field.LineNumbers)
        {
            // Nearly every element: nothing to keep room for or to compare.
            node.InkCount = 0;
            node.ColorRuns = null;
            if (node.InkHash != 0)
            {
                node.InkHash = 0;
                MarkDirty(index);
            }

            return;
        }

        if (node.Inks == null || node.Inks.Length < colors)
        {
            node.Inks = new ColorF[Math.Max(colors, 4)];
        }

        _renderInks.AsSpan(field.InkStart, colors).CopyTo(node.Inks);
        node.InkCount = colors;
        node.ColorRuns = runs;
        var hash = new HashCode();
        hash.Add(colors);
        for (int i = 0; i < colors; i++)
        {
            hash.Add(node.Inks[i]);
        }

        int count = runs?.Count ?? 0;
        hash.Add(count);
        for (int i = 0; i < count; i++)
        {
            hash.Add(runs![i]);
        }

        if (field.LineNumbers)
        {
            // the numbers' colours: a new theme sends them again
            hash.Add(_theme.MutedText);
            hash.Add(_theme.Accent);
        }

        int inkHash = hash.ToHashCode();
        if (inkHash != node.InkHash)
        {
            node.InkHash = inkHash;
            MarkDirty(index);
        }
    }

    /// <summary>
    /// A multiline field numbering its lines takes the gutter into its padding at the left, as wide as the most digits
    /// its numbers have.
    /// </summary>
    private void TakeNumberGutter(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        if (field is not { LineNumbers: true, Masked: false, Editor: { Multiline: true } editor })
        {
            node.NumberGutter = 0;
            return;
        }

        if (field.NumbersTaken)
        {
            return;
        }

        int lines = editor.Text.Count('\n') + 1;
        int digits = Math.Max(LeastDigits, DigitCount(lines));
        EnsureDigits(desc.Text.Font, desc.Text.Size);
        float widest = 0;
        foreach (float advance in _digitAdvances)
        {
            widest = MathF.Max(widest, advance);
        }

        float gutter = MathF.Ceiling((digits * widest) + NumberGap);
        Edges padding = desc.Layout.Padding;
        desc.Layout.Padding = padding with { Left = padding.Left + gutter };
        _render.Fields.Of(ref desc.Field, ref desc.Parts).NumbersTaken = true;
        node.NumberGutter = gutter;
    }

    private static int DigitCount(int number)
    {
        int digits = 1;
        while (number >= 10)
        {
            number /= 10;
            digits++;
        }

        return digits;
    }

    private void EnsureDigits(FontId font, float size)
    {
        if (_digitFont == font && _digitSize == size)
        {
            return;
        }

        _digitFont = font;
        _digitSize = size;
        for (int digit = 0; digit < 10; digit++)
        {
            char character = (char)('0' + digit);
            int shaped = Shaper?.Shape(new ReadOnlySpan<char>(in character), font, size, ref _digitScratch) ?? 0;
            _digitGlyphs[digit] = shaped > 0 ? _digitScratch[0].Glyph : 0;
            _digitAdvances[digit] = shaped > 0 ? _digitScratch[0].Advance : size * 0.6f;
        }
    }

    /// <summary>
    /// The layout line whose number is drawn in the accent colour: the first of the lines the caret's line wraps
    /// onto; -1 with no numbers.
    /// </summary>
    private int NumberedCaretLine(int index, TextLayout layout)
    {
        if (_nodes[index].NumberGutter <= 0 || _editors[index] == null || layout.LineCount == 0)
        {
            return -1;
        }

        int line = Math.Min(layout.LineOf(DisplayCaret(index)), layout.LineCount - 1);
        while (line > 0 && !StartsLine(layout, line))
        {
            line--;
        }

        return line;
    }

    // Whether a layout line begins a line of the text, rather than carrying on one wrapped from the line before.
    private static bool StartsLine(TextLayout layout, int line)
    {
        int start = layout.Lines[line].CharStart;
        return start == 0 || (start <= layout.Text.Length && layout.Text[start - 1] == '\n');
    }

    // The glyphs the numbers of layout lines [first, end) take: one a digit of each line's number.
    private static int NumberGlyphCount(TextLayout layout, int first, int end)
    {
        int glyphs = 0;
        int number = LinesBefore(layout, first);
        for (int line = first; line < end; line++)
        {
            if (StartsLine(layout, line))
            {
                glyphs += DigitCount(++number);
            }
        }

        return glyphs;
    }

    // How many lines of the text begin before layout line `line`.
    private static int LinesBefore(TextLayout layout, int line)
    {
        int lines = 0;
        for (int before = 0; before < line; before++)
        {
            if (StartsLine(layout, before))
            {
                lines++;
            }
        }

        return lines;
    }

    /// <summary>
    /// Sends a field's placed glyphs, each in its run's colour, with each line's number before its text when it
    /// numbers them.
    /// </summary>
    private void SendFieldGlyphs(
        int index, TextLayout layout, int count, Vector4 box, int caretLine, int firstLine, int endLine)
    {
        ref Node node = ref _nodes[index];
        bool numbers = node.NumberGutter > 0;
        bool inked = node.ColorRuns is { Count: > 0 } && node.InkCount > 0 && !node.ShowsPlaceholder;
        TextEditor? editor = _editors[index];
        float dy = layout.PlaceOffsetY(box.W);
        int muted = PackInk(_theme.MutedText);
        int accent = PackInk(_theme.Accent);
        if (numbers)
        {
            EnsureDigits(layout.Style.Font, layout.Style.Size);
        }

        int from = firstLine == 0 ? 0 : _lineEnds![firstLine - 1];
        int to = endLine == layout.LineCount ? count : _lineEnds![endLine - 1];
        for (int i = from; i < to; i++)
        {
            ref LayoutGlyph glyph = ref _placed[i];
            int ink = inked ? InkAt(index, editor!, glyph.Cluster) : -1;
            Send(CompositorCommand.Glyph(index + 1, glyph.Glyph, box.X + glyph.X, box.Y + glyph.Y, _now, ink));
        }

        int pinned = 0;
        if (numbers)
        {
            int number = LinesBefore(layout, firstLine);
            for (int line = firstLine; line < endLine; line++)
            {
                if (StartsLine(layout, line))
                {
                    int ink = line == caretLine ? accent : muted;
                    float baseline = box.Y + layout.Lines[line].Baseline + dy;
                    pinned += SendNumber(index, ++number, box.X - NumberGap, baseline, ink);
                }
            }
        }

        if (pinned > 0 || node.SentPinned > 0)
        {
            // Held still across: the text scrolling under them is clipped halfway across the gap, so a caret at a
            // line's start still shows.
            var held = new Vector4(pinned, box.X - (NumberGap / 2), 0, 0);
            Send(CompositorCommand.Set(index + 1, VisualProperty.PinnedGlyphs, held, _now));
            node.SentPinned = pinned;
        }
    }

    // A line's number, its digits right-aligned to end at the right edge given; how many glyphs it took.
    private int SendNumber(int index, int number, float right, float baseline, int ink)
    {
        int digits = DigitCount(number);
        float x = right;
        for (int place = 0; place < digits; place++)
        {
            int digit = number % 10;
            number /= 10;
            x -= _digitAdvances[digit];
            Send(CompositorCommand.Glyph(index + 1, _digitGlyphs[digit], x, baseline, _now, ink));
        }

        return digits;
    }

    /// <summary>
    /// The colour of the character a glyph came from (an index into the field's text as shown), or -1 for the
    /// field's own: text an input method is composing has none.
    /// </summary>
    private int InkAt(int index, TextEditor editor, int cluster)
    {
        int at = cluster;
        int composing = editor.Preedit.Length;
        if (composing > 0 && at >= editor.Caret)
        {
            if (at < editor.Caret + composing)
            {
                return -1;
            }

            at -= composing;
        }

        ref Node node = ref _nodes[index];
        IReadOnlyList<StyledRun> runs = node.ColorRuns!;
        int low = 0;
        int high = runs.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (runs[middle].Start <= at)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low == 0)
        {
            return -1;
        }

        StyledRun run = runs[low - 1];
        bool inside = at < run.Start + run.Length && run.Look >= 0 && run.Look < node.InkCount;
        return inside ? PackInk(node.Inks![run.Look]) : -1;
    }

    private static int PackInk(ColorF color)
    {
        static int Channel(float value) => (int)((Math.Clamp(value, 0, 1) * 255) + 0.5f);

        return (Channel(color.R) << 16) | (Channel(color.G) << 8) | Channel(color.B);
    }
}
