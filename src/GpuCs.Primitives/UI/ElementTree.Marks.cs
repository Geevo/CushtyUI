using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// A text field's marks (TextMarks): stretches of its text with a wavy line under each, in its kind's colour, as an
// editor marks what a compiler found. They're squiggles on the field's own visual beside its selection and spelling,
// drawn where the field laid the marked glyphs out, so wrapping, scrolling and right-to-left text keep them in place.
public sealed partial class ElementTree<TMsg>
{
    private void SetTextMarks(int index, ref ElementDesc<TMsg> desc)
    {
        ref Node node = ref _nodes[index];
        IReadOnlyList<TextMark>? marks = desc.Editor != null && !desc.Masked ? desc.TextMarks : null;
        node.TextMarks = marks;
        int markHash = 0;
        if (marks is { Count: > 0 })
        {
            var hash = new HashCode();
            hash.Add(marks.Count);
            for (int i = 0; i < marks.Count; i++)
            {
                hash.Add(marks[i]);
            }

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

    private int MarkColor(NoticeKind kind) => PackInk(kind switch
    {
        NoticeKind.Warning => _theme.Warning,
        NoticeKind.Info => _theme.Accent,
        NoticeKind.Success => _theme.Success,
        NoticeKind.Neutral => _theme.MutedText,
        _ => _theme.Error,
    });

    /// <summary>
    /// Text node <paramref name="index"/>'s marks: on each line, each stretch of a mark's glyphs as a wavy line under
    /// it. Counts them, or with <paramref name="send"/> sends them; records what was sent. A long field marks only the
    /// lines it sent.
    /// </summary>
    private int MarkRects(int index, TextLayout layout, bool send)
    {
        ref Node node = ref _nodes[index];
        if (send)
        {
            node.SentMarkHash = node.MarkHash;
        }

        IReadOnlyList<TextMark>? marks = node.TextMarks;
        TextEditor? editor = _editors[index];
        if (marks is not { Count: > 0 } || editor == null || node.MarkHash == 0)
        {
            return 0;
        }

        int length = layout.Text.Length;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        TextStyle style = layout.Style;
        DecorationMetrics metrics = Shaper!.GetDecorationMetrics(style.Font, style.Size);
        float below = MathF.Max(1, metrics.UnderlineOffset - (metrics.UnderlineThickness * 0.5f));
        int rects = 0;
        for (int mark = 0; mark < marks.Count; mark++)
        {
            TextMark textMark = marks[mark];
            int start = Math.Clamp(Shown(editor, textMark.Start), 0, length);
            int end = Math.Clamp(Shown(editor, textMark.Start + Math.Max(0, textMark.Length)), start, length);
            if (end <= start)
            {
                continue;
            }

            int ink = send ? MarkColor(textMark.Kind) : 0;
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
                float y = box.Y + dy + line.Baseline + below;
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

                    if (send)
                    {
                        float left = box.X + align + x0;
                        Send(CompositorCommand.Squiggle(index + 1, left, y, x1 - x0, _now, ink));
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
