using CushtyUI.Text;

namespace CushtyUI;

// What a text field marks on its text: the app's marks (TextMarks), a wavy line under each in its kind's colour, as an
// editor marks what a compiler found; its find matches (TextMatches); and its selection while another element has the
// focus (a find box beside it), paler, as an editor keeps showing it. Marks draws them.
internal sealed partial class ElementTree<TMsg>
{
    private readonly Marks _marks;

    private void SetTextMarks(int index, in FieldDesc field)
    {
        bool changed = _fields.Mark(index, in field, _theme);
        changed |= MarkFieldSelection(index);
        if (changed)
        {
            _nodes.MarkDirty(index);
        }
    }

    // A field's selection shows while it hasn't the focus, nor has it parked under a menu, which shows it as it is.
    private bool MarkFieldSelection(int index) =>
        _fields.MarkSelection(index, inactive: index != _focus.Node && index != _focus.Parked);

    // The focus came to or left field index: its selection is drawn by the caret's decorations, or kept as rectangles.
    private void FieldFocusChanged(int index)
    {
        if (index < 0 || !_nodes[index].Alive || _nodes[index].Field == null)
        {
            return;
        }

        if (MarkFieldSelection(index))
        {
            _nodes.MarkDirty(index);
        }

        SyncText(index);
    }
}
