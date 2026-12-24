using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// The misspelled words of the fields and documents that are spellchecked, each marked on its text. They're brought
/// up to date after each update, and on a timer while a whole text has words left to check or the caret left the word
/// being typed, so they change with no render. The words themselves are found by <see cref="SpellMarks"/>, kept with
/// the text's own state; this says which texts are checked and when, and shows what was found.
/// </summary>
internal sealed class Misspellings(Nodes nodes, Marks marks, Documents documents)
{
    private readonly Dictionary<int, Root> _roots = new(2);

    // A field or a document that is checked, or that has stopped and is to lose its marks at the next Sync.
    private sealed class Root
    {
        public bool Checked;
        public TextEditor? Editor; // a field's, null for a document
        public int Key;            // what its marks were last brought up to
    }

    /// <summary>Says which words are wrong; null checks nothing.</summary>
    public ISpellChecker? Checker { get; set; }

    /// <summary>Goes up when a misspelling comes or goes, which a screen reader is told.</summary>
    public int Changes { get; private set; }

    /// <summary>
    /// Whether element <paramref name="root"/> is checked: a field with its <paramref name="editor"/>, or a document.
    /// </summary>
    public void Take(int root, TextEditor? editor, bool check)
    {
        if (!_roots.TryGetValue(root, out Root? known))
        {
            if (!check)
            {
                return;
            }

            known = new Root();
            _roots.Add(root, known);
        }

        known.Checked = check;
        known.Editor = editor;
    }

    /// <summary>Element <paramref name="root"/> is going, and its marks with it.</summary>
    public void Drop(int root) => _roots.Remove(root);

    /// <summary>
    /// Whether there is checking to do before the next update, where element <paramref name="focused"/> has the focus.
    /// </summary>
    public bool HasWork(int focused)
    {
        foreach ((int root, Root known) in _roots)
        {
            if (!known.Checked || FoundIn(root, known) is { Pending: true })
            {
                return true;
            }

            if (Checker != null && Key(root, known, root == focused) != known.Key)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks the words that changed, or with <paramref name="force"/> looks at every text, and marks what is wrong.
    /// With <paramref name="typed"/> the word at the caret of <paramref name="focused"/> is still being typed, and is
    /// left alone.
    /// </summary>
    public void Sync(int focused, bool typed, bool force)
    {
        foreach ((int root, Root known) in _roots)
        {
            if (!known.Checked)
            {
                Clear(root, known);
                _roots.Remove(root);
                continue;
            }

            if (Checker == null)
            {
                Clear(root, known);
                continue;
            }

            bool hasFocus = root == focused;
            int key = Key(root, known, hasFocus);
            if (!force && key == known.Key && FoundIn(root, known) is not { Pending: true })
            {
                continue;
            }

            if (known.Editor is { } editor)
            {
                CheckField(root, editor, hasFocus, typed, Checker);
            }
            else if (documents.At(root) is { } document)
            {
                if (!documents.IsCurrent(root))
                {
                    known.Key = key;
                    continue; // its blocks are from before the edit
                }

                CheckDocument(root, document, hasFocus, typed, Checker);
            }

            known.Key = Key(root, known, hasFocus);
        }
    }

    /// <summary>
    /// A text's formatting runs with its misspelled words folded in, for assistive technology (AT-SPI's
    /// invalid:spelling): runs split where a misspelling starts or ends. <paramref name="runs"/> unchanged if none.
    /// </summary>
    public List<TextAttributeRun>? FoldInto(List<TextAttributeRun>? runs, int root, int length)
    {
        if (Checker == null
            || !_roots.TryGetValue(root, out Root? known)
            || FoundIn(root, known) is not { Count: > 0 } found)
        {
            return runs;
        }

        var result = new List<TextAttributeRun>();
        int run = 0;
        int word = 0;
        int count = runs?.Count ?? 0;
        int position = 0;
        while (position < length)
        {
            // what applies at position, and the next index where that changes
            while (run < count && runs![run].End <= position)
            {
                run++;
            }

            while (word < found.Count && found.EndOf(word) <= position)
            {
                word++;
            }

            RichMark shown = run < count && runs![run].Start <= position ? runs[run].Marks : RichMark.None;
            bool wrong = word < found.Count && found.StartOf(word) <= position;
            int next = length;
            if (run < count)
            {
                next = Math.Min(next, runs![run].Start > position ? runs[run].Start : runs[run].End);
            }

            if (word < found.Count)
            {
                next = Math.Min(next, found.StartOf(word) > position ? found.StartOf(word) : found.EndOf(word));
            }

            if (shown != RichMark.None || wrong)
            {
                result.Add(new TextAttributeRun(position, next, shown, wrong));
            }

            position = next;
        }

        return result;
    }

    private SpellMarks? FoundIn(int root, Root known) =>
        known.Editor is { } editor ? editor.SpellMarks : documents.At(root)?.SpellMarks;

    // What a text's marks depend on besides the checker's answers: its text, caret, composition and focus.
    private int Key(int root, Root known, bool hasFocus)
    {
        int answers = Checker?.Version ?? 0;
        if (known.Editor is { } editor)
        {
            return HashCode.Combine(editor.Version, editor.SpellMarks?.Version ?? -1, hasFocus, answers);
        }

        if (documents.At(root) is { } document)
        {
            return HashCode.Combine(
                document.Version,
                document.ShapeVersion,
                document.SpellMarks?.Version ?? -1,
                hasFocus,
                answers,
                documents.ShapeOf(root));
        }

        return 0;
    }

    private void CheckField(int root, TextEditor editor, bool hasFocus, bool typed, ISpellChecker checker)
    {
        SpellMarks found = editor.SpellMarks ??= new SpellMarks();
        if (found.Update(editor.Text, hasFocus ? editor.Caret : -1, typed && hasFocus, checker))
        {
            Changes++;
        }

        if (!nodes[root].ShowsPlaceholder)
        {
            Add(found, 0, editor.Text.Length, editor.Caret, editor.Preedit.Length);
        }

        Show(root);
    }

    private void CheckDocument(int root, DocumentState document, bool hasFocus, bool typed, ISpellChecker checker)
    {
        SpellMarks found = document.KeepSpellMarks();
        if (found.Update(document.Text, hasFocus ? document.Caret : -1, typed && hasFocus, checker))
        {
            Changes++;
        }

        ReadOnlySpan<int> paragraphs = documents.Paragraphs(root);
        for (int block = 0; block < paragraphs.Length; block++)
        {
            int paragraph = paragraphs[block];
            if (paragraph < 0)
            {
                continue;
            }

            if (!nodes[paragraph].ShowsPlaceholder)
            {
                int composing = Documents.Composing(document, block);
                Add(found, document.BlockStart(block), document.BlockEnd(block), document.Caret, composing);
            }

            Show(paragraph);
        }
    }

    // A text that is checked no more: what was found goes, and so do its marks.
    private void Clear(int root, Root known)
    {
        if (FoundIn(root, known) is { Count: > 0 })
        {
            Changes++;
        }

        Show(root); // whatever it is now: a field may have become plain text
        if (known.Editor is { } editor)
        {
            editor.SpellMarks = null;
        }
        else if (documents.At(root) is { } document)
        {
            document.DropSpellMarks();
            foreach (int paragraph in documents.Paragraphs(root))
            {
                if (paragraph >= 0)
                {
                    Show(paragraph);
                }
            }
        }
    }

    // The words found between from and to, the part one text shows, where composing characters are shown at the caret.
    private void Add(SpellMarks found, int from, int to, int caret, int composing)
    {
        for (int word = found.FirstEndingAfter(from); word < found.Count; word++)
        {
            int start = found.StartOf(word);
            if (start >= to)
            {
                break;
            }

            var range = new MarkRange(start - from, found.EndOf(word) - from, MarkLook.Squiggle);
            marks.Add(in range, caret - from, composing);
        }
    }

    // The words added are all that text index has.
    private void Show(int index)
    {
        if (marks.Set(index, MarkSource.Spelling))
        {
            marks.Send(index);
        }
    }
}
