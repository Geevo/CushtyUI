using CushtyUI.Platform;

namespace CushtyUI.Text;

// What a rich text does with keys beyond what any text does: marks, links, lists and undo.
public sealed partial class RichTextState
{
    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        if ((modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0)
        {
            return OnShortcut(key, shift);
        }

        switch (key)
        {
            case Keys.Enter or Keys.KeypadEnter:
                if (shift)
                {
                    InsertLineBreak();
                }
                else
                {
                    SplitBlock();
                }

                return true;
            case Keys.Tab:
                return shift ? Outdent() : Indent(); // outside a list it moves the focus
            default:
                return false;
        }
    }

    // Undo and redo take their keys with nothing left to do, too: they are still the text's.
    private bool OnShortcut(int key, bool shift)
    {
        switch (key)
        {
            case 'b' when !shift:
                ToggleMark(RichMark.Bold);
                return true;
            case 'i' when !shift:
                ToggleMark(RichMark.Italic);
                return true;
            case 'u' when !shift:
                ToggleMark(RichMark.Underline);
                return true;
            case 'k' when !shift && HearsLinks:
                LinkAction = RichLinkAction.Edit;
                LinkClicked = LinkAt(Caret) ?? (Caret > 0 ? LinkAt(Caret - 1) : null);
                SendLink();
                return true;
            case 'z' when !shift:
                Undo();
                return true;
            case 'y' or 'z':
                Redo();
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc/>
    protected override bool OnFollow(int index)
    {
        // The link at the index, or else one ending there in the same block.
        string? link = LinkAt(index);
        if (link == null && index > 0 && BlockOf(index - 1) == BlockOf(index))
        {
            link = LinkAt(index - 1);
        }

        if (link == null)
        {
            return false;
        }

        LinkAction = RichLinkAction.Open;
        LinkClicked = link;
        return true;
    }
}
