using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

// The primary selection, Linux's second clipboard: what was last selected, in any app, which a middle click pastes.
// A selection made here is offered once it's finished (not on each step of a drag), and a middle press in a field or
// a rich editor puts the caret there and pastes it.
public sealed partial class ElementTree<TMsg>
{
    // Which selection was last offered: its kind (1 a field, 2 a rich editor, 3 selectable text), where it is and how
    // far it goes, or none.
    private (int Kind, int Node, int Anchor, int Caret, int Version) _primaryOffered;
    private char[] _primary = new char[256];

    /// <summary>
    /// The selection to offer as the primary selection into <paramref name="buffer"/>, its length; -1 while it is as
    /// last offered, empty or still being dragged out. A password field's selection is never offered.
    /// </summary>
    public int TakePrimarySelection(ref char[] buffer)
    {
        if (_selecting >= 0 || _richSelecting >= 0 || _selDragging)
        {
            return -1; // offered when the drag ends
        }

        (int Kind, int Node, int Anchor, int Caret, int Version) selection = default;
        TextEditor? editor = FocusedEditor;
        RichTextState? rich = FocusedRich;
        if (editor != null)
        {
            if (editor.HasSelection && !_nodes[_focused].Masked)
            {
                selection = (1, _focused, editor.Anchor, editor.Caret, editor.TextVersion);
            }
        }
        else if (rich != null)
        {
            if (rich.HasSelection)
            {
                selection = (2, _focused, rich.Anchor, rich.Caret, rich.Version);
            }
        }
        else if (HasTextSelection)
        {
            selection = (3, _selAnchorNode, _selAnchor, _selFocusNode, _selFocus);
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
                return rich!.SelectedText(ref buffer);
            case 3:
                return GetSelectedText(ref buffer);
            default:
                return -1;
        }
    }

    /// <summary>
    /// A middle press at a window point: over a field or a rich editor that takes text, the caret goes there and the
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
        int hit = NodeOf(hitVisualId);
        int field = EditorAbove(hit);
        int root = field < 0 ? RichRootAbove(hit) : -1;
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

        _now = now;
        LastCommands = 0;
        _stickyX = float.NaN;
        ClearTextSelection();
        if (field >= 0)
        {
            TextEditor editor = _editors[field]!;
            SetFocus(field);
            editor.MoveTo(EditorIndexAt(field, x, y, snapshot), extend: false);
            length = TextEditor.NormalizeNewlines(_primary.AsSpan(0, length));
            int textVersion = editor.TextVersion;
            if (!ControlTyping(field, _primary.AsSpan(0, length)))
            {
                editor.Insert(_primary.AsSpan(0, length));
            }

            if (editor.TextVersion != textVersion)
            {
                ControlEdited(field);
                _typed = true;
                return EditResult.TextChanged;
            }

            SyncEditor(field);
            return EditResult.Handled;
        }

        RichTextState rich = Rich(root);
        int version = rich.Version;
        long shape = rich.ShapeVersion;
        SetFocus(root);
        rich.MoveTo(RichIndexAt(root, x, y, snapshot), extend: false);
        rich.Paste(_primary.AsSpan(0, length));
        if (rich.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        if (rich.ShapeVersion != shape)
        {
            _typed = true;
            return EditResult.TextChanged;
        }

        SyncRich(root);
        return EditResult.Handled;
    }
}
