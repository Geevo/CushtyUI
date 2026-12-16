using GpuCs.Text;

namespace GpuCs.UI;

// What a text field marks on its text: the app's marks (TextMarks), a wavy line under each in its kind's colour, as an
// editor marks what a compiler found; its find matches (TextMatches); and its selection while another element has the
// focus (a find box beside it), paler, as an editor keeps showing it. Marks draws them.
public sealed partial class ElementTree<TMsg>
{
    private readonly Marks _marks;

    private void SetTextMarks(int index, in FieldDesc field)
    {
        if (field.Editor is { } editor && !field.Masked)
        {
            for (int mark = 0; mark < (field.TextMarks?.Count ?? 0); mark++)
            {
                TextMark marked = field.TextMarks![mark];
                MarkField(editor, marked.Start, marked.Length, MarkLook.Squiggle, MarkColor(marked.Kind));
            }

            for (int match = 0; match < (field.TextMatches?.Count ?? 0); match++)
            {
                TextMatch found = field.TextMatches![match];
                MarkLook look = match == field.CurrentMatch ? MarkLook.CurrentMatch : MarkLook.Match;
                MarkField(editor, found.Start, found.Length, look);
            }
        }

        bool changed = _marks.Set(index, MarkSource.Field);
        changed |= SetInactiveSelection(index);
        if (changed)
        {
            MarkDirty(index);
        }
    }

    // A field's selection while it hasn't the focus (nor has it parked under a menu, which shows it as it is).
    private bool SetInactiveSelection(int index)
    {
        if (_editors[index] is { HasSelection: true } editor
            && index != _focused
            && index != _parkedSelection
            && !_nodes[index].Masked
            && !_nodes[index].ShowsPlaceholder)
        {
            int length = editor.SelectionEnd - editor.SelectionStart;
            MarkField(editor, editor.SelectionStart, length, MarkLook.InactiveSelection);
        }

        return _marks.Set(index, MarkSource.InactiveSelection);
    }

    // A stretch of a field's text, where it's shown: after the caret, past what an input method composes.
    private void MarkField(TextEditor editor, int start, int length, MarkLook look, int ink = -1)
    {
        int end = start + Math.Max(0, length);
        int composing = editor.Preedit.Length;
        int shownStart = start >= editor.Caret ? start + composing : start;
        int shownEnd = end >= editor.Caret ? end + composing : end;
        _marks.Add(new MarkRange(shownStart, shownEnd, look, ink));
    }

    // The focus came to or left field index: its selection is drawn by the caret's decorations, or kept as rectangles.
    private void FieldFocusChanged(int index)
    {
        if (index < 0 || !_nodes[index].Alive || _editors[index] == null)
        {
            return;
        }

        if (SetInactiveSelection(index))
        {
            MarkDirty(index);
        }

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
}
