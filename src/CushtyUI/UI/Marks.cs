using System.Numerics;
using System.Runtime.InteropServices;
using CushtyUI.Compositing;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>Who marks a text. Each gives its own ranges and replaces only those; they're drawn in this order.</summary>
internal enum MarkSource : byte
{
    Selection,
    Spelling,
    Find,
    Field,
    InactiveSelection,
}

/// <summary>How a marked range is drawn.</summary>
internal enum MarkLook
{
    Selection,

    /// <summary>A selection that goes on into the next text, which a sliver past its end shows.</summary>
    SelectionRunsOn,
    InactiveSelection,
    Match,
    CurrentMatch,
    Squiggle,
}

/// <summary>
/// A stretch of a text as it's shown, from <paramref name="Start"/> up to <paramref name="End"/>: a squiggle in
/// <paramref name="Ink"/> (the window's spelling colour for -1), or a rectangle behind it. Four numbers with nothing
/// between them, so a long text's are compared as memory.
/// </summary>
internal readonly record struct MarkRange(int Start, int End, MarkLook Look, int Ink = -1);

/// <summary>The ranges marked on one text. <see cref="Marks"/> alone makes and changes them.</summary>
internal sealed class MarkSet
{
    public readonly List<MarkRange>[] BySource = [[], [], [], [], []];

    /// <summary>They have changed since they were sent.</summary>
    public bool Stale;

    public bool IsEmpty
    {
        get
        {
            foreach (List<MarkRange> ranges in BySource)
            {
                if (ranges.Count > 0)
                {
                    return false;
                }
            }

            return true;
        }
    }
}

/// <summary>
/// What is drawn behind and under the letters of a text: its selection, its misspellings, what a search found and what
/// an app marks. It is handed ranges and draws them, knowing nothing of where they came from: <see cref="Add"/> each,
/// then <see cref="Set"/> them on a text, and <see cref="Send"/> it once it's laid out. They're rectangles on the
/// text's own visual, drawn where its glyphs are, so wrapping, scrolling and right-to-left text keep them in place.
/// </summary>
internal sealed class Marks(Nodes nodes, Sender sender)
{
    private readonly List<MarkRange> _given = [];
    private readonly Stack<MarkSet> _spare = new();

    // Whether the glyphs of the line last asked about are in the text's order, for the text being sent.
    private int _checkedLine = -1;
    private bool _isInOrder;

    public ITextShaper? Shaper { get; set; }
    /// <summary>Goes up when a text's selection changes, which a screen reader is told.</summary>
    public int SelectionChanges { get; private set; }

    /// <summary>A colour as a <see cref="MarkRange"/> and a glyph take it.</summary>
    public static int Ink(ColorF color)
    {
        static int Channel(float value) => (int)((Math.Clamp(value, 0, 1) * 255) + 0.5f);

        return (Channel(color.R) << 16) | (Channel(color.G) << 8) | Channel(color.B);
    }

    /// <summary>One more range for the next <see cref="Set"/>.</summary>
    public void Add(in MarkRange range) => _given.Add(range);

    /// <summary>
    /// One more range of a text that shows <paramref name="composing"/> characters an input method composes at its
    /// <paramref name="caret"/>: one that starts there starts after them, and one that ends there ends before.
    /// </summary>
    public void Add(in MarkRange range, int caret, int composing)
    {
        int start = range.Start >= caret ? range.Start + composing : range.Start;
        int end = range.End > caret ? range.End + composing : range.End;
        Add(range with { Start = start, End = end });
    }

    /// <summary>
    /// The ranges added are all that <paramref name="source"/> marks on text <paramref name="index"/> now. True if they
    /// differ from those it had, which are sent with the text, or by <see cref="Send"/>.
    /// </summary>
    public bool Set(int index, MarkSource source)
    {
        bool unmarked = _given.Count == 0 && nodes[index].Marks == null;
        return !unmarked && Replace(ref nodes[index], source);
    }

    // The ranges given take the place of those the source had on this text. True if they differ.
    private bool Replace(ref Node node, MarkSource source)
    {
        MarkSet marks = node.Marks ??= _spare.Count > 0 ? _spare.Pop() : new MarkSet();
        List<MarkRange> ranges = marks.BySource[(int)source];
        Span<MarkRange> given = CollectionsMarshal.AsSpan(_given);
        Span<MarkRange> had = CollectionsMarshal.AsSpan(ranges);
        bool changed = !MemoryMarshal.AsBytes(given).SequenceEqual(MemoryMarshal.AsBytes(had));
        if (changed)
        {
            ranges.Clear();
            ranges.AddRange(given);
            marks.Stale = true;
        }

        _given.Clear();
        return changed;
    }

    /// <summary>
    /// The selection on text <paramref name="index"/>, sent if it changed; with <paramref name="runsOn"/> it goes on
    /// into the next text.
    /// </summary>
    public void Select(int index, int from, int to, bool runsOn)
    {
        if (to > from || runsOn)
        {
            Add(new MarkRange(from, to, runsOn ? MarkLook.SelectionRunsOn : MarkLook.Selection));
        }

        if (Set(index, MarkSource.Selection))
        {
            SelectionChanges++;
            Send(index);
        }
    }

    /// <summary>The part of text <paramref name="index"/> that is selected, (0, 0) for none.</summary>
    public (int From, int To) SelectionOf(int index)
    {
        if (nodes[index].Marks?.BySource[(int)MarkSource.Selection] is not { Count: > 0 } ranges)
        {
            return (0, 0);
        }

        return (ranges[0].Start, ranges[0].End);
    }

    /// <summary>Text <paramref name="index"/> has none any more.</summary>
    public void Clear(int index)
    {
        ref Node node = ref nodes[index];
        if (node.Marks != null && node.HasSentText)
        {
            sender.Send(CompositorCommand.Rects(index + 1, 0, sender.Now));
        }

        Forget(index);
    }

    /// <summary>Text <paramref name="index"/> is going, and its visual with it: nothing is sent.</summary>
    public void Forget(int index)
    {
        ref Node node = ref nodes[index];
        if (node.Marks is not { } marks)
        {
            return;
        }

        foreach (List<MarkRange> ranges in marks.BySource)
        {
            ranges.Clear();
        }

        marks.Stale = false;
        node.Marks = null;
        _spare.Push(marks);
    }

    /// <summary>Gives back what is kept for the next marks, after a page that had more of them than most do.</summary>
    public void Trim()
    {
        _spare.Clear();
        _spare.TrimExcess();
        _given.TrimExcess();
    }

    /// <summary>Sends text <paramref name="index"/>'s marks, where its glyphs were last sent.</summary>
    public void Send(int index)
    {
        ref Node node = ref nodes[index];
        if (!node.HasSentText || node.Marks is not { } marks || node.TextLayout is not { } layout)
        {
            return;
        }

        bool squiggles = marks.BySource[(int)MarkSource.Spelling].Count > 0
            || marks.BySource[(int)MarkSource.Field].Count > 0;
        float below = squiggles ? SquiggleDrop(layout.Style) : 0;
        _checkedLine = -1;
        int count = Draw(index, marks, layout, below, send: false);
        sender.Send(CompositorCommand.Rects(index + 1, count, sender.Now));
        Draw(index, marks, layout, below, send: true);
        marks.Stale = false;
        if (marks.IsEmpty)
        {
            Forget(index);
        }
    }

    // How far below the baseline a squiggle runs.
    private float SquiggleDrop(in TextStyle style)
    {
        DecorationMetrics metrics = Shaper!.GetDecorationMetrics(style.Font, style.Size);
        return MathF.Max(1, metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f));
    }

    // Counts the rectangles of a text's marks, or with send sends them.
    private int Draw(int index, MarkSet marks, TextLayout layout, float below, bool send)
    {
        int rects = 0;
        foreach (List<MarkRange> ranges in marks.BySource)
        {
            foreach (MarkRange range in ranges)
            {
                rects += DrawRange(index, layout, in range, below, send);
            }
        }

        return rects;
    }

    // One range: on each line, each stretch of its glyphs, as right-to-left text can split a range. A long field draws
    // only those on the lines it sent.
    private int DrawRange(int index, TextLayout layout, in MarkRange range, float below, bool send)
    {
        ref Node node = ref nodes[index];
        int length = layout.Text.Length;
        int start = Math.Clamp(range.Start, 0, length);
        int end = Math.Clamp(range.End, start, length);
        bool runsOn = range.Look == MarkLook.SelectionRunsOn;
        bool selection = runsOn || range.Look == MarkLook.Selection;
        if (end <= start && !runsOn)
        {
            return 0;
        }

        Vector4 box = node.SentTextBox;
        float offsetY = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        int rects = 0;
        // The line before too: a selection from its end shows the break there.
        int firstLine = Math.Max(node.FirstSentLine, layout.LineOf(start) - 1);
        int lastLine = Math.Min(lines.Length, node.EndSentLine) - 1;
        if (!runsOn)
        {
            lastLine = Math.Min(lastLine, layout.LineOf(end));
        }

        if (lastLine < firstLine)
        {
            return 0;
        }

        // The glyphs of just these lines, from the first line's: a long document lays out only what's read.
        ReadOnlySpan<LayoutGlyph> glyphs = layout.LineGlyphs(firstLine, lastLine + 1);
        int glyphBase = lines[firstLine].Start;

        for (int lineIndex = firstLine; lineIndex <= lastLine; lineIndex++)
        {
            ref readonly TextLine line = ref lines[lineIndex];
            bool goesOn = end > line.CharEnd || (runsOn && lineIndex == lines.Length - 1);
            bool pastEnd = selection && goesOn && start <= line.CharEnd;
            if (!pastEnd && (end <= line.CharStart || start >= line.CharEnd))
            {
                continue;
            }

            float left = box.X + layout.AlignOffset(lineIndex, box.Z);
            float top = box.Y + offsetY + line.Top;
            float squiggleY = box.Y + offsetY + line.Baseline + below;
            int lineEnd = line.Start + line.Count - glyphBase;
            int firstGlyph = line.Start - glyphBase;
            bool inOrder = IsInOrder(lineIndex, glyphs[firstGlyph..lineEnd]);
            if (inOrder)
            {
                firstGlyph += FirstFrom(glyphs[firstGlyph..lineEnd], start);
            }

            ReadOnlySpan<LayoutGlyph> rest = glyphs[firstGlyph..lineEnd];
            while (NextStretch(ref rest, inOrder, start, end, in line, out float x0, out float x1))
            {
                float y = range.Look == MarkLook.Squiggle ? squiggleY : top;
                rects += DrawStretch(index, in range, new RectF(left + x0, y, x1 - x0, line.Height), send);
            }

            if (pastEnd)
            {
                float sliver = MathF.Max(4, line.Height * 0.25f);
                float x = line.Rtl ? left - sliver : left + line.Width;
                rects += DrawStretch(index, in range, new RectF(x, top, sliver, line.Height), send);
            }
        }

        return rects;
    }

    // Whether a line's glyphs are in the text's order, as all but right-to-left text's are: a range is then found by
    // searching, where thousands on one long line would each read all of it. Asked for each range, it's looked at once.
    private bool IsInOrder(int line, ReadOnlySpan<LayoutGlyph> glyphs)
    {
        if (line == _checkedLine)
        {
            return _isInOrder;
        }

        _checkedLine = line;
        _isInOrder = true;
        for (int glyph = 1; glyph < glyphs.Length && _isInOrder; glyph++)
        {
            _isInOrder = glyphs[glyph].Cluster >= glyphs[glyph - 1].Cluster;
        }

        return _isInOrder;
    }

    // The first glyph, of those in order, at or after a place in the text.
    private static int FirstFrom(ReadOnlySpan<LayoutGlyph> glyphs, int start)
    {
        int low = 0;
        int high = glyphs.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (glyphs[middle].Cluster < start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // The next stretch of a line's glyphs in a range, from left to right, and those after it. False if there is none.
    private static bool NextStretch(
        ref ReadOnlySpan<LayoutGlyph> glyphs,
        bool inOrder,
        int start,
        int end,
        in TextLine line,
        out float x0,
        out float x1)
    {
        (x0, x1) = (0, 0);
        int glyph = 0;
        while (glyph < glyphs.Length && !IsIn(glyphs[glyph].Cluster, start, end, in line))
        {
            if (inOrder && glyphs[glyph].Cluster >= end)
            {
                return false;
            }

            glyph++;
        }

        if (glyph == glyphs.Length)
        {
            return false;
        }

        x0 = glyphs[glyph].X;
        x1 = x0 + glyphs[glyph].Advance;
        for (glyph++; glyph < glyphs.Length && IsIn(glyphs[glyph].Cluster, start, end, in line); glyph++)
        {
            x0 = MathF.Min(x0, glyphs[glyph].X);
            x1 = MathF.Max(x1, glyphs[glyph].X + glyphs[glyph].Advance);
        }

        glyphs = glyphs[glyph..];
        return true;
    }

    private static bool IsIn(int cluster, int start, int end, in TextLine line) =>
        cluster >= start && cluster < end && cluster < line.CharEnd;

    private int DrawStretch(int index, in MarkRange range, RectF rect, bool send)
    {
        // The match a find is on is drawn twice over, to stand out from the others.
        int times = range.Look == MarkLook.CurrentMatch ? 2 : 1;
        if (!send)
        {
            return times;
        }

        if (range.Look == MarkLook.Squiggle)
        {
            sender.Send(CompositorCommand.Squiggle(index + 1, rect.X, rect.Y, rect.Width, sender.Now, range.Ink));
            return times;
        }

        CommandKind kind = range.Look switch
        {
            MarkLook.Selection or MarkLook.SelectionRunsOn => CommandKind.SelectRect,
            MarkLook.InactiveSelection => CommandKind.InactiveSelectRect,
            _ => CommandKind.MatchRect,
        };
        for (int copy = 0; copy < times; copy++)
        {
            sender.Send(CompositorCommand.Rect(
                index + 1, kind, rect.X, rect.Y, rect.Width, rect.Height, sender.Now));
        }

        return times;
    }

    /// <summary>
    /// Where index <paramref name="at"/> of a text as shown sits, from its origin: its x and its line's top and height.
    /// </summary>
    public static Vector3 CaretPlace(TextLayout layout, int at, float originX, float originY, float width)
    {
        int line = layout.LineOf(at);
        float x = layout.CaretX(at, line) + layout.AlignOffset(line, width);
        if (layout.Style.Wrap && width > 0)
        {
            x = Math.Clamp(x, 0, width); // spaces typed at a wrapped line's end hang past it: the caret stays in view
        }

        float top = 0;
        float height = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            height = layout.Lines[line].Height;
        }

        return new Vector3(originX + x, originY + top, height);
    }

    /// <summary>
    /// The decorations that come and go with the caret, a highlight or a composition's underline: one for each line
    /// that <paramref name="start"/> to <paramref name="end"/> of text <paramref name="index"/> covers, or for each
    /// stretch of it where right-to-left text splits them. A long field draws only those on the lines it sent.
    /// </summary>
    public void Decorate(
        int index,
        TextLayout layout,
        int start,
        int end,
        float originX,
        float originY,
        float contentW,
        CommandKind kind)
    {
        ref Node node = ref nodes[index];
        ReadOnlySpan<TextLine> lines = layout.Lines;
        int firstLine = Math.Max(node.FirstSentLine, layout.LineOf(start) - 1);
        int endLine = Math.Min(Math.Min(lines.Length, node.EndSentLine), layout.LineOf(end) + 1);
        // All of them at once: read a line at a time, a long document would lay out those before each again.
        ReadOnlySpan<LayoutGlyph> glyphs = layout.LineGlyphs(firstLine, endLine);
        _checkedLine = -1;
        for (int i = firstLine; i < endLine; i++)
        {
            ref readonly TextLine line = ref lines[i];
            if (end < line.CharStart || start > line.CharEnd || (start == end))
            {
                continue;
            }

            if (end == line.CharStart && i > 0)
            {
                continue; // ends at the start of this line: nothing on it
            }

            float left = originX + layout.AlignOffset(i, contentW);
            float top = originY + line.Top;
            // A selection running past the line's end (its newline or wrap) shows a sliver there.
            bool pastEnd = kind == CommandKind.Highlight && end > line.CharEnd;
            float sliver = pastEnd ? MathF.Max(4, line.Height * 0.25f) : 0;
            ReadOnlySpan<LayoutGlyph> rest = glyphs.Slice(line.Start - lines[firstLine].Start, line.Count);
            if (!line.Rtl && IsInOrder(i, rest))
            {
                float x0 = layout.CaretX(Math.Max(start, line.CharStart), i);
                float x1 = layout.CaretX(Math.Min(end, line.CharEnd), i) + sliver;
                SendDecoration(index, kind, left + x0, left + x1, top, line.Height);
                continue;
            }

            // The line ends at its left in a right-to-left paragraph, past any spaces that hang there.
            float lineEnd = 0;
            if (!rest.IsEmpty)
            {
                lineEnd = line.Rtl ? MathF.Min(0, rest[0].X) : rest[^1].X + rest[^1].Advance;
            }

            while (NextStretch(ref rest, inOrder: false, start, end, in line, out float x0, out float x1))
            {
                SendDecoration(index, kind, left + x0, left + x1, top, line.Height);
            }

            float sliverX = left + (line.Rtl ? lineEnd - sliver : lineEnd);
            SendDecoration(index, kind, sliverX, sliverX + sliver, top, line.Height);
        }
    }

    // One decoration from one x to another on a line, if it has a width.
    private void SendDecoration(int index, CommandKind kind, float x0, float x1, float top, float lineHeight)
    {
        if (x1 <= x0)
        {
            return;
        }

        var rect = new RectF(x0, top, x1 - x0, lineHeight);
        if (kind == CommandKind.Underline)
        {
            // Two pixels and 8% of the line's height (on whole pixels) above the line's foot.
            float pixel = 1 / sender.PixelScale;
            float lift = PixelSnap.Round(lineHeight * 0.08f * sender.PixelScale) / sender.PixelScale;
            float underlineTop = top + lineHeight - (2 * pixel) - lift;
            float thickness = MathF.Max(1, MathF.Round(sender.PixelScale)) / sender.PixelScale;
            rect = new RectF(x0, underlineTop, x1 - x0, thickness);
        }

        sender.Send(CompositorCommand.Decoration(index + 1, kind, rect, sender.Now));
    }
}
