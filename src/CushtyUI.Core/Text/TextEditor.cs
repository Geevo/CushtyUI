using System.Buffers;
using System.Globalization;

namespace CushtyUI.Text;

/// <summary>
/// Caret movements that need no layout (the element tree handles visual lines: Up/Down, Home/End in multi-line fields).
/// </summary>
public enum CaretMove : byte
{
    /// <summary>One character back.</summary>
    Left,
    /// <summary>One character on.</summary>
    Right,
    /// <summary>To the start of the word, or of the one before.</summary>
    WordLeft,
    /// <summary>To the start of the next word, or on a Mac the end of this one.</summary>
    WordRight,
    /// <summary>To the start of the text.</summary>
    Start,
    /// <summary>To the end of the text.</summary>
    End,
}

/// <summary>
/// Which characters a <see cref="TextEditor"/> takes (typed, pasted or dropped); others are left out.
/// </summary>
public enum TextFilter : byte
{
    /// <summary>Anything.</summary>
    None,
    /// <summary>Digits, a sign and a decimal point or comma: a number being typed.</summary>
    Number,
    /// <summary>Hexadecimal digits and <c>#</c>: a colour being typed.</summary>
    Hex,
}

/// <summary>
/// The editable state behind a <c>TextField</c>: text, caret, selection, IME composition and undo
/// history. The application owns it (it is app state, like any other) and passes it to
/// <c>ui.TextField(editor)</c> every render; the element tree routes keyboard, text and pointer input
/// to the focused one. Every buffer is reused, so editing allocates nothing once its buffers have
/// reached their high-water marks.
/// </summary>
public sealed partial class TextEditor(int capacity = 64)
{
    private char[] _text = new char[Math.Max(16, capacity)];
    private int _length;
    private char[] _preedit = new char[16];
    private int _preeditLength;

    // Undo log: edits in order; their removed/inserted characters live in one arena.
    private struct Edit
    {
        public int Pos;
        public int RemovedStart, RemovedLength;     // into _undoChars
        public int InsertedStart, InsertedLength;
        public int CaretBefore, AnchorBefore;
        public int CaretAfter, AnchorAfter;         // what a redo selects; -1 for the end of what it put in
        public bool Typing;                         // may absorb the next keystroke (coalescing)
        public bool Deleting;                       // a run of Backspace/Delete
    }
    private Edit[] _edits = []; // made by the first edit: most fields of a form are never typed in
    private int _editCount, _undone;                // edits [0, _editCount - _undone) are applied
    private char[] _undoChars = [];
    private int _undoTop;
    private bool _coalesce;                         // cleared by anything that isn't continued typing

    /// <summary>Undo steps kept; the oldest are forgotten beyond this.</summary>
    public const int MaxUndo = 500;

    // Room for this many edits, and the characters they put in and took out, at the first one.
    private const int FirstEdits = 32, FirstUndoChars = 256;

    /// <summary>A field's text, holding this to begin with.</summary>
    public TextEditor(string text) : this(WithRoom(text.Length)) => SetText(text);

    /// <summary>The text (a view of a reused buffer: copy it if you keep it).</summary>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _length);

    /// <summary>
    /// The text as a string, for app code (validation, saving, sending). It is made once per change of the text and
    /// kept, so reading it again allocates nothing; <see cref="Text"/> never allocates. Setting it is
    /// <see cref="SetText(ReadOnlySpan{char})"/>: the caret goes to the end and the undo history is forgotten.
    /// </summary>
    public string Value
    {
        get
        {
            if (_value == null || _valueVersion != TextVersion)
            {
                (_value, _valueVersion) = (_length == 0 ? "" : new string(Text), TextVersion);
            }

            return _value;
        }
        set => SetText(value);
    }

    private string? _value;
    private int _valueVersion;

    // Spellchecking: the misspelled words, kept by the field showing this editor when it is marked Spellcheck.
    internal SpellMarks? SpellMarks;

    /// <summary>
    /// The misspelled word at (or just before) <paramref name="index"/>, with up to five suggestions; null if that
    /// word is spelled right, or the field isn't checked. For a context menu: pass the caret, or the index under the
    /// press.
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

        int markStart = SpellMarks.StartOf(mark), markEnd = SpellMarks.EndOf(mark);
        if (markEnd > _length)
        {
            return null;
        }

        ReadOnlySpan<char> word = Text[markStart..markEnd];
        return new Misspelling(markStart, markEnd, word.ToString(), checker.Suggest(word));
    }

    /// <summary>
    /// Replaces a misspelled word with <paramref name="replacement"/> (a suggestion), as one undo step.
    /// </summary>
    public void ReplaceSpelling(in Misspelling misspelling, string replacement)
    {
        if (ReadOnly
            || misspelling.End > _length
            || !Text[misspelling.Start..misspelling.End].SequenceEqual(misspelling.Word))
        {
            return;
        }

        _coalesce = false;
        Replace(misspelling.Start, misspelling.End - misspelling.Start, replacement, typing: false);
        _coalesce = false;
    }

    /// <summary>How many characters (UTF-16) it holds.</summary>
    public int Length => _length;

    /// <summary>Caret position (UTF-16 index). The selection runs between <see cref="Anchor"/> and the caret.</summary>
    public int Caret { get; private set; }

    /// <summary>Where the selection was begun; it runs from here to <see cref="Caret"/>.</summary>
    public int Anchor { get; private set; }

    /// <summary>Whether any text is selected.</summary>
    public bool HasSelection => Caret != Anchor;

    /// <summary>Where the selection begins in the text.</summary>
    public int SelectionStart => Math.Min(Caret, Anchor);

    /// <summary>Where it ends.</summary>
    public int SelectionEnd => Math.Max(Caret, Anchor);

    /// <summary>The text selected.</summary>
    public ReadOnlySpan<char> SelectedText => _text.AsSpan(SelectionStart, SelectionEnd - SelectionStart);

    /// <summary>Uncommitted IME composition shown at the caret (not part of <see cref="Text"/>).</summary>
    public ReadOnlySpan<char> Preedit => _preedit.AsSpan(0, _preeditLength);
    /// <summary>Cursor inside the composition (UTF-16 index into <see cref="Preedit"/>).</summary>
    public int PreeditCursor { get; private set; }

    /// <summary>
    /// Newlines are kept (Enter inserts one). Single-line fields turn pasted line breaks into spaces.
    /// </summary>
    public bool Multiline { get; set; }

    /// <summary>
    /// The field showing it is <c>ReadOnly()</c>: typing, pasting, cutting, deleting, undo and redo, a composition
    /// and a spelling fix change nothing, where moving, selecting and copying still work.
    /// <see cref="SetText(ReadOnlySpan{char})"/> still sets the text, as the app's own.
    /// </summary>
    public bool ReadOnly { get; internal set; }

    /// <summary>
    /// In a <see cref="Multiline"/> editor, Enter is the app's (its <c>OnKey</c>: send a message, run a command) and
    /// Shift+Enter starts a new line, as in a chat's message box. Off, Enter starts a new line.
    /// </summary>
    public bool EnterSends { get; set; }

    /// <summary>
    /// A list of suggestions is open for the text at the caret (a message box's commands or files): Up, Down, Enter
    /// and Tab go to the field's <c>OnKey</c>, to move through the list and pick from it, rather than moving the
    /// caret, starting a line or leaving the field. Escape goes there too, as it does to any field with an
    /// <c>OnKey</c>. The popup the list is in leaves the focus in the field, as it opens and as it's pressed. Turn it
    /// off when the list closes.
    /// </summary>
    public bool Suggesting { get; set; }

    /// <summary>Characters beyond this are not inserted.</summary>
    public int MaxLength { get; set; } = int.MaxValue;

    /// <summary>
    /// False: no undo history is kept, and what there was is forgotten (its characters cleared). A password field
    /// turns it off, so what was typed and deleted doesn't stay in memory. Undo and redo's keys in a field that keeps
    /// none, unless it's a password's, go on to the page's own <c>OnKey</c> and <c>Shortcut</c>.
    /// </summary>
    public bool KeepsUndo
    {
        get => _keepsUndo;
        set
        {
            if (value == _keepsUndo)
            {
                return;
            }

            _keepsUndo = value;
            if (!value)
            {
                Array.Clear(_undoChars);
                _editCount = _undone = _undoTop = 0;
                _coalesce = false;
            }
        }
    }

    private bool _keepsUndo = true;

    /// <summary>Which characters typing and pasting put in. Setting the text directly takes anything.</summary>
    public TextFilter Filter { get; set; }

    /// <summary>True if <paramref name="character"/> passes <paramref name="filter"/>.</summary>
    public static bool Accepts(TextFilter filter, char character) => filter switch
    {
        TextFilter.Number => char.IsAsciiDigit(character)
            || character is '-' or '+' or '.' or ',' or '\u2212' or '\u066B' or '\u066C', // and Arabic's two marks
        TextFilter.Hex => char.IsAsciiHexDigit(character) || character == '#',
        _ => true,
    };

    /// <summary>Bumped by every change to text, caret, selection or composition.</summary>
    public int Version { get; private set; }

    /// <summary>Bumped only when <see cref="Text"/> changes.</summary>
    public int TextVersion { get; private set; }

    /// <summary>Whether there is something to undo.</summary>
    public bool CanUndo => _editCount - _undone > 0;

    /// <summary>Whether there is something to redo.</summary>
    public bool CanRedo => _undone > 0;

    /// <summary>Replaces everything, puts the caret at the end and forgets the undo history.</summary>
    public void SetText(ReadOnlySpan<char> text) => SetText(text, normalizeNewlines: false);

    /// <summary>
    /// Replaces everything, puts the caret at the end and forgets the undo history. With
    /// <paramref name="normalizeNewlines"/>, each CRLF and lone CR becomes LF in the editor's own buffer.
    /// </summary>
    public void SetText(ReadOnlySpan<char> text, bool normalizeNewlines)
    {
        ForgetEdits();
        _length = 0;
        EnsureCapacity(WithRoom(text.Length));
        text.CopyTo(_text);
        _length = normalizeNewlines ? NormalizeNewlines(_text.AsSpan(0, text.Length)) : text.Length;
        Caret = Anchor = _length;
        _editCount = _undone = _undoTop = 0;
        _preeditLength = 0;
        _coalesce = false;
        Changed(text: true);
    }

    // Selection and caret ----------------------------------------------------------------------

    /// <summary>Puts the caret at an index; <paramref name="extend"/> selects up to it.</summary>
    public void MoveTo(int index, bool extend = false)
    {
        index = Math.Clamp(index, 0, _length);
        int anchor = extend ? Anchor : index;
        if (index == Caret && anchor == Anchor)
        {
            return;
        }

        Caret = index;
        Anchor = anchor;
        _coalesce = false;
        Changed(text: false);
    }

    /// <summary>Selects the text between two places, the caret at the second.</summary>
    public void Select(int anchor, int caret)
    {
        Anchor = Math.Clamp(anchor, 0, _length);
        Caret = Math.Clamp(caret, 0, _length);
        _coalesce = false;
        Changed(text: false);
    }

    /// <summary>Selects all its text.</summary>
    public void SelectAll() => Select(0, _length);

    /// <summary>Selects the word (or run of spaces/punctuation) around <paramref name="index"/>.</summary>
    public void SelectWord(int index)
    {
        if (_length == 0)
        {
            return;
        }

        (int start, int end) = WordAt(_text.AsSpan(0, _length), index);
        Select(start, end);
    }

    /// <summary>Moves the caret a step as an arrow key does; <paramref name="extend"/> selects on the way.</summary>
    public void Move(CaretMove move, bool extend = false)
    {
        // Without Shift, Left/Right collapse a selection to its edge rather than moving past it.
        if (!extend && HasSelection && move is CaretMove.Left or CaretMove.Right)
        {
            MoveTo(move == CaretMove.Left ? SelectionStart : SelectionEnd);
            return;
        }

        MoveTo(Target(move), extend);
    }

    private int Target(CaretMove move) => move switch
    {
        CaretMove.Left => PreviousStop(Caret),
        CaretMove.Right => NextStop(Caret),
        CaretMove.WordLeft => WordStart(Caret),
        CaretMove.WordRight => WordRight(Caret),
        CaretMove.Start => 0,
        _ => _length,
    };

    // Caret stops are grapheme cluster boundaries (UAX #29, via the runtime's StringInfo): Left/Right and
    // Delete step over a whole user-perceived character (an emoji ZWJ sequence, a flag, a letter with
    // its accents, CRLF), never into the middle of one or between the halves of a surrogate pair.
    // No allocation: StringInfo's span overload walks the text in place.
    private const int GraphemeWindow = 512;

    private int NextStop(int index) => NextStop(_text.AsSpan(0, _length), index);

    private int PreviousStop(int index) => PreviousStop(_text.AsSpan(0, _length), index);

    /// <summary>The grapheme cluster boundary after <paramref name="index"/> in <paramref name="text"/>.</summary>
    public static int NextStop(ReadOnlySpan<char> text, int index) =>
        index >= text.Length ? text.Length : index + Math.Max(1, StringInfo.GetNextTextElementLength(text[index..]));

    /// <summary>The grapheme cluster boundary before <paramref name="index"/> in <paramref name="text"/>.</summary>
    public static int PreviousStop(ReadOnlySpan<char> text, int index)
    {
        if (index <= 0)
        {
            return 0;
        }

        if (index > text.Length)
        {
            index = text.Length;
        }
        // Boundaries are found scanning forward from a known one: the start of the line (or of a window
        // before i, so a huge paragraph doesn't cost O(n) per key; a cluster longer than the window
        // is then stepped through in pieces).
        int from = Math.Max(0, index - GraphemeWindow);
        int newline = text[from..(index - 1)].LastIndexOf('\n');
        if (newline >= 0)
        {
            from += newline + 1;
        }
        else if (from > 0 && char.IsLowSurrogate(text[from]))
        {
            from++;
        }

        int stop = from;
        while (true)
        {
            int next = stop + Math.Max(1, StringInfo.GetNextTextElementLength(text[stop..]));
            if (next >= index)
            {
                return stop;
            }

            stop = next;
        }
    }

    /// <summary>
    /// The grapheme cluster boundary nearest at or before <paramref name="index"/> (i itself if it is one).
    /// </summary>
    public static int SnapStop(ReadOnlySpan<char> text, int index)
    {
        if (index <= 0)
        {
            return 0;
        }

        if (index >= text.Length)
        {
            return text.Length;
        }

        int before = PreviousStop(text, index);
        return NextStop(text, before) == index ? index : before;
    }

    /// <summary>
    /// The word, or run of spaces or punctuation, around <paramref name="index"/> within its line, by Unicode's
    /// word boundaries (<see cref="WordBoundaries"/>), as a double-click takes it on this platform.
    /// </summary>
    public static (int Start, int End) WordAt(ReadOnlySpan<char> text, int index) =>
        WordAt(text, index, WordBoundaries.PlatformStyle);

    /// <summary>
    /// The word, or run of spaces or punctuation, around <paramref name="index"/> within its line, as a
    /// double-click takes it in <paramref name="style"/>: on Windows a word takes the spaces after it.
    /// </summary>
    public static (int Start, int End) WordAt(ReadOnlySpan<char> text, int index, WordStyle style)
    {
        if (text.IsEmpty)
        {
            return (0, 0);
        }

        index = Math.Clamp(index, 0, text.Length);
        int at = index == text.Length ? index - 1 : index;
        (int start, int end, WordBoundaries.SegmentKind kind) = WordBoundaries.SegmentAt(text, at);
        if (style == WordStyle.Windows && kind == WordBoundaries.SegmentKind.Word && end < text.Length)
        {
            (_, int spacesEnd, WordBoundaries.SegmentKind next) = WordBoundaries.SegmentAt(text, end);
            end = next == WordBoundaries.SegmentKind.Space ? spacesEnd : end;
        }

        return (start, end);
    }

    /// <summary>Start of the word before <paramref name="index"/> (skipping spaces first), like Ctrl+Left.</summary>
    public static int WordStart(ReadOnlySpan<char> text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        while (index > 0)
        {
            (int start, _, WordBoundaries.SegmentKind kind) = WordBoundaries.SegmentAt(text, index - 1);
            index = start;
            if (!IsBlank(kind))
            {
                break;
            }
        }

        return index;
    }

    /// <summary>End of the word after <paramref name="index"/> (skipping spaces first), like Option+Right.</summary>
    public static int WordEnd(ReadOnlySpan<char> text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        while (index < text.Length)
        {
            (_, int end, WordBoundaries.SegmentKind kind) = WordBoundaries.SegmentAt(text, index);
            index = end;
            if (!IsBlank(kind))
            {
                break;
            }
        }

        return index;
    }

    /// <summary>
    /// Start of the word after the one at <paramref name="index"/>, like Ctrl+Right on Windows and Linux: past the
    /// rest of this word and the spaces after it, stopping at the start of the next line.
    /// </summary>
    public static int NextWordStart(ReadOnlySpan<char> text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        bool moved = false;
        while (index < text.Length)
        {
            (_, int end, WordBoundaries.SegmentKind kind) = WordBoundaries.SegmentAt(text, index);
            if (moved && !IsBlank(kind))
            {
                break;
            }

            index = end;
            moved = true;
            if (kind == WordBoundaries.SegmentKind.LineBreak)
            {
                break;
            }
        }

        return index;
    }

    /// <summary>Where Ctrl+Right, Option+Right on macOS, goes from <paramref name="index"/> in a style.</summary>
    public static int WordRight(ReadOnlySpan<char> text, int index, WordStyle style) =>
        style == WordStyle.MacOS ? WordEnd(text, index) : NextWordStart(text, index);

    /// <summary>Where Ctrl+Right (Option+Right on macOS) goes from <paramref name="index"/> on this platform.</summary>
    public static int WordRight(ReadOnlySpan<char> text, int index) =>
        WordRight(text, index, WordBoundaries.PlatformStyle);

    private static bool IsBlank(WordBoundaries.SegmentKind kind) =>
        kind is WordBoundaries.SegmentKind.Space or WordBoundaries.SegmentKind.LineBreak;

    // Backspace removes the previous cluster, except that a trailing combining mark goes on its own
    // (e + U+0301, a Devanagari vowel sign), so typing a mark and then Backspace takes back just
    // the mark. Variation selectors and the keycap mark stay part of their emoji.
    private int BackspaceStop(int index)
    {
        int stop = PreviousStop(index);
        if (index - stop < 2)
        {
            return stop;
        }

        int last = char.IsLowSurrogate(_text[index - 1]) && char.IsHighSurrogate(_text[index - 2])
            ? index - 2
            : index - 1;
        int codePoint = index - last == 2 ? char.ConvertToUtf32(_text[last], _text[last + 1]) : _text[last];
        bool mark = CharUnicodeInfo.GetUnicodeCategory(codePoint) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        bool emojiPart = codePoint is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or 0x20E3;
        return mark && !emojiPart ? last : stop;
    }

    /// <summary>Start of the word before <paramref name="index"/> (skipping spaces first), like Ctrl+Left.</summary>
    public int WordStart(int index) => WordStart(_text.AsSpan(0, _length), index);

    /// <summary>End of the word after <paramref name="index"/> (skipping spaces first), like Option+Right.</summary>
    public int WordEnd(int index) => WordEnd(_text.AsSpan(0, _length), index);

    /// <summary>Where Ctrl+Right (Option+Right on macOS) goes from <paramref name="index"/> on this platform.</summary>
    public int WordRight(int index) => WordRight(_text.AsSpan(0, _length), index);

    /// <summary>
    /// Turns each CRLF and lone CR in <paramref name="text"/> into LF, in place, and returns the new length:
    /// Windows' clipboard holds CRLF, so a paste would keep a CR on each line.
    /// </summary>
    public static int NormalizeNewlines(Span<char> text)
    {
        int written = 0;
        Span<char> rest = text;
        while (rest.IndexOf('\r') is int end && end >= 0)
        {
            rest[..end].CopyTo(text[written..]);
            written += end;
            rest = rest[(end + 1)..];
            if (!rest.IsEmpty && rest[0] == '\n')
            {
                rest = rest[1..];
            }

            text[written++] = '\n';
        }

        rest.CopyTo(text[written..]);
        return written + rest.Length;
    }

    // Editing ----------------------------------------------------------------------------------

    /// <summary>Types <paramref name="text"/> over the selection. Consecutive typing undoes word by word.</summary>
    public void Insert(ReadOnlySpan<char> text)
    {
        if (ReadOnly)
        {
            return;
        }

        if (Filter == TextFilter.None || text.IsEmpty)
        {
            InsertCore(text);
            return;
        }

        // Even at the limit a selection is deleted if any character passes the filter.
        int room = MaxLength - (_length - (SelectionEnd - SelectionStart));
        int limit = Math.Min(text.Length, Math.Max(1, room));
        char[]? rented = null;
        Span<char> kept = limit <= 256 ? stackalloc char[limit] : (rented = ArrayPool<char>.Shared.Rent(limit));
        int keptLength = 0;
        try
        {
            foreach (char character in text)
            {
                if (Accepts(Filter, character))
                {
                    kept[keptLength++] = character;
                    if (keptLength == limit)
                    {
                        break;
                    }
                }
            }

            if (keptLength != 0)
            {
                InsertCore(kept[..keptLength]);
            }
        }
        finally
        {
            if (rented != null)
            {
                kept[..keptLength].Clear();
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private void InsertCore(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty && !HasSelection)
        {
            return;
        }

        int start = SelectionStart, removed = SelectionEnd - start;
        int room = MaxLength - (_length - removed);
        if (room <= 0 && removed == 0)
        {
            return;
        }

        if (text.Length > room)
        {
            // Cut at a character's end: half a surrogate pair would be text no encoding can hold.
            int kept = Math.Max(0, room);
            if (kept > 0 && char.IsHighSurrogate(text[kept - 1]))
            {
                kept--;
            }

            if (kept == 0 && removed == 0)
            {
                return;
            }

            text = text[..kept];
        }

        Replace(start, removed, text, typing: true);
    }

    /// <summary>
    /// Backspace: deletes the selection, else the character (or with <paramref name="word"/>, the word) before the
    /// caret.
    /// </summary>
    public void DeleteBackward(bool word = false)
    {
        if (ReadOnly)
        {
            return;
        }

        if (HasSelection)
        {
            Replace(SelectionStart, SelectionEnd - SelectionStart, default, typing: false);
            return;
        }

        int from = word ? WordStart(Caret) : BackspaceStop(Caret);
        if (from == Caret)
        {
            return;
        }

        Replace(from, Caret - from, default, typing: false, deleting: !word);
    }

    /// <summary>Delete: deletes the selection, else the character (or word) after the caret.</summary>
    public void DeleteForward(bool word = false)
    {
        if (ReadOnly)
        {
            return;
        }

        if (HasSelection)
        {
            Replace(SelectionStart, SelectionEnd - SelectionStart, default, typing: false);
            return;
        }

        int to = word ? WordRight(Caret) : NextStop(Caret);
        if (to == Caret)
        {
            return;
        }

        Replace(Caret, to - Caret, default, typing: false, deleting: !word);
    }

    /// <summary>
    /// Sets the IME composition, shown at the caret in place of the selection, whose text goes as it begins (in a
    /// field with a <see cref="Filter"/>, which may take none of it, on commit). Empty ends it.
    /// </summary>
    public void SetPreedit(ReadOnlySpan<char> text, int cursor)
    {
        if (ReadOnly && !text.IsEmpty)
        {
            return;
        }

        if (text.SequenceEqual(Preedit) && cursor == PreeditCursor)
        {
            return;
        }

        if (_preedit.Length < text.Length)
        {
            _preedit = new char[Math.Max(_preedit.Length * 2, text.Length)];
        }

        text.CopyTo(_preedit);
        _preeditLength = text.Length;
        PreeditCursor = Math.Clamp(cursor < 0 ? text.Length : cursor, 0, text.Length);
        if (!text.IsEmpty && HasSelection && Filter == TextFilter.None)
        {
            // As typing, so what is committed joins it and one undo brings the selection back.
            Replace(SelectionStart, SelectionEnd - SelectionStart, default, typing: true);
            return;
        }

        Changed(text: false);
    }

    /// <summary>
    /// Puts <paramref name="text"/> in place of <paramref name="length"/> characters from <paramref name="start"/>
    /// and selects from <paramref name="anchor"/> to <paramref name="caret"/> in the text as it is then: a command's
    /// edit, lines indented or commented out, which one undo takes back whole. False, with nothing changed, in a
    /// field that is <see cref="ReadOnly"/> or where the text would pass <see cref="MaxLength"/>.
    /// </summary>
    public bool Replace(int start, int length, ReadOnlySpan<char> text, int anchor, int caret)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, _length - start);
        int longer = text.Length - length;
        if (ReadOnly || (longer > 0 && _length + longer > MaxLength))
        {
            return false;
        }

        Replace(start, length, text, typing: false);
        Caret = Math.Clamp(caret, 0, _length);
        Anchor = Math.Clamp(anchor, 0, _length);
        if (KeepsUndo)
        {
            ref Edit edit = ref _edits[_editCount - 1];
            edit.CaretAfter = Caret;
            edit.AnchorAfter = Anchor;
        }

        return true;
    }

    private void Replace(int start, int removeLength, ReadOnlySpan<char> insert, bool typing, bool deleting = false)
    {
        int insertLength = insert.Length; // single-line: line breaks become spaces (same length)
        // Record for undo (before mutating).
        if (KeepsUndo)
        {
            Record(start, removeLength, insert, typing, deleting);
        }

        Splice(start, removeLength, insert);
        Caret = Anchor = start + insertLength;
        Changed(text: true);
    }

    private void Record(int start, int removeLength, ReadOnlySpan<char> insert, bool typing, bool deleting)
    {
        _editCount -= _undone; // a new edit discards the redo branch (its characters stay until compacted)
        _undone = 0;
        if (_editCount > 0)
        {
            ref Edit last = ref _edits[_editCount - 1];
            bool atTop = last.InsertedStart + last.InsertedLength == _undoTop
                || last.RemovedStart + last.RemovedLength == _undoTop;
            // Typing: extends the last insertion if it continues it and doesn't start a new word. One with nothing in
            // it yet took a selection out for a composition, and the word committed is its own.
            if (_coalesce
                && typing
                && last.Typing
                && removeLength == 0
                && last.InsertedStart + last.InsertedLength == _undoTop
                && start == last.Pos + last.InsertedLength
                && (last.InsertedLength == 0 || !StartsWord(insert, start)))
            {
                AppendUndo(insert);
                last.InsertedLength += insert.Length;
                _coalesce = true;
                return;
            }
            // Backspace/Delete runs: grow the last deletion at whichever end it continues.
            if (_coalesce && deleting && last.Deleting && last.InsertedLength == 0 && atTop)
            {
                if (start + removeLength == last.Pos) // Backspace: prepend
                {
                    EnsureUndo(removeLength);
                    Array.Copy(_undoChars, last.RemovedStart, _undoChars, last.RemovedStart + removeLength,
                        last.RemovedLength);
                    _text.AsSpan(start, removeLength).CopyTo(_undoChars.AsSpan(last.RemovedStart));
                    _undoTop += removeLength;
                    last.RemovedLength += removeLength;
                    last.Pos = start;
                    return;
                }

                if (start == last.Pos) // Delete: append
                {
                    AppendUndo(_text.AsSpan(start, removeLength));
                    last.RemovedLength += removeLength;
                    return;
                }
            }
        }

        if (_editCount == _edits.Length)
        {
            if (_editCount >= MaxUndo)
            {
                DropOldest(_editCount / 2);
            }
            else
            {
                Array.Resize(ref _edits, Math.Max(FirstEdits, _edits.Length * 2));
            }
        }
        // Make room first: compacting while the new entry is half written would copy its unwritten
        // (or a recycled slot's stale) character ranges.
        EnsureUndo(removeLength + insert.Length);
        ref Edit edit = ref _edits[_editCount++];
        edit.Pos = start;
        edit.CaretBefore = Caret;
        edit.AnchorBefore = Anchor;
        edit.CaretAfter = edit.AnchorAfter = -1;
        edit.Typing = typing;
        edit.Deleting = deleting;
        edit.RemovedStart = _undoTop;
        edit.RemovedLength = removeLength;
        AppendUndo(_text.AsSpan(start, removeLength));
        edit.InsertedStart = _undoTop;
        edit.InsertedLength = insert.Length;
        AppendUndo(insert);
        _coalesce = typing || deleting;
    }

    // A new undo step starts at the first non-space after a space.
    private bool StartsWord(ReadOnlySpan<char> insert, int at) =>
        insert.Length > 0 && !char.IsWhiteSpace(insert[0]) && at > 0 && char.IsWhiteSpace(_text[at - 1]);

    private void AppendUndo(ReadOnlySpan<char> chars)
    {
        EnsureUndo(chars.Length);
        chars.CopyTo(_undoChars.AsSpan(_undoTop));
        _undoTop += chars.Length;
    }

    private void EnsureUndo(int extra)
    {
        if (_undoTop + extra <= _undoChars.Length)
        {
            return;
        }

        Compact();
        if (_undoTop + extra > _undoChars.Length)
        {
            Array.Resize(ref _undoChars, Math.Max(Math.Max(FirstUndoChars, _undoChars.Length * 2), _undoTop + extra));
        }
    }

    // Packs the characters of live edits (drops those of a discarded redo branch).
    private void Compact()
    {
        int top = 0;
        for (int i = 0; i < _editCount; i++)
        {
            ref Edit edit = ref _edits[i];
            Array.Copy(_undoChars, edit.RemovedStart, _undoChars, top, edit.RemovedLength);
            edit.RemovedStart = top;
            top += edit.RemovedLength;
            Array.Copy(_undoChars, edit.InsertedStart, _undoChars, top, edit.InsertedLength);
            edit.InsertedStart = top;
            top += edit.InsertedLength;
        }

        _undoTop = top;
    }

    private void DropOldest(int count)
    {
        Array.Copy(_edits, count, _edits, 0, _editCount - count);
        _editCount -= count;
        Compact();
    }

    /// <summary>Takes back the last edit. False if there's none.</summary>
    public bool Undo()
    {
        if (ReadOnly || !CanUndo)
        {
            return false;
        }

        ref Edit edit = ref _edits[_editCount - _undone - 1];
        Splice(edit.Pos, edit.InsertedLength, _undoChars.AsSpan(edit.RemovedStart, edit.RemovedLength));
        Caret = edit.CaretBefore;
        Anchor = edit.AnchorBefore;
        _undone++;
        _coalesce = false;
        Changed(text: true);
        return true;
    }

    /// <summary>Does again what was undone. False if there's nothing to.</summary>
    public bool Redo()
    {
        if (ReadOnly || !CanRedo)
        {
            return false;
        }

        ref Edit edit = ref _edits[_editCount - _undone];
        Splice(edit.Pos, edit.RemovedLength, _undoChars.AsSpan(edit.InsertedStart, edit.InsertedLength));
        int end = edit.Pos + edit.InsertedLength;
        Caret = edit.CaretAfter >= 0 ? edit.CaretAfter : end;
        Anchor = edit.AnchorAfter >= 0 ? edit.AnchorAfter : end;
        _undone--;
        _coalesce = false;
        Changed(text: true);
        return true;
    }

    private void Splice(int start, int removeLength, ReadOnlySpan<char> insert)
    {
        NoteEdit(start, removeLength, insert.Length);
        if (_lineBreaks >= 0)
        {
            _lineBreaks -= _text.AsSpan(start, removeLength).Count('\n');
        }

        EnsureCapacity(_length - removeLength + insert.Length);
        Array.Copy(_text, start + removeLength, _text, start + insert.Length, _length - start - removeLength);
        insert.CopyTo(_text.AsSpan(start));
        if (!Multiline)
        {
            // Line breaks become spaces, a CR as well as an LF: what a redo puts back is what was typed.
            Span<char> inserted = _text.AsSpan(start, insert.Length);
            inserted.Replace('\n', ' ');
            inserted.Replace('\r', ' ');
        }

        if (_lineBreaks >= 0)
        {
            _lineBreaks += _text.AsSpan(start, insert.Length).Count('\n');
        }

        _length += insert.Length - removeLength;
    }

    private void EnsureCapacity(int length)
    {
        if (_text.Length >= length)
        {
            return;
        }

        // A long text grows by a quarter, not twice over.
        int grown = _text.Length >= LongText ? _text.Length + (_text.Length / 4) : _text.Length * 2;
        int size = Math.Max(grown, length);
        if (_length == 0)
        {
            _text = new char[size];
        }
        else
        {
            Array.Resize(ref _text, size);
        }
    }

    private const int LongText = 1 << 20;

    // A text's own size and a little to type in: twice over only while that's little.
    private static int WithRoom(int length) => length < LongText ? length * 2 : length + (length / 32);

    private void Changed(bool text)
    {
        Version++;
        if (text)
        {
            TextVersion++;
        }
    }
}
