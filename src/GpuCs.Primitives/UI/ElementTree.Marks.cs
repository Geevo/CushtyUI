using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A text field's marks (TextMarks): stretches of its text with a wavy line under each, in its kind's colour, as an
// editor marks what a compiler found. Its find matches (TextMatches), highlighted behind its text. And its selection
// while another element has the focus (a find box beside it), paler, as an editor keeps showing it. All are rectangles
// on the field's own visual beside its spelling, drawn where the field laid the glyphs out, so wrapping, scrolling and
// right-to-left text keep them in place, and kept while the focus is elsewhere.
public sealed partial class ElementTree<TMsg>
{
    private void SetTextMarks(int index, ref ElementDesc<TMsg> desc)
    {
        ref readonly FieldDesc field = ref _render.Fields[desc.Field];
        ref Node node = ref _nodes[index];
        bool marked = field.Editor != null && !field.Masked;
        node.TextMarks = marked ? field.TextMarks : null;
        node.TextMatches = marked ? field.TextMatches : null;
        node.CurrentMatch = field.CurrentMatch;
        UpdateMarkHash(index);
    }

    // What the field's marks, matches and inactive selection are, and their colours: a change sends them again.
    private void UpdateMarkHash(int index)
    {
        ref Node node = ref _nodes[index];
        IReadOnlyList<TextMark>? marks = node.TextMarks;
        IReadOnlyList<TextMatch>? matches = node.TextMatches;
        (int selectFrom, int selectTo) = InactiveSelection(index);
        int markHash = 0;
        if (marks is { Count: > 0 } || matches is { Count: > 0 } || selectTo > selectFrom)
        {
            var hash = new HashCode();
            hash.Add(marks?.Count ?? 0);
            for (int i = 0; i < (marks?.Count ?? 0); i++)
            {
                hash.Add(marks![i]);
            }

            hash.Add(matches?.Count ?? 0);
            for (int i = 0; i < (matches?.Count ?? 0); i++)
            {
                hash.Add(matches![i]);
            }

            hash.Add(node.CurrentMatch);
            hash.Add(selectFrom);
            hash.Add(selectTo);
            // the kinds' colours: a new theme sends them again
            hash.Add(_theme.Error);
            hash.Add(_theme.Warning);
            hash.Add(_theme.Accent);
            markHash = hash.ToHashCode() | 1;
        }

        if (markHash != node.MarkHash)
        {
            node.MarkHash = markHash;
            MarkDirty(index);
        }
    }

    // A field's selection while it hasn't the focus (nor has it parked under a menu, which shows it as it is): from and
    // to in its text, or (0, 0).
    private (int From, int To) InactiveSelection(int index)
    {
        TextEditor? editor = _editors[index];
        if (editor is not { HasSelection: true } || index == _focused || index == _parkedSelection
            || _nodes[index].Masked || _nodes[index].ShowsPlaceholder)
        {
            return (0, 0);
        }

        return (editor.SelectionStart, editor.SelectionEnd);
    }

    // The focus came to or left field index: its selection is drawn by the caret's decorations, or kept as rectangles.
    private void FieldFocusChanged(int index)
    {
        if (index < 0 || !_nodes[index].Alive || _editors[index] == null)
        {
            return;
        }

        UpdateMarkHash(index);
        SyncText(index);
    }

    private int MarkColor(NoticeKind kind) => PackInk(kind switch
    {
        NoticeKind.Warning => _theme.Warning,
        NoticeKind.Info => _theme.Accent,
        NoticeKind.Success => _theme.Success,
        NoticeKind.Neutral => _theme.MutedText,
        _ => _theme.Error,
    });

    /// <summary>
    /// Text node <paramref name="index"/>'s marks, matches and inactive selection: on each line, each stretch of their
    /// glyphs, a wavy line under a mark and a rectangle behind the others. Counts them, or with <paramref name="send"/>
    /// sends them; records what was sent. A long field sends only those on the lines it sent.
    /// </summary>
    private int MarkRects(int index, TextLayout layout, bool send)
    {
        ref Node node = ref _nodes[index];
        if (send)
        {
            node.SentMarkHash = node.MarkHash;
        }

        TextEditor? editor = _editors[index];
        if (editor == null || node.MarkHash == 0)
        {
            return 0;
        }

        int rects = 0;
        if (node.TextMarks is { Count: > 0 } marks)
        {
            TextStyle style = layout.Style;
            DecorationMetrics metrics = Shaper!.GetDecorationMetrics(style.Font, style.Size);
            float below = MathF.Max(1, metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f));
            for (int mark = 0; mark < marks.Count; mark++)
            {
                TextMark textMark = marks[mark];
                int ink = send ? MarkColor(textMark.Kind) : 0;
                rects += StretchRects(index, layout, editor, textMark.Start, textMark.Length, send, below, ink, 1);
            }
        }

        if (node.TextMatches is { Count: > 0 } matches)
        {
            for (int match = 0; match < matches.Count; match++)
            {
                // the current one twice over, as a rich text's find draws it
                int times = match == node.CurrentMatch ? 2 : 1;
                TextMatch found = matches[match];
                rects += StretchRects(index, layout, editor, found.Start, found.Length, send, float.NaN, 0, times);
            }
        }

        (int from, int to) = InactiveSelection(index);
        if (to > from)
        {
            rects += StretchRects(index, layout, editor, from, to - from, send, float.NaN, -1, 1);
        }

        return rects;
    }

    // One stretch of a field's text, start and length in its editor's text, on each line it's on: a squiggle in ink
    // below the baseline when below is a number, else a rectangle behind it, a match's or (ink -1) an inactive
    // selection's, sent times over. Counts them, or with send sends them.
    private int StretchRects(
        int index,
        TextLayout layout,
        TextEditor editor,
        int at,
        int count,
        bool send,
        float below,
        int ink,
        int times)
    {
        ref Node node = ref _nodes[index];
        int length = layout.Text.Length;
        int start = Math.Clamp(Shown(editor, at), 0, length);
        int end = Math.Clamp(Shown(editor, at + Math.Max(0, count)), start, length);
        if (end <= start)
        {
            return 0;
        }

        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        bool squiggle = !float.IsNaN(below);
        CommandKind kind = ink < 0 ? CommandKind.InactiveSelectRect : CommandKind.MatchRect;
        int rects = 0;
        int lastLine = layout.LineOf(Math.Max(start, end - 1));
        for (int lineIndex = layout.LineOf(start); lineIndex <= lastLine; lineIndex++)
        {
            ref readonly TextLine line = ref lines[lineIndex];
            if (end <= line.CharStart || start >= line.CharEnd)
            {
                continue;
            }

            if (node.Banded && (line.Top + line.Height < node.BandTop || line.Top > node.BandBottom))
            {
                continue;
            }

            float align = layout.AlignOffset(lineIndex, box.Z);
            int lineEnd = line.Start + line.Count;
            for (int i = line.Start; i < lineEnd;)
            {
                if (!Selected(glyphs[i].Cluster, start, end, in line))
                {
                    i++;
                    continue;
                }

                float x0 = glyphs[i].X;
                float x1 = x0 + glyphs[i].Advance;
                for (i++; i < lineEnd && Selected(glyphs[i].Cluster, start, end, in line); i++)
                {
                    x0 = MathF.Min(x0, glyphs[i].X);
                    x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                }

                float left = box.X + align + x0;
                for (int copy = 0; copy < times; copy++)
                {
                    if (send && squiggle)
                    {
                        float y = box.Y + dy + line.Baseline + below;
                        Send(CompositorCommand.Squiggle(index + 1, left, y, x1 - x0, _now, ink));
                    }
                    else if (send)
                    {
                        float top = box.Y + dy + line.Top;
                        Send(CompositorCommand.Rect(index + 1, kind, left, top, x1 - x0, line.Height, _now));
                    }

                    rects++;
                }
            }
        }

        return rects;
    }

    // Where a place in the editor's text is in the text shown: after the caret, past what an input method composes.
    private static int Shown(TextEditor editor, int at)
    {
        int composing = editor.Preedit.Length;
        return composing > 0 && at >= editor.Caret ? at + composing : at;
    }
}
