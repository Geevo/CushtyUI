using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// A text of several paragraphs edited as one: derive from it for an editor of your own, a rich text's, a script's or
/// an outline's. It has the caret, the selection and the input method's composition; what the text is, what's typed
/// into it and how it's undone is the document's that derives from it.
/// <para>
/// A page shows it in a column with <see cref="Element{TMsg}.Edits"/>, a paragraph a block each with
/// <see cref="Element{TMsg}.ShowsBlock"/>, drawn however the page likes: the window then puts the caret and the
/// selection on them, moves it with the pointer and the keys from one paragraph into the next, scrolls to it, takes
/// text, reads it to a screen reader and marks words spelled wrong.
/// </para>
/// </summary>
public abstract class DocumentState
{
    /// <summary>Ends a block in <see cref="Text"/>, but for the last.</summary>
    public const char BlockSeparator = '\n';

    /// <summary>A line break inside a block (Shift+Enter, &lt;br&gt;).</summary>
    public const char LineBreak = '\u2028';

    private char[] _preedit = [];
    private int _preeditLength;
    private int _preeditStamp;

    // What the document is ------------------------------------------------------------------------

    /// <summary>The text: blocks separated by '\n', line breaks inside them U+2028.</summary>
    public abstract ReadOnlySpan<char> Text { get; }

    /// <summary>How many blocks there are: one at least, for an empty text.</summary>
    public abstract int BlockCount { get; }

    /// <summary>The index of block <paramref name="block"/>'s first character.</summary>
    public abstract int BlockStart(int block);

    /// <summary>The index just after block <paramref name="block"/>'s last character (where its '\n' is).</summary>
    public abstract int BlockEnd(int block);

    /// <summary>How many characters (UTF-16) it holds.</summary>
    public virtual int Length => Text.Length;

    /// <summary>Whether it holds no text.</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>The block holding <paramref name="index"/> (an index at a block's end is in that block).</summary>
    public int BlockOf(int index)
    {
        int lo = 0;
        int hi = BlockCount - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (BlockEnd(mid) < index)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>Changes with anything: text, formatting, caret, selection, composition.</summary>
    public int Version { get; private set; }

    /// <summary>Changes with the text and its formatting only.</summary>
    public int TextVersion { get; private set; }

    /// <summary>Say so after the text or how it looks has changed: its blocks are described again.</summary>
    protected void TextChanged()
    {
        TextVersion++;
        Version++;
    }

    /// <summary>Say so after something else a page may show has changed, as how the next letter will look.</summary>
    protected void Changed() => Version++;

    // What the blocks on screen were described from: the text and the composition. Caret moves leave it.
    internal long ShapeVersion => ((long)TextVersion << 32) | (uint)_preeditStamp;

    // Caret and selection --------------------------------------------------------------------------

    /// <summary>Where the caret is in the text.</summary>
    public int Caret { get; protected set; }

    /// <summary>Where the selection was begun; it runs from here to <see cref="Caret"/>.</summary>
    public int Anchor { get; protected set; }

    /// <summary>Whether any text is selected.</summary>
    public bool HasSelection => Caret != Anchor;

    /// <summary>Where the selection begins in the text.</summary>
    public int SelectionStart => Math.Min(Caret, Anchor);

    /// <summary>Where it ends.</summary>
    public int SelectionEnd => Math.Max(Caret, Anchor);

    /// <summary>
    /// Puts the caret at <paramref name="index"/> in the text. With <paramref name="extend"/> the other end of the
    /// selection stays, as Shift and an arrow do; without it nothing is selected.
    /// </summary>
    public void MoveTo(int index, bool extend = false)
    {
        index = Math.Clamp(index, 0, Length);
        if (Caret == index && (extend || Anchor == index))
        {
            return;
        }

        Caret = index;
        if (!extend)
        {
            Anchor = index;
        }

        OnMoved();
        Changed();
    }

    /// <summary>
    /// Selects from <paramref name="anchor"/>, which stays, to <paramref name="caret"/>, where the caret goes: either
    /// may be the earlier.
    /// </summary>
    public void Select(int anchor, int caret)
    {
        anchor = Math.Clamp(anchor, 0, Length);
        caret = Math.Clamp(caret, 0, Length);
        if (Anchor == anchor && Caret == caret)
        {
            return;
        }

        Anchor = anchor;
        Caret = caret;
        OnMoved();
        Changed();
    }

    /// <summary>Selects all its text.</summary>
    public void SelectAll() => Select(0, Length);

    /// <summary>The word (or run of spaces or punctuation) at <paramref name="index"/>, within its block.</summary>
    public void SelectWord(int index)
    {
        int block = BlockOf(Math.Clamp(index, 0, Length));
        int start = BlockStart(block);
        (int wordStart, int wordEnd) = TextEditor.WordAt(Text[start..BlockEnd(block)], index - start);
        Select(start + wordStart, start + wordEnd);
    }

    /// <summary>The whole block at <paramref name="index"/> (a triple click).</summary>
    public void SelectBlock(int index)
    {
        int block = BlockOf(Math.Clamp(index, 0, Length));
        Select(BlockStart(block), BlockEnd(block));
    }

    /// <summary>
    /// Moves the caret as a key does. With <paramref name="extend"/> the selection grows or shrinks to it; without it,
    /// Left and Right go to a selection's end first.
    /// </summary>
    public void Move(CaretMove move, bool extend = false)
    {
        ReadOnlySpan<char> text = Text;
        if (!extend && HasSelection && move is CaretMove.Left or CaretMove.Right)
        {
            MoveTo(move == CaretMove.Left ? SelectionStart : SelectionEnd);
            return;
        }

        int to = move switch
        {
            CaretMove.Left => TextEditor.PreviousStop(text, Caret),
            CaretMove.Right => TextEditor.NextStop(text, Caret),
            CaretMove.WordLeft => TextEditor.WordStart(text, Caret),
            CaretMove.WordRight => TextEditor.WordRight(text, Caret),
            CaretMove.Start => 0,
            _ => text.Length,
        };
        MoveTo(to, extend);
    }

    /// <summary>The caret or the selection was moved, not by an edit: typing from here is another undo step.</summary>
    protected virtual void OnMoved()
    {
    }

    /// <summary>The input method's composition, shown at the caret, in its block.</summary>
    public ReadOnlySpan<char> Preedit => _preedit.AsSpan(0, _preeditLength);

    /// <summary>Where the caret is in <see cref="Preedit"/>.</summary>
    public int PreeditCursor { get; private set; }

    /// <summary>
    /// Sets the input method's composition (shown at the caret, typed over the selection when committed). Empty ends
    /// it.
    /// </summary>
    public void SetPreedit(ReadOnlySpan<char> text, int cursor)
    {
        if (text.SequenceEqual(Preedit) && cursor == PreeditCursor)
        {
            return;
        }

        if (_preedit.Length < text.Length)
        {
            _preedit = new char[Math.Max(Math.Max(16, _preedit.Length * 2), text.Length)];
        }

        text.CopyTo(_preedit);
        _preeditLength = text.Length;
        PreeditCursor = Math.Clamp(cursor < 0 ? text.Length : cursor, 0, text.Length);
        _preeditStamp++;
        if (!text.IsEmpty && HasSelection)
        {
            DeleteBackward(); // what is composed goes where the selection was, as what is typed does
        }

        Changed();
    }

    // Editing --------------------------------------------------------------------------------------

    /// <summary>Types <paramref name="text"/> over the selection; '\n' starts a block.</summary>
    public abstract void Insert(ReadOnlySpan<char> text);

    /// <summary>Backspace: the selection, or the character (Ctrl: the word) before the caret.</summary>
    public abstract void DeleteBackward(bool word = false);

    /// <summary>Delete: the selection, or the character (Ctrl: the word) after the caret.</summary>
    public abstract void DeleteForward(bool word = false);

    /// <summary>Pastes plain text over the selection: as typed, unless the document says otherwise.</summary>
    public virtual void Paste(ReadOnlySpan<char> text) => Insert(text);

    /// <summary>The selection as plain text, or "" when nothing is selected: what's copied.</summary>
    public virtual string SelectedText() => Text[SelectionStart..SelectionEnd].ToString();

    /// <summary>
    /// The selection as plain text into <paramref name="buffer"/> (grown if needed), its length: as
    /// <see cref="SelectedText()"/>, with nothing allocated once the buffer is big enough.
    /// </summary>
    public virtual int SelectedText(ref char[] buffer)
    {
        ReadOnlySpan<char> selected = Text[SelectionStart..SelectionEnd];
        if (buffer.Length < selected.Length)
        {
            buffer = new char[Math.Max(buffer.Length * 2, selected.Length)];
        }

        selected.CopyTo(buffer);
        return selected.Length;
    }

    /// <summary>The selection as HTML, copied beside its text for apps that take it; "" for none.</summary>
    public virtual string SelectedHtml() => "";

    /// <summary>HTML is on the clipboard and is being pasted. False has its plain text pasted instead.</summary>
    protected virtual bool OnPasteHtml(string html) => false;

    /// <summary>
    /// A key while the text has the focus, before the window does with it what any text does (the arrows, Backspace,
    /// Enter, Ctrl+C): true if the document took it, as one that undoes takes Ctrl+Z.
    /// </summary>
    protected virtual bool OnKey(int key, KeyModifiers modifiers) => false;

    internal bool FireKey(int key, KeyModifiers modifiers, bool hearsLinks)
    {
        HearsLinks = hearsLinks;
        return OnKey(key, modifiers);
    }

    internal bool FirePasteHtml(string html) => OnPasteHtml(html);

    // Links, looks and words ------------------------------------------------------------------------

    /// <summary>From <see cref="OnKey"/>: whether the page asked to hear of links (<c>OnLink</c>).</summary>
    protected bool HearsLinks { get; private set; }

    /// <summary>From a hook: send the page's <c>OnLink</c> message, as a key that edits a link does.</summary>
    protected void SendLink() => _linkSent = true;

    private bool _linkSent;

    internal bool TakeLinkSent()
    {
        bool sent = _linkSent;
        _linkSent = false;
        return sent;
    }

    /// <summary>
    /// Ctrl+click at <paramref name="index"/>, or a screen reader's press on the link there: true if there is a link to
    /// follow, for the page's <c>OnLink</c> message to be sent.
    /// </summary>
    protected virtual bool OnFollow(int index) => false;

    internal bool FireFollow(int index) => OnFollow(index);

    /// <summary>How the character at <paramref name="index"/> looks, which a screen reader can say.</summary>
    public virtual RichMark MarksAt(int index) => RichMark.None;

    /// <summary>The address of the link at <paramref name="index"/> (or just before it, at its end), or null.</summary>
    public virtual string? LinkAt(int index) => null;

    /// <summary>
    /// The characters around <paramref name="index"/> that are one link, or (index, index) for none.
    /// </summary>
    public virtual (int Start, int End) LinkRange(int index) => (index, index);

    /// <summary>
    /// How many stretches of the text are lit up behind it, in order and apart, focused or not, as what a search finds
    /// is; one scrolls into view as it becomes the <see cref="StrongHighlight"/>.
    /// </summary>
    protected virtual int HighlightCount => 0;

    /// <summary>Where highlight <paramref name="highlight"/> is.</summary>
    protected virtual (int Start, int End) HighlightAt(int highlight) => default;

    /// <summary>The highlight that shows stronger, or -1.</summary>
    protected virtual int StrongHighlight => -1;

    /// <summary>Changes whenever the highlights do.</summary>
    protected virtual int HighlightsVersion => 0;

    internal int LitCount => HighlightCount;
    internal int LitStrong => StrongHighlight;
    internal int LitVersion => HighlightsVersion;
    internal (int Start, int End) LitAt(int highlight) => HighlightAt(highlight);

    // The first highlight starting at or after index (LitCount if none).
    internal int FirstLitFrom(int index)
    {
        int lo = 0;
        int hi = HighlightCount;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (HighlightAt(mid).Start < index)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>Whether this stretch isn't prose, as code isn't: a spelling check leaves its words alone.</summary>
    protected virtual bool SkipsSpelling(int start, int end) => false;

    // Spellchecking: the misspelled words, kept by the element showing this when it is marked Spellcheck.
    internal SpellMarks? SpellMarks { get; private set; }

    internal SpellMarks KeepSpellMarks() => SpellMarks ??= new SpellMarks { Skip = SkipsSpelling };

    internal void DropSpellMarks() => SpellMarks = null;

    /// <summary>
    /// The misspelled word at (or just before) <paramref name="index"/>, with up to five suggestions; null if that
    /// word is spelled right, or the text isn't checked.
    /// </summary>
    public Misspelling? SpellingAt(int index)
    {
        if (SpellMarks?.Checker is not { } checker)
        {
            return null;
        }

        int mark = SpellMarks.MarkAt(index);
        if (mark < 0)
        {
            return null;
        }

        int markStart = SpellMarks.StartOf(mark);
        int markEnd = SpellMarks.EndOf(mark);
        if (markEnd > Length)
        {
            return null;
        }

        ReadOnlySpan<char> word = Text[markStart..markEnd];
        return new Misspelling(markStart, markEnd, word.ToString(), checker.Suggest(word));
    }
}
