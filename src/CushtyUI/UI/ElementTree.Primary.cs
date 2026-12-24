using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

// The primary selection, Linux's second clipboard: what was last selected, in any app, which a middle click pastes.
// A selection made here is offered once it's finished (not on each step of a drag), and a middle press in a field or
// a document puts the caret there and pastes it.
internal sealed partial class ElementTree<TMsg>
{
    // Which selection was last offered: its kind (1 a field, 2 a document, 3 selectable text), where it is and how
    // far it goes, or none.
    private (int Kind, int Node, int Anchor, int Caret, int Version) _primaryOffered;
    private char[] _primary = new char[256];

    // Tab selected this field's text: that isn't offered, or tabbing through a form would lose what the person last
    // selected for the middle click.
    private void LeavePrimarySelection(int field, TextEditor editor) =>
        _primaryOffered = (1, field, editor.Anchor, editor.Caret, editor.TextVersion);

    /// <summary>
    /// The selection to offer as the primary selection into <paramref name="buffer"/>, its length; -1 while it is as
    /// last offered, empty or still being dragged out. A password field's selection is never offered.
    /// </summary>
    public int TakePrimarySelection(ref char[] buffer)
    {
        if (_fields.Dragged >= 0 || _documents.Dragged >= 0 || _pageSelection.Dragging)
        {
            return -1; // offered when the drag ends
        }

        (int Kind, int Node, int Anchor, int Caret, int Version) selection = default;
        TextEditor? editor = FocusedEditor;
        DocumentState? document = FocusedDocument;
        if (editor != null)
        {
            if (editor.HasSelection && !_fields.IsMasked(_focus.Node))
            {
                selection = (1, _focus.Node, editor.Anchor, editor.Caret, editor.TextVersion);
            }
        }
        else if (document != null)
        {
            if (document.HasSelection)
            {
                selection = (2, _focus.Node, document.Anchor, document.Caret, document.Version);
            }
        }
        else if (HasTextSelection)
        {
            (int anchorNode, int anchor) = _pageSelection.Anchor;
            (int focusNode, int focus) = _pageSelection.Focus;
            selection = (3, anchorNode, anchor, focusNode, focus);
        }

        if (selection == _primaryOffered)
        {
            return -1;
        }

        _primaryOffered = selection; // an empty one too, so the same text selected again is offered again
        switch (selection.Kind)
        {
            case 1:
                {
                    ReadOnlySpan<char> text = editor!.SelectedText;
                    if (buffer.Length < text.Length)
                    {
                        buffer = new char[Math.Max(buffer.Length * 2, text.Length)];
                    }

                    text.CopyTo(buffer);
                    return text.Length;
                }
            case 2:
                return document!.SelectedText(ref buffer);
            case 3:
                return GetSelectedText(ref buffer);
            default:
                return -1;
        }
    }

    /// <summary>
    /// A middle press at a window point: over a field or a document that takes text, the caret goes there and the
    /// primary selection is pasted at it, as Linux apps do. <see cref="EditResult.None"/> where nothing takes it, or
    /// the primary selection is empty.
    /// </summary>
    public EditResult PastePrimary(
        int hitVisualId,
        float x,
        float y,
        ITextInputHost? host,
        PresentationSnapshot? snapshot,
        double now)
    {
        int hit = _nodes.OfVisual(hitVisualId);
        int field = _fields.Above(hit);
        int root = field < 0 ? _documents.Above(hit) : -1;
        if (host == null || (field < 0 && root < 0))
        {
            return EditResult.None;
        }

        // Read before the caret moves: the selection may be this field's own.
        int length = host.GetPrimarySelection(ref _primary);
        if (length == 0)
        {
            return EditResult.None;
        }

        Now = now;
        LastCommands = 0;
        _pageSelection.Clear();
        if (field >= 0)
        {
            SetFocus(field, reveal: false);
            _fields.MoveCaret(field, _fields.IndexAt(field, x, y, snapshot));
            EditResult pasted = PutIn(field, _primary.AsSpan(0, length));
            _typed |= pasted == EditResult.TextChanged;
            return pasted;
        }

        SetFocus(root, reveal: false);
        DocumentAnswer answer = _documents.PasteAt(root, x, y, snapshot, _primary.AsSpan(0, length));
        Tell(root, answer.News);
        _typed |= answer.Result == EditResult.TextChanged;
        return answer.Result;
    }
}
