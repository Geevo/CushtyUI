using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// Spellchecking: text fields and documents marked .Spellcheck() keep their misspelled words in
// SpellMarks on their editor state, brought up to date after each update and on a timer while a whole-text check
// has words left or the caret left the word being typed. Marks draws each misspelling, so they move with no render.
public sealed partial class ElementTree<TMsg>
{
    private int[] _spellRoots = new int[8];
    private int _spellRootCount;
    private int _spellPass;

    /// <summary>
    /// The checker for fields marked <c>Spellcheck</c>; null checks nothing. Setting it checks them again.
    /// </summary>
    public ISpellChecker? Spelling
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field = value;
            SyncSpelling(typed: false, force: true);
        }
    }

    private void AddSpellRoot(int node)
    {
        if (_spellRootCount == _spellRoots.Length)
        {
            Array.Resize(ref _spellRoots, _spellRootCount * 2);
        }

        _spellRoots[_spellRootCount++] = node;
    }

    /// <summary>When the spelling timer wants to run: now while there is checking left to do, else never.</summary>
    public double SpellTimerDue
    {
        get
        {
            if (_spellRootCount == 0)
            {
                return double.PositiveInfinity;
            }

            for (int i = 0; i < _spellRootCount; i++)
            {
                int root = _spellRoots[i];
                if (!_nodes[root].Alive || !_nodes[root].Spellcheck)
                {
                    return 0; // to drop it
                }

                if (SpellMarksOf(root) is { Pending: true })
                {
                    return 0;
                }

                if (Spelling != null && SpellKey(root) != _nodes[root].SpellKey)
                {
                    return 0;
                }
            }

            return double.PositiveInfinity;
        }
    }

    /// <summary>Checks the next slice of words, and the word the caret has left; sends the changed squiggles.</summary>
    public void SpellTimer(double now)
    {
        Now = now;
        SyncSpelling(typed: false, force: false);
    }

    private SpellMarks? SpellMarksOf(int node)
    {
        if (_editors[node] is { } editor)
        {
            return editor.SpellMarks;
        }

        if (_documents.At(node) is { } document)
        {
            return document.SpellMarks;
        }

        return null;
    }

    // What a root's marks depend on besides the checker's answers: its text, caret, composition and focus.
    private int SpellKey(int node)
    {
        bool focused = node == _focused;
        if (_editors[node] is { } editor)
        {
            return HashCode.Combine(editor.Version, editor.SpellMarks?.Version ?? -1, focused, Spelling?.Version ?? 0);
        }

        if (_documents.At(node) is { } document)
        {
            return HashCode.Combine(
                document.Version,
                document.ShapeVersion,
                document.SpellMarks?.Version ?? -1,
                focused,
                Spelling?.Version ?? 0,
                _documents.ShapeOf(node));
        }

        return 0;
    }

    private void SyncSpelling(bool typed, bool force)
    {
        if (_spellRootCount == 0)
        {
            return;
        }

        _spellPass++;
        int kept = 0;
        for (int i = 0; i < _spellRootCount; i++)
        {
            int root = _spellRoots[i];
            ref Node node = ref _nodes[root];
            if (!node.Alive || !node.Spellcheck || node.SpellPass == _spellPass)
            {
                if (node.Alive && node.SpellPass != _spellPass)
                {
                    ClearSpelling(root);
                }

                continue; // dropped (or listed twice)
            }

            node.SpellPass = _spellPass;
            _spellRoots[kept++] = root;
            if (Spelling == null)
            {
                ClearSpelling(root);
                continue;
            }

            int key = SpellKey(root);
            if (!force && key == node.SpellKey && SpellMarksOf(root) is not { Pending: true })
            {
                continue;
            }

            bool focused = root == _focused;
            if (_editors[root] is { } editor)
            {
                SpellMarks marks = editor.SpellMarks ??= new SpellMarks();
                if (marks.Update(editor.Text, focused ? editor.Caret : -1, typed && focused, Spelling))
                {
                    _semanticChanges++;
                }

                if (!node.ShowsPlaceholder)
                {
                    AddMisspellings(marks, 0, editor.Text.Length, editor.Caret, editor.Preedit.Length);
                }

                ShowMisspellings(root);
            }
            else if (_documents.At(root) is { } document)
            {
                if (!_documents.IsCurrent(root))
                {
                    node.SpellKey = key;
                    continue; // its blocks are from before the edit
                }

                SpellMarks marks = document.KeepSpellMarks();
                if (marks.Update(document.Text, focused ? document.Caret : -1, typed && focused, Spelling))
                {
                    _semanticChanges++;
                }

                ReadOnlySpan<int> paragraphs = _documents.Paragraphs(root);
                for (int block = 0; block < paragraphs.Length; block++)
                {
                    int paragraph = paragraphs[block];
                    if (paragraph < 0)
                    {
                        continue;
                    }

                    if (!_nodes[paragraph].ShowsPlaceholder)
                    {
                        int composing = document.BlockOf(document.Caret) == block ? document.Preedit.Length : 0;
                        int from = document.BlockStart(block);
                        AddMisspellings(marks, from, document.BlockEnd(block), document.Caret, composing);
                    }

                    ShowMisspellings(paragraph);
                }
            }

            _nodes[root].SpellKey = SpellKey(root);
        }

        _spellRootCount = kept;
    }

    // A root that stopped checking: its marks go, and so do their squiggles.
    private void ClearSpelling(int node)
    {
        if (SpellMarksOf(node) is { Count: > 0 })
        {
            _semanticChanges++;
        }

        ShowMisspellings(node); // whatever it is now: a field may have become plain text
        if (_editors[node] is { } editor)
        {
            editor.SpellMarks = null;
        }
        else if (_documents.At(node) is { } document)
        {
            document.DropSpellMarks();
            foreach (int paragraph in _documents.Paragraphs(node))
            {
                if (paragraph >= 0)
                {
                    ShowMisspellings(paragraph);
                }
            }
        }
    }

    // A text's misspellings between from and to, where composing characters are being composed at caret.
    private void AddMisspellings(SpellMarks marks, int from, int to, int caret, int composing)
    {
        for (int mark = 0; mark < marks.Count; mark++)
        {
            int start = marks.StartOf(mark);
            int end = marks.EndOf(mark);
            if (end <= from || start >= to)
            {
                continue;
            }

            _marks.Add(new MarkRange(
                SpellDisplay(start, from, caret, composing, start: true),
                SpellDisplay(end, from, caret, composing, start: false),
                MarkLook.Squiggle));
        }
    }

    // The misspellings added are all that text index has.
    private void ShowMisspellings(int index)
    {
        if (_marks.Set(index, MarkSource.Spelling))
        {
            _marks.Send(index);
        }
    }

    // An index of the text as an index of what is shown: the composition sits at the caret.
    private static int SpellDisplay(int index, int origin, int caret, int pre, bool start)
    {
        // A start at the caret goes after the composition; an end at the caret stays before it.
        bool pastCaret = start ? index >= caret : index > caret;
        int shift = pre > 0 && pastCaret ? pre : 0;
        return index - origin + shift;
    }

    /// <summary>
    /// A text's formatting runs with its misspelled words folded in, for assistive technology (AT-SPI's
    /// invalid:spelling): runs split where a misspelling starts or ends. <paramref name="runs"/> unchanged if none.
    /// </summary>
    private List<TextAttributeRun>? SpellRuns(int node, List<TextAttributeRun>? runs, int length)
    {
        if (!_nodes[node].Spellcheck || Spelling == null || SpellMarksOf(node) is not { Count: > 0 } marks)
        {
            return runs;
        }

        var result = new List<TextAttributeRun>();
        int run = 0;
        int mark = 0;
        int count = runs?.Count ?? 0;
        int position = 0;
        while (position < length)
        {
            // what applies at i, and the next index where that changes
            while (run < count && runs![run].End <= position)
            {
                run++;
            }

            while (mark < marks.Count && marks.EndOf(mark) <= position)
            {
                mark++;
            }

            RichMark shown = run < count && runs![run].Start <= position ? runs[run].Marks : RichMark.None;
            bool wrong = mark < marks.Count && marks.StartOf(mark) <= position;
            int next = length;
            if (run < count)
            {
                next = Math.Min(next, runs![run].Start > position ? runs[run].Start : runs[run].End);
            }

            if (mark < marks.Count)
            {
                next = Math.Min(next, marks.StartOf(mark) > position ? marks.StartOf(mark) : marks.EndOf(mark));
            }

            if (shown != RichMark.None || wrong)
            {
                result.Add(new TextAttributeRun(position, next, shown, wrong));
            }

            position = next;
        }

        return result;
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
        int node = EditorAbove(hit);
        if (node >= 0)
        {
            TextEditor editor = _editors[node]!;
            int index = EditorIndexAt(node, x, y, snapshot);
            if (_focused == node
                && editor.HasSelection
                && index >= editor.SelectionStart
                && index <= editor.SelectionEnd)
            {
                return true;
            }

            ClearTextSelection();
            SetFocus(node);
            editor.MoveTo(index);
            _stickyX = float.NaN;
            SyncEditor(node);
            SyncSpelling(typed: false, force: false);
            return true;
        }

        int root = _documents.Above(hit);
        if (root < 0)
        {
            return false;
        }

        DocumentState document = _documents.At(root)!;
        int at = _documents.IndexAt(root, x, y, snapshot);
        if (_focused == root && document.HasSelection && at >= document.SelectionStart && at <= document.SelectionEnd)
        {
            return true;
        }

        ClearTextSelection();
        SetFocus(root);
        DocumentNews news = _documents.MoveCaret(root, at);
        SyncSpelling(typed: false, force: false);
        Tell(root, news);
        return true;
    }
}
