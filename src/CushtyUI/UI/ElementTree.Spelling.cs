using CushtyUI.Compositing;
using CushtyUI.Text;

namespace CushtyUI;

// Spellchecking as the window drives it: the checker, the timer and the press that asks for a word's suggestions.
// Misspellings has the words.
internal sealed partial class ElementTree<TMsg>
{
    private readonly Misspellings _misspellings;

    /// <summary>
    /// The checker for fields marked <c>Spellcheck</c>; null checks nothing. Setting it checks them again.
    /// </summary>
    public ISpellChecker? Spelling
    {
        get => _misspellings.Checker;
        set
        {
            if (ReferenceEquals(_misspellings.Checker, value))
            {
                return;
            }

            _misspellings.Checker = value;
            _misspellings.Sync(_focus.Node, typed: false, force: true);
        }
    }

    /// <summary>When the spelling timer wants to run: now while there is checking left to do, else never.</summary>
    public double SpellTimerDue => _misspellings.HasWork(_focus.Node) ? 0 : double.PositiveInfinity;

    /// <summary>Checks the next slice of words, and the word the caret has left; sends the changed squiggles.</summary>
    public void SpellTimer(double now)
    {
        Now = now;
        _misspellings.Sync(_focus.Node, typed: false, force: false);
    }

    /// <summary>
    /// A right-button press on a text field or document, before its context menu opens: it takes the focus, and the
    /// caret goes to the press unless that is inside the selection, as desktops do, so the menu can offer the
    /// spelling of the word under the pointer. True if it was in one.
    /// </summary>
    public bool EditorContextPress(int hitVisualId, float x, float y, PresentationSnapshot? snapshot, double now)
    {
        Now = now;
        int hit = _nodes.OfVisual(hitVisualId);
        int node = _fields.Above(hit);
        if (node >= 0)
        {
            TextEditor editor = _fields.At(node)!;
            int index = _fields.IndexAt(node, x, y, snapshot);
            if (_focus.Node == node
                && editor.HasSelection
                && index >= editor.SelectionStart
                && index <= editor.SelectionEnd)
            {
                return true;
            }

            _pageSelection.Clear();
            SetFocus(node, reveal: false);
            _fields.MoveCaret(node, index);
            SyncEditor(node);
            _misspellings.Sync(_focus.Node, typed: false, force: false);
            return true;
        }

        int root = _documents.Above(hit);
        if (root < 0)
        {
            return false;
        }

        DocumentState document = _documents.At(root)!;
        int at = _documents.IndexAt(root, x, y, snapshot);
        if (_focus.Node == root
            && document.HasSelection
            && at >= document.SelectionStart
            && at <= document.SelectionEnd)
        {
            return true;
        }

        _pageSelection.Clear();
        SetFocus(root, reveal: false);
        DocumentNews news = _documents.MoveCaret(root, at);
        _misspellings.Sync(_focus.Node, typed: false, force: false);
        Tell(root, news);
        return true;
    }
}
