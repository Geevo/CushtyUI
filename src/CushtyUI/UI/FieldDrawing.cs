using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Compositing;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// What a text field is drawn with beyond its text: its colours, its line numbers and which of its lines are sent.
/// <see cref="FieldDrawing"/> alone makes and changes it; a field with none of them has none.
/// </summary>
internal sealed class DrawnField
{
    public IReadOnlyList<StyledRun>? Runs; // TextColors(): its coloured stretches
    public StyledRun[] KeptRuns = [];      // and a copy of them, to see an app's list filled again with others
    public int KeptRunCount;
    public int RunsVersion;
    public StyledRunList? RunList;         // runs that say when they change need no copy, only their version
    public int RunListVersion;
    public StyledRun[] GivenRuns = [];     // runs given in a list of another kind, read into this
    public ColorF[] Inks = [];             // and their colours, InkCount of them
    public int InkCount;
    public int InkHash;                    // what the runs and colours came to, and the hash they were last sent with
    public int SentInkHash;
    public float Gutter;                   // LineNumbers(): the gutter's width, in the padding at the left
    public int SentCaretLine;              // the line whose number was sent in the accent colour
    public int SentNumbers;                // the numbers' glyphs last sent, held still as the text scrolls across
    public bool Banded;                    // long: it sends the lines near what's shown, Top to Bottom
    public bool BandStale;                 // scrolled past them: sent again at the next layout
    public float Top, Bottom;
}

/// <summary>
/// Sends a text field's glyphs. TextColors() colours stretches of its text and LineNumbers() numbers its lines in a
/// gutter at its left, both drawn in the field's one run of glyphs: each is sent with its colour, from the character it
/// came from, so a right-to-left line is coloured as it reads. The numbers go after the text: they scroll down with it
/// and clip with it, but stay in their gutter as a long line not wrapped scrolls across. A long document is laid out
/// whole, but only the lines near what's shown are sent, a screen's worth above and below, as a virtualised list
/// realises the rows near its view.
/// </summary>
/// <param name="nodes">The elements.</param>
/// <param name="sender">Where the glyphs go.</param>
/// <param name="fields">The text each field edits, and its caret.</param>
/// <param name="shown">What's shown of a field's text, top to bottom in its layout's coordinates.</param>
internal sealed class FieldDrawing(
    Nodes nodes, Sender sender, Fields fields, Func<int, (float Top, float Bottom)> shown)
{
    /// <summary>Past this many glyphs a multiline field sends only the lines near what's shown.</summary>
    public const int BandedGlyphs = 10_000;

    // The least reach of the lines sent beyond what's shown, above and below (logical px).
    private const float BandReach = 600;

    // Between a line's number and its text (logical px).
    private const float NumberGap = 12;

    // The fewest digits the gutter is wide enough for, so it doesn't widen at the tenth line.
    private const int LeastDigits = 2;

    private readonly Stack<DrawnField> _spare = new();
    private readonly List<int> _banded = [];
    private readonly List<int> _scrolledPast = [];

    // The digits' glyphs and advances in the font and size last asked for.
    private readonly uint[] _digitGlyphs = new uint[10];
    private readonly float[] _digitAdvances = new float[10];
    private ShapedGlyph[] _digitScratch = new ShapedGlyph[16];
    private ITextShaper? _digitShaper; // another one has other fonts, where the theme's changed
    private FontId _digitFont;
    private float _digitSize;

    // What it's given --------------------------------------------------------------------------------------

    /// <summary>
    /// How wide a gutter <paramref name="field"/> numbers its lines in, as wide as the most digits its numbers have: 0
    /// for one that doesn't. Its padding at the left has it added.
    /// </summary>
    public float TakeNumbers(int index, in FieldDesc field, ITextShaper? shaper, FontId font, float size)
    {
        if (field is not { LineNumbers: true, Masked: false, Editor: { Multiline: true } editor })
        {
            if (nodes[index].Drawn is { } plain)
            {
                plain.Gutter = 0;
            }

            return 0;
        }

        int lines = editor.LineBreaks + 1;
        int digits = Math.Max(LeastDigits, DigitCount(lines));
        EnsureDigits(shaper, font, size);
        float widest = 0;
        foreach (float advance in _digitAdvances)
        {
            widest = MathF.Max(widest, advance);
        }

        DrawnField drawn = Drawn(index);
        drawn.Gutter = MathF.Ceiling((digits * widest) + NumberGap);
        return drawn.Gutter;
    }

    /// <summary>
    /// Field <paramref name="index"/>'s coloured runs, and their colours, <paramref name="inks"/>. True if they
    /// changed, and it is to be sent again.
    /// </summary>
    public bool Take(int index, in FieldDesc field, ReadOnlySpan<ColorF> inks, Theme theme)
    {
        if (field.Editor == null)
        {
            return Leave(index);
        }

        IReadOnlyList<StyledRun>? runs = field.Masked ? null : field.ColorRuns;
        if (runs == null && !field.LineNumbers)
        {
            // Nearly every field: nothing to keep or to compare.
            return nodes[index].Drawn is { } plain && SetColors(plain, null, [], hash: 0);
        }

        if (runs == null)
        {
            inks = [];
        }

        var hash = new HashCode();
        hash.Add(inks.Length);
        foreach (ColorF ink in inks)
        {
            hash.Add(ink);
        }

        DrawnField drawn = Drawn(index);
        hash.Add(KeepRuns(drawn, runs));
        if (field.LineNumbers)
        {
            // the numbers' colours: a new theme sends them again
            hash.Add(theme.MutedText);
            hash.Add(theme.Accent);
        }

        return SetColors(drawn, runs, inks, hash.ToHashCode());
    }

    // A number that changes when the runs do: they're compared with a copy kept of them, as bytes when they're in a
    // list or an array, so a highlighted document of half a million runs is checked in well under a millisecond.
    private static int KeepRuns(DrawnField drawn, IReadOnlyList<StyledRun>? runs)
    {
        if (runs is StyledRunList edited)
        {
            if (drawn.RunList == edited && drawn.RunListVersion == edited.Version)
            {
                return drawn.RunsVersion;
            }

            (drawn.RunList, drawn.RunListVersion) = (edited, edited.Version);
            drawn.KeptRuns = [];
            drawn.KeptRunCount = 0;
            return ++drawn.RunsVersion;
        }

        if (drawn.RunList != null)
        {
            drawn.RunList = null;
            drawn.RunsVersion++; // others, even if there are none
        }

        ReadOnlySpan<StyledRun> given = runs switch
        {
            List<StyledRun> list => CollectionsMarshal.AsSpan(list),
            StyledRun[] array => array,
            _ => default
        };
        int count = runs?.Count ?? 0;
        if (given.Length != count)
        {
            // Another kind of list: read through it into a buffer of its own.
            drawn.GivenRuns = drawn.GivenRuns.Length >= count ? drawn.GivenRuns : new StyledRun[count];
            for (int run = 0; run < count; run++)
            {
                drawn.GivenRuns[run] = runs![run];
            }

            given = drawn.GivenRuns.AsSpan(0, count);
        }

        ReadOnlySpan<StyledRun> kept = drawn.KeptRuns.AsSpan(0, drawn.KeptRunCount);
        if (MemoryMarshal.AsBytes(given).SequenceEqual(MemoryMarshal.AsBytes(kept)))
        {
            return drawn.RunsVersion;
        }

        if (drawn.KeptRuns.Length < count)
        {
            drawn.KeptRuns = new StyledRun[count + (count / 4)];
        }

        given.CopyTo(drawn.KeptRuns);
        drawn.KeptRunCount = count;
        return ++drawn.RunsVersion;
    }

    private static bool SetColors(
        DrawnField drawn, IReadOnlyList<StyledRun>? runs, ReadOnlySpan<ColorF> inks, int hash)
    {
        if (drawn.Inks.Length < inks.Length)
        {
            drawn.Inks = new ColorF[inks.Length];
        }

        inks.CopyTo(drawn.Inks);
        drawn.InkCount = inks.Length;
        drawn.Runs = runs;
        bool changed = drawn.InkHash != hash;
        drawn.InkHash = hash;
        return changed;
    }

    // The element is no field any more, but is still there, with text of its own perhaps: none of it is held still,
    // and it is sent again without the colours. True if it had any of this.
    private bool Leave(int index)
    {
        ref Node node = ref nodes[index];
        if (node.Drawn is not { } drawn)
        {
            return false;
        }

        if (drawn.SentNumbers > 0)
        {
            sender.Send(CompositorCommand.Set(index + 1, VisualProperty.PinnedGlyphs, Vector4.Zero, sender.Now));
        }

        Drop(index);
        node.HasSentText = false;
        return true;
    }

    /// <summary>Element <paramref name="index"/> is going.</summary>
    public void Drop(int index)
    {
        if (nodes[index].Drawn is not { } drawn)
        {
            return;
        }

        nodes[index].Drawn = null;
        if (drawn.Banded)
        {
            _banded.Remove(index);
        }

        drawn.Runs = null;
        drawn.RunList = null;
        drawn.KeptRunCount = 0;
        drawn.InkCount = drawn.InkHash = drawn.SentInkHash = 0;
        drawn.Gutter = 0;
        drawn.SentCaretLine = drawn.SentNumbers = 0;
        drawn.Banded = drawn.BandStale = false;
        _spare.Push(drawn);
    }

    /// <summary>Gives back what is kept for the next fields, after a page that had more of them than most do.</summary>
    public void Trim()
    {
        _spare.Clear();
        _spare.TrimExcess();
    }

    private DrawnField Drawn(int index) =>
        nodes[index].Drawn ??= _spare.Count > 0 ? _spare.Pop() : new DrawnField();

    // What it sends ----------------------------------------------------------------------------------------

    /// <summary>
    /// Whether field <paramref name="index"/> is to be sent again though its text and its box are as they were: its
    /// colours changed, its caret went to another line and it numbers them, or it scrolled past the lines it sent.
    /// </summary>
    public bool HasChanged(int index, TextLayout layout) =>
        nodes[index].Drawn is { } drawn
        && (drawn.BandStale
            || drawn.SentInkHash != drawn.InkHash
            || drawn.SentCaretLine != NumberedCaretLine(index, drawn, layout));

    /// <summary>
    /// Places and sends the glyphs of field <paramref name="index"/>'s lines that are sent (a long document's near
    /// what's shown), each in its run's colour, with each line's number when it numbers them, placed in
    /// <paramref name="placed"/> and <paramref name="lineEnds"/>; <paramref name="box"/> is where the text goes.
    /// </summary>
    public void Send(
        int index,
        TextLayout layout,
        ref LayoutGlyph[] placed,
        ref int[]? lineEnds,
        Vector4 box,
        ITextShaper shaper,
        Theme theme)
    {
        ref Node node = ref nodes[index];
        (int first, int end) = LinesToSend(index, layout);
        (node.FirstSentLine, node.EndSentLine) = (first, end);
        int count = layout.Place(shaper, box.Z, box.W, ref placed, ref lineEnds, first, end);
        ReadOnlySpan<LayoutGlyph> glyphs = placed.AsSpan(0, count);
        DrawnField? drawn = node.Drawn;
        int numbers = drawn is { Gutter: > 0 } ? NumberGlyphs(layout, first, end) : 0;
        TextStyle style = layout.Style;
        sender.Send(CompositorCommand.Text(
            index + 1, glyphs.Length + numbers, style.Font.Value, style.Size, sender.Now, clip: true));
        bool inked = drawn is { Runs.Count: > 0, InkCount: > 0 } && !node.ShowsPlaceholder;
        TextEditor editor = fields.At(index)!;
        foreach (ref readonly LayoutGlyph glyph in glyphs)
        {
            int ink = inked ? InkAt(drawn!, editor, glyph.Cluster) : -1;
            sender.Send(CompositorCommand.Glyph(
                index + 1, glyph.Glyph, box.X + glyph.X, box.Y + glyph.Y, sender.Now, ink));
        }

        if (drawn == null)
        {
            return;
        }

        int caretLine = NumberedCaretLine(index, drawn, layout);
        if (numbers > 0)
        {
            EnsureDigits(shaper, style.Font, style.Size);
            SendNumbers(index, layout, first, end, caretLine, box, theme);
        }

        if (numbers > 0 || drawn.SentNumbers > 0)
        {
            // Held still across: the text scrolling under them is clipped halfway across the gap, so a caret at a
            // line's start still shows.
            var held = new Vector4(numbers, box.X - (NumberGap / 2), 0, 0);
            sender.Send(CompositorCommand.Set(index + 1, VisualProperty.PinnedGlyphs, held, sender.Now));
        }

        drawn.SentNumbers = numbers;
        drawn.SentCaretLine = caretLine;
        drawn.SentInkHash = drawn.InkHash;
        drawn.BandStale = false;
    }

    // Its colours -----------------------------------------------------------------------------------------

    // The colour of the character a glyph came from (an index into the field's text as shown), or -1 for the field's
    // own: text an input method is composing has none.
    private static int InkAt(DrawnField drawn, TextEditor editor, int cluster)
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

        IReadOnlyList<StyledRun> runs = drawn.Runs!;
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
        bool inside = at < run.Start + run.Length && run.Look >= 0 && run.Look < drawn.InkCount;
        return inside ? Marks.Ink(drawn.Inks[run.Look]) : -1;
    }

    // Its line numbers ------------------------------------------------------------------------------------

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

    private void EnsureDigits(ITextShaper? shaper, FontId font, float size)
    {
        if (_digitFont == font && _digitSize == size && _digitShaper == shaper)
        {
            return;
        }

        _digitShaper = shaper;
        _digitFont = font;
        _digitSize = size;
        for (int digit = 0; digit < 10; digit++)
        {
            char character = (char)('0' + digit);
            int shaped = shaper?.Shape(new ReadOnlySpan<char>(in character), font, size, ref _digitScratch) ?? 0;
            _digitGlyphs[digit] = shaped > 0 ? _digitScratch[0].Glyph : 0;
            _digitAdvances[digit] = shaped > 0 ? _digitScratch[0].Advance : size * 0.6f;
        }
    }

    // The layout line whose number is drawn in the accent colour: the first of the lines the caret's line wraps onto;
    // -1 with no numbers.
    private int NumberedCaretLine(int index, DrawnField drawn, TextLayout layout)
    {
        if (drawn.Gutter <= 0 || layout.LineCount == 0)
        {
            return -1;
        }

        int line = Math.Min(layout.LineOf(fields.DisplayCaret(index)), layout.LineCount - 1);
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

    // The glyphs the numbers of layout lines [first, end) take: one a digit of each line's number.
    private static int NumberGlyphs(TextLayout layout, int first, int end)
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

    private void SendNumbers(
        int index, TextLayout layout, int first, int end, int caretLine, Vector4 box, Theme theme)
    {
        int muted = Marks.Ink(theme.MutedText);
        int accent = Marks.Ink(theme.Accent);
        float top = box.Y + layout.PlaceOffsetY(box.W);
        int number = LinesBefore(layout, first);
        for (int line = first; line < end; line++)
        {
            if (StartsLine(layout, line))
            {
                int ink = line == caretLine ? accent : muted;
                SendNumber(index, ++number, box.X - NumberGap, top + layout.Lines[line].Baseline, ink);
            }
        }
    }

    // A line's number, its digits right-aligned to end at the right edge given.
    private void SendNumber(int index, int number, float right, float baseline, int ink)
    {
        float x = right;
        for (int digits = DigitCount(number); digits > 0; digits--)
        {
            int digit = number % 10;
            number /= 10;
            x -= _digitAdvances[digit];
            sender.Send(CompositorCommand.Glyph(index + 1, _digitGlyphs[digit], x, baseline, sender.Now, ink));
        }
    }

    // Which of its lines ----------------------------------------------------------------------------------

    // The layout lines a field sends: all of them, or for a long multiline one those within its band, worked out again
    // from what's shown.
    private (int First, int End) LinesToSend(int index, TextLayout layout)
    {
        if (layout.GlyphCount <= BandedGlyphs || !fields.At(index)!.Multiline)
        {
            if (nodes[index].Drawn is { Banded: true } shorter)
            {
                shorter.Banded = false;
                _banded.Remove(index);
            }

            return (0, layout.LineCount);
        }

        DrawnField drawn = Drawn(index);
        if (!drawn.Banded)
        {
            drawn.Banded = true;
            _banded.Add(index);
        }

        (float top, float bottom) = shown(index);
        float reach = MathF.Max(bottom - top, BandReach);
        drawn.Top = top - reach;
        drawn.Bottom = bottom + reach;
        int first = layout.LineAt(drawn.Top);
        int end = Math.Min(layout.LineCount, layout.LineAt(drawn.Bottom) + 1);
        return (first, end);
    }

    /// <summary>
    /// The long fields that have scrolled past the lines they sent since this was last asked: each is sent again once
    /// it's laid out.
    /// </summary>
    public List<int> ScrolledPast()
    {
        _scrolledPast.Clear();
        foreach (int index in _banded)
        {
            DrawnField drawn = nodes[index].Drawn!;
            (float top, float bottom) = shown(index);
            if (!drawn.BandStale && (top < drawn.Top || bottom > drawn.Bottom))
            {
                drawn.BandStale = true;
                _scrolledPast.Add(index);
            }
        }

        return _scrolledPast;
    }

    /// <summary>Whether a long field was scrolled past the lines it sent, and isn't sent again yet.</summary>
    public bool Stale
    {
        get
        {
            foreach (int index in _banded)
            {
                if (nodes[index].Drawn!.BandStale)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
