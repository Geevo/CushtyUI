using System.Globalization;

namespace GpuCs.Text;

/// <summary>Inline formatting of rich text. <see cref="Link"/> is set where a run has an address (see <see cref="RichTextState.LinkAt"/>).</summary>
[Flags]
public enum RichMark : byte { None = 0, Bold = 1, Italic = 2, Underline = 4, Strikethrough = 8, Code = 16, Link = 32 }

/// <summary>What a block of rich text is.</summary>
public enum RichBlockKind : byte { Paragraph, Bullet, Numbered, Quote, Code, Heading1, Heading2, Heading3 }

/// <summary>A block's kind and, for list items, its level (0 is the outermost).</summary>
public readonly record struct RichBlock(RichBlockKind Kind, int Level = 0)
{
    public bool IsList => Kind is RichBlockKind.Bullet or RichBlockKind.Numbered;
    public bool IsHeading => Kind >= RichBlockKind.Heading1;
    /// <summary>1 to 3 for a heading, 0 for any other block.</summary>
    public int HeadingLevel => IsHeading ? Kind - RichBlockKind.Heading1 + 1 : 0;
    /// <summary>The heading kind for a level, 1 to 3 (deeper levels are 3).</summary>
    public static RichBlockKind Heading(int level) => (RichBlockKind)((int)RichBlockKind.Heading1 + Math.Clamp(level, 1, 3) - 1);
}

/// <summary>Whether a mark is on across the selection (or for what is typed next), off, or on for part of it.</summary>
public enum RichMarkState : byte { Off, On, Mixed }

/// <summary>Why a rich text editor sent its link message: Ctrl+K (edit the link here), or Ctrl+click on one (open it).</summary>
public enum RichLinkAction : byte { None, Edit, Open }

/// <summary>
/// An app-owned rich text document with its caret, selection, IME composition and undo history: paragraphs,
/// headings at three levels, bullet and numbered list items with levels, quotes and code blocks, holding text with bold, italic,
/// underline, strikethrough, code and links. Shown and edited by <c>ui.RichTextEditor</c>.
/// <para>
/// It is stored flat: one character buffer in which each block ends with '\n' (the last one too, hidden), a
/// parallel table of attributes (the marks and link of each character, the kind, level and identity of each
/// block on its '\n'), and a table of where the blocks end. A line break inside a block is U+2028. Indexes
/// (caret, selection) are into <see cref="Text"/>. Typing, moving and formatting allocate nothing once the
/// buffers have grown; a link's address is stored once and shared by every character in it.
/// </para>
/// </summary>
public sealed partial class RichTextState
{
    /// <summary>Ends a block in <see cref="Text"/>.</summary>
    public const char BlockSeparator = '\n';
    /// <summary>A line break inside a block (Shift+Enter, &lt;br&gt;).</summary>
    public const char LineBreak = '\u2028';
    /// <summary>The deepest list level.</summary>
    public const int MaxLevel = 8;
    /// <summary>Undo steps kept.</summary>
    public const int MaxUndo = 500;

    private const uint MarkBits = 0x1F;
    private const int LinkShift = 8;

    private char[] _text;
    private uint[] _attr;
    private int _length; // including the final '\n'

    private string?[] _links = new string?[8]; // link id - 1
    // Past LinksSearched a document's links are found by address rather than one by one: 40,000 links of their
    // own, in 600 KB of Markdown, were 800 million comparisons.
    private const int LinksSearched = 16;
    private Dictionary<string, int>? _linkIds;
    private int _linkCount;

    private int[] _blockEnd = new int[16]; // index of each block's '\n'
    private int _blockCount;
    private int _nextId = 1;

    private char[] _preedit = new char[16];
    private int _preeditLength;

    private uint _pending; // marks (and link) for what is typed next, set by a toggle with no selection
    private bool _hasPending;

    public RichTextState(int capacity = 256)
    {
        _text = new char[Math.Max(16, capacity)];
        _attr = new uint[_text.Length];
        _text[0] = BlockSeparator;
        _attr[0] = Terminator(RichBlockKind.Paragraph, 0, _nextId++);
        _length = 1;
        RebuildBlocks();
    }

    public RichTextState(string text) : this(text.Length * 2 + 16) => SetText(text);

    // Attributes ---------------------------------------------------------------------------------

    private static uint Terminator(RichBlockKind kind, int level, int id) => (uint)kind | (uint)Math.Clamp(level, 0, MaxLevel) << 3 | (uint)(id & 0xFFFFFF) << 7;
    private static RichBlockKind KindOf(uint a) => (RichBlockKind)(a & 7);
    private static int LevelOf(uint a) => (int)(a >> 3 & 15);
    private static int IdOf(uint a) => (int)(a >> 7);
    private static uint WithBlock(uint a, RichBlockKind kind, int level) => Terminator(kind, level, IdOf(a));
    private static int LinkOf(uint a) => (int)(a >> LinkShift);
    private static RichMark MarksOf(uint a) => (RichMark)(a & MarkBits) | (LinkOf(a) != 0 ? RichMark.Link : 0);
    private uint NewTerminator(RichBlockKind kind, int level)
    {
        if (_nextId >= 0xFFFFFF) _nextId = 1;
        return Terminator(kind, level, _nextId++);
    }

    // Reading ------------------------------------------------------------------------------------

    /// <summary>The document: blocks separated by '\n', line breaks inside them U+2028.</summary>
    public ReadOnlySpan<char> Text => _text.AsSpan(0, _length - 1);
    public int Length => _length - 1;
    public bool IsEmpty => _length == 1;

    /// <summary>Changes with anything: text, formatting, caret, selection, composition.</summary>
    public int Version { get; private set; }
    /// <summary>Changes with the text and its formatting only.</summary>
    public int TextVersion { get; private set; }

    public int BlockCount => _blockCount;
    /// <summary>The index of block <paramref name="b"/>'s first character.</summary>
    public int BlockStart(int b) => b == 0 ? 0 : _blockEnd[b - 1] + 1;
    /// <summary>The index just after block <paramref name="b"/>'s last character (where its '\n' is).</summary>
    public int BlockEnd(int b) => _blockEnd[b];
    public RichBlock Block(int b) => new(KindOf(_attr[_blockEnd[b]]), LevelOf(_attr[_blockEnd[b]]));
    /// <summary>A number that stays with a block while it is edited (for keys).</summary>
    public int BlockId(int b) => IdOf(_attr[_blockEnd[b]]);
    /// <summary>Block <paramref name="b"/>'s text (line breaks are U+2028).</summary>
    public ReadOnlySpan<char> BlockText(int b) => _text.AsSpan(BlockStart(b), _blockEnd[b] - BlockStart(b));

    /// <summary>The block holding <paramref name="index"/> (an index at a block's end is in that block).</summary>
    public int BlockOf(int index)
    {
        int lo = 0, hi = _blockCount - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_blockEnd[mid] < index) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>The block at the caret.</summary>
    public RichBlock BlockAt(int index) => Block(BlockOf(Math.Clamp(index, 0, Length)));

    /// <summary>The marks of the character at <paramref name="index"/>.</summary>
    public RichMark MarksAt(int index) => (uint)index < (uint)Length && _text[index] != BlockSeparator ? MarksOf(_attr[index]) : RichMark.None;

    /// <summary>The address of the link at <paramref name="index"/> (or just before it, at its end), or null.</summary>
    public string? LinkAt(int index)
    {
        int id = LinkIdAt(index);
        return id == 0 ? null : _links[id - 1];
    }

    private int LinkIdAt(int index)
    {
        if ((uint)index < (uint)Length && _text[index] != BlockSeparator && LinkOf(_attr[index]) is var a and not 0) return a;
        if (index > 0 && index <= Length && _text[index - 1] != BlockSeparator) return LinkOf(_attr[index - 1]);
        return 0;
    }

    /// <summary>The run of characters around <paramref name="index"/> sharing its link, or (index, index) for none.</summary>
    public (int Start, int End) LinkRange(int index)
    {
        int id = LinkIdAt(index);
        if (id == 0) return (index, index);
        int at = (uint)index < (uint)Length && _text[index] != BlockSeparator && LinkOf(_attr[index]) == id ? index : index - 1;
        int start = at, end = at + 1;
        while (start > 0 && _text[start - 1] != BlockSeparator && LinkOf(_attr[start - 1]) == id) start--;
        while (end < Length && _text[end] != BlockSeparator && LinkOf(_attr[end]) == id) end++;
        return (start, end);
    }

    // For the editor's rendering: a character's attributes, read as marks and a link id.
    internal uint AttrAt(int index) => _attr[index];
    internal static RichMark Marks(uint attr) => MarksOf(attr);
    internal static int LinkId(uint attr) => LinkOf(attr);
    internal static uint StyleBits(uint attr) => attr; // runs split where these differ
    internal string? LinkAddress(int id) => id == 0 ? null : _links[id - 1];
    internal ReadOnlySpan<char> RawText => _text.AsSpan(0, _length);

    // What the editor's blocks were drawn from: the text and the composition. Caret moves leave it.
    private int _preeditStamp;
    internal long ShapeVersion => ((long)TextVersion << 32) | (uint)_preeditStamp;

    // The marks typing at the caret takes (a composition is drawn with them).
    internal RichMark TypingMarks => MarksOf(TypingAttr());

    // Caret and selection --------------------------------------------------------------------------

    public int Caret { get; private set; }
    public int Anchor { get; private set; }
    public bool HasSelection => Caret != Anchor;
    public int SelectionStart => Math.Min(Caret, Anchor);
    public int SelectionEnd => Math.Max(Caret, Anchor);

    /// <summary>The IME's composition, shown at the caret.</summary>
    public ReadOnlySpan<char> Preedit => _preedit.AsSpan(0, _preeditLength);
    public int PreeditCursor { get; private set; }

    /// <summary>Set before the editor's link message: what asked for it.</summary>
    public RichLinkAction LinkAction { get; internal set; }
    /// <summary>With <see cref="RichLinkAction.Open"/>: the address clicked.</summary>
    public string? LinkClicked { get; internal set; }

    public void MoveTo(int index, bool extend = false)
    {
        index = Math.Clamp(index, 0, Length);
        if (Caret == index && (extend || Anchor == index)) return;
        Caret = index;
        if (!extend) Anchor = index;
        Moved();
    }

    public void Select(int anchor, int caret)
    {
        anchor = Math.Clamp(anchor, 0, Length);
        caret = Math.Clamp(caret, 0, Length);
        if (Anchor == anchor && Caret == caret) return;
        Anchor = anchor;
        Caret = caret;
        Moved();
    }

    public void SelectAll() => Select(0, Length);

    /// <summary>The word (or run of spaces or punctuation) at <paramref name="index"/>, within its block.</summary>
    public void SelectWord(int index)
    {
        int b = BlockOf(Math.Clamp(index, 0, Length));
        int start = BlockStart(b);
        (int a, int e) = TextEditor.WordAt(_text.AsSpan(start, _blockEnd[b] - start), index - start);
        Select(start + a, start + e);
    }

    /// <summary>The whole block at <paramref name="index"/> (a triple click).</summary>
    public void SelectBlock(int index)
    {
        int b = BlockOf(Math.Clamp(index, 0, Length));
        Select(BlockStart(b), _blockEnd[b]);
    }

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
            CaretMove.WordRight => TextEditor.WordEnd(text, Caret),
            CaretMove.Start => 0,
            _ => text.Length,
        };
        MoveTo(to, extend);
    }

    private void Moved()
    {
        _hasPending = false;
        _coalesce = Coalesce.None;
        Version++;
    }

    /// <summary>Sets the IME's composition (shown at the caret, typed over the selection when committed). Empty ends it.</summary>
    public void SetPreedit(ReadOnlySpan<char> text, int cursor)
    {
        if (text.SequenceEqual(Preedit) && cursor == PreeditCursor) return;
        if (_preedit.Length < text.Length) _preedit = new char[Math.Max(_preedit.Length * 2, text.Length)];
        text.CopyTo(_preedit);
        _preeditLength = text.Length;
        PreeditCursor = Math.Clamp(cursor < 0 ? text.Length : cursor, 0, text.Length);
        _preeditStamp++;
        Version++;
    }

    // Marks --------------------------------------------------------------------------------------------

    // What typing at the caret takes: the pending marks, else the character before it in its block (or after
    // it, at the block's start). A link carries on only inside it, not past its end.
    private uint TypingAttr()
    {
        if (_hasPending) return _pending;
        int c = Caret, b = BlockOf(c), start = BlockStart(b), end = _blockEnd[b];
        if (c > start)
        {
            uint a = _attr[c - 1];
            if (LinkOf(a) != 0 && (c >= end || LinkOf(_attr[c]) != LinkOf(a))) a &= MarkBits;
            return a;
        }
        return c < end ? _attr[c] & MarkBits : 0;
    }

    /// <summary>
    /// Whether <paramref name="mark"/> is on across the selection (Mixed when on for part of it), or, with no
    /// selection, for what is typed next.
    /// </summary>
    public RichMarkState MarkState(RichMark mark)
    {
        if (!HasSelection) return (MarksOf(TypingAttr()) & mark) != 0 ? RichMarkState.On : RichMarkState.Off;
        bool on = false, off = false;
        for (int i = SelectionStart; i < SelectionEnd; i++)
        {
            if (_text[i] == BlockSeparator) continue;
            if ((MarksOf(_attr[i]) & mark) != 0) on = true;
            else off = true;
            if (on && off) return RichMarkState.Mixed;
        }
        return on ? RichMarkState.On : RichMarkState.Off;
    }

    /// <summary>
    /// Turns <paramref name="mark"/> on across the selection, or off where it is on throughout. With no
    /// selection, for what is typed next. (Links are set with <see cref="SetLink"/>.)
    /// </summary>
    public void ToggleMark(RichMark mark)
    {
        uint bits = (uint)mark & MarkBits;
        if (bits == 0) return;
        if (!HasSelection)
        {
            uint a = TypingAttr();
            _pending = (a & bits) != 0 ? a & ~bits : a | bits;
            _hasPending = true;
            Version++;
            return;
        }
        bool remove = MarkState(mark) == RichMarkState.On;
        int s = SelectionStart, e = SelectionEnd;
        BeginRewrite(s, e);
        for (int i = 0; i < _scratchLength; i++)
            if (_scratchChars[i] != BlockSeparator) _scratchAttrs[i] = remove ? _scratchAttrs[i] & ~bits : _scratchAttrs[i] | bits;
        EndRewrite(s, e, keepSelection: true);
    }

    /// <summary>Removes the marks and links in the selection (with none, from what is typed next).</summary>
    public void ClearFormatting()
    {
        if (!HasSelection)
        {
            _pending = 0;
            _hasPending = true;
            Version++;
            return;
        }
        int s = SelectionStart, e = SelectionEnd;
        BeginRewrite(s, e);
        for (int i = 0; i < _scratchLength; i++)
            if (_scratchChars[i] != BlockSeparator) _scratchAttrs[i] = 0;
        EndRewrite(s, e, keepSelection: true);
    }

    private int InternLink(string address)
    {
        if (_linkIds != null)
        {
            if (_linkIds.TryGetValue(address, out int known)) return known;
        }
        else
        {
            for (int i = 0; i < _linkCount; i++)
                if (_links[i] == address || string.Equals(_links[i], address, StringComparison.Ordinal)) return i + 1;
        }
        if (_linkCount == _links.Length) Array.Resize(ref _links, _linkCount * 2);
        _links[_linkCount++] = address;
        if (_linkIds != null)
        {
            _linkIds[address] = _linkCount;
        }
        else if (_linkCount > LinksSearched)
        {
            _linkIds = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _linkCount; i++)
                _linkIds.TryAdd(_links[i]!, i + 1);
        }
        return _linkCount;
    }

    /// <summary>
    /// Makes the selection a link to <paramref name="address"/> (null removes links from it). With no selection,
    /// changes (or removes) the link at the caret; outside a link, inserts the address as a link.
    /// </summary>
    public void SetLink(string? address)
    {
        if (address != null && address.Length == 0) address = null;
        int s = SelectionStart, e = SelectionEnd;
        if (!HasSelection)
        {
            (s, e) = LinkRange(Caret);
            if (s == e)
            {
                if (address == null) return;
                uint a = (TypingAttr() & MarkBits) | (uint)InternLink(address) << LinkShift;
                EnsureScratch(address.Length);
                for (int i = 0; i < address.Length; i++) { _scratchChars[i] = address[i] == '\n' ? ' ' : address[i]; _scratchAttrs[i] = a; }
                _scratchLength = address.Length;
                ReplaceSelectionWithScratch(Coalesce.None);
                return;
            }
        }
        uint link = address == null ? 0 : (uint)InternLink(address) << LinkShift;
        BeginRewrite(s, e);
        for (int i = 0; i < _scratchLength; i++)
            if (_scratchChars[i] != BlockSeparator) _scratchAttrs[i] = (_scratchAttrs[i] & MarkBits) | link;
        EndRewrite(s, e, keepSelection: HasSelection);
    }

    // Blocks -------------------------------------------------------------------------------------------

    /// <summary>
    /// Makes the blocks the selection touches <paramref name="kind"/>, or paragraphs where they all are already.
    /// List items moved between bullets and numbers keep their level.
    /// </summary>
    public void ToggleBlock(RichBlockKind kind)
    {
        int b0 = BlockOf(SelectionStart), b1 = BlockOf(SelectionEnd);
        bool all = true;
        for (int b = b0; b <= b1; b++) all &= Block(b).Kind == kind;
        RichBlockKind to = all ? RichBlockKind.Paragraph : kind;
        SetBlocks(b0, b1, to, keepLevel: true, delta: 0);
    }

    /// <summary>Makes the blocks the selection touches <paramref name="block"/>.</summary>
    public void SetBlock(RichBlock block)
    {
        int b0 = BlockOf(SelectionStart), b1 = BlockOf(SelectionEnd);
        SetBlocks(b0, b1, block.Kind, keepLevel: false, delta: block.Level);
    }

    /// <summary>One level deeper for the list items the selection touches. False if none is a list item.</summary>
    public bool Indent() => ChangeLevel(1);

    /// <summary>One level out for the list items the selection touches; from the outermost, out of the list. False if none is a list item.</summary>
    public bool Outdent() => ChangeLevel(-1);

    private bool ChangeLevel(int by)
    {
        int b0 = BlockOf(SelectionStart), b1 = BlockOf(SelectionEnd);
        bool any = false;
        for (int b = b0; b <= b1; b++) any |= Block(b).IsList;
        if (!any) return false;
        int s = BlockStart(b0), e = _blockEnd[b1] + 1;
        BeginRewrite(s, e);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator) continue;
            uint a = _scratchAttrs[i];
            RichBlockKind k = KindOf(a);
            if (k is not (RichBlockKind.Bullet or RichBlockKind.Numbered)) continue;
            int level = LevelOf(a) + by;
            _scratchAttrs[i] = level < 0 ? WithBlock(a, RichBlockKind.Paragraph, 0) : WithBlock(a, k, Math.Min(level, MaxLevel));
        }
        EndRewrite(s, e, keepSelection: true);
        return true;
    }

    private void SetBlocks(int b0, int b1, RichBlockKind kind, bool keepLevel, int delta)
    {
        bool list = kind is RichBlockKind.Bullet or RichBlockKind.Numbered;
        int s = BlockStart(b0), e = _blockEnd[b1] + 1;
        BeginRewrite(s, e);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator) continue;
            uint a = _scratchAttrs[i];
            bool wasList = KindOf(a) is RichBlockKind.Bullet or RichBlockKind.Numbered;
            int level = !list ? 0 : keepLevel ? (wasList ? LevelOf(a) : 0) : delta;
            _scratchAttrs[i] = WithBlock(a, kind, level);
        }
        EndRewrite(s, e, keepSelection: true);
    }

    // Editing ------------------------------------------------------------------------------------------

    /// <summary>
    /// Types <paramref name="text"/> over the selection with the marks at the caret. '\n' starts a new block like
    /// the caret's. Consecutive typing is undone a word at a time.
    /// </summary>
    public void Insert(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return;
        uint a = TypingAttr();
        uint block = _attr[_blockEnd[BlockOf(SelectionStart)]];
        EnsureScratch(text.Length);
        int n = 0;
        bool blocks = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') continue; c = '\n'; }
            if (c == '\n')
            {
                _scratchChars[n] = BlockSeparator;
                _scratchAttrs[n++] = NewTerminator(KindOf(block), LevelOf(block));
                a &= MarkBits; // a link doesn't run on into the next block
                blocks = true;
                continue;
            }
            if (c == '\0') continue;
            _scratchChars[n] = c;
            _scratchAttrs[n++] = a;
        }
        _scratchLength = n;
        if (n > 0) ReplaceSelectionWithScratch(blocks ? Coalesce.None : Coalesce.Typing);
        if (MarkdownShortcuts && n == 1 && !blocks) Shortcut(text[^1]);
    }

    /// <summary>A line break inside the block (Shift+Enter).</summary>
    public void InsertLineBreak()
    {
        Span<char> one = [LineBreak];
        Insert(one);
    }

    /// <summary>
    /// Enter: splits the block at the caret. In an empty list item or quote it leaves the list or quote instead;
    /// in a code block it adds a line, and leaves the block from an empty last line.
    /// </summary>
    public void SplitBlock()
    {
        int group = NextGroup();
        if (HasSelection) DeleteRange(SelectionStart, SelectionEnd, group);
        int c = Caret, b = BlockOf(c), start = BlockStart(b), end = _blockEnd[b];
        uint term = _attr[end];
        RichBlockKind kind = KindOf(term);
        if (start == end && kind != RichBlockKind.Paragraph && kind != RichBlockKind.Code)
        {
            SetBlocksGrouped(b, RichBlockKind.Paragraph, 0, group);
            return;
        }
        if (kind == RichBlockKind.Code)
        {
            if (c == end && c > start && _text[c - 1] == LineBreak)
            {
                // From an empty last line: the line goes, and a paragraph follows the code.
                EnsureScratch(2);
                _scratchChars[0] = BlockSeparator;
                _scratchAttrs[0] = term;
                _scratchChars[1] = BlockSeparator;
                _scratchAttrs[1] = NewTerminator(RichBlockKind.Paragraph, 0);
                _scratchLength = 2;
                Replace(c - 1, 2, group, Coalesce.None, caretAfter: c);
                return;
            }
            Span<char> one = [LineBreak];
            InsertGrouped(one, group);
            return;
        }
        uint marks = c > start ? _attr[c - 1] & MarkBits : 0;
        EnsureScratch(1);
        _scratchChars[0] = BlockSeparator;
        _scratchAttrs[0] = NewTerminator(kind, LevelOf(term));
        _scratchLength = 1;
        Replace(c, 0, group, Coalesce.None, caretAfter: c + 1);
        // From a heading's end, the text goes on in a paragraph.
        if (kind >= RichBlockKind.Heading1 && c == end) SetBlocksGrouped(b + 1, RichBlockKind.Paragraph, 0, group);
        // What is typed in the new block carries on the marks before the split (not a link).
        _pending = marks;
        _hasPending = marks != 0;
    }

    /// <summary>
    /// Backspace: the selection, or the character (Ctrl: the word) before the caret. At a block's start a list item
    /// first goes out a level, then out of the list; a quote or code block becomes a paragraph; a paragraph joins
    /// the block before it.
    /// </summary>
    public void DeleteBackward(bool word = false)
    {
        if (HasSelection)
        {
            DeleteRange(SelectionStart, SelectionEnd, NextGroup());
            return;
        }
        int c = Caret, b = BlockOf(c), start = BlockStart(b);
        if (c == start)
        {
            RichBlock block = Block(b);
            if (block.IsList)
            {
                SetBlocksGrouped(b, block.Level > 0 ? block.Kind : RichBlockKind.Paragraph, Math.Max(0, block.Level - 1), NextGroup());
                return;
            }
            if (block.Kind != RichBlockKind.Paragraph)
            {
                SetBlocksGrouped(b, RichBlockKind.Paragraph, 0, NextGroup());
                return;
            }
            if (b == 0) return;
            DeleteRange(c - 1, c, NextGroup());
            return;
        }
        ReadOnlySpan<char> text = _text.AsSpan(start, c - start);
        int to = start + (word ? TextEditor.WordStart(text, c - start) : BackspaceStop(text, c - start));
        DeleteSimple(to, c, Coalesce.Backward);
    }

    /// <summary>Delete: the selection, or the character (Ctrl: the word) after the caret; at a block's end the next block joins it.</summary>
    public void DeleteForward(bool word = false)
    {
        if (HasSelection)
        {
            DeleteRange(SelectionStart, SelectionEnd, NextGroup());
            return;
        }
        int c = Caret, b = BlockOf(c), end = _blockEnd[b];
        if (c == end)
        {
            if (b == _blockCount - 1) return;
            DeleteRange(c, c + 1, NextGroup());
            return;
        }
        int start = BlockStart(b);
        ReadOnlySpan<char> text = _text.AsSpan(start, end - start);
        int to = start + (word ? TextEditor.WordEnd(text, c - start) : TextEditor.NextStop(text, c - start));
        DeleteSimple(c, to, Coalesce.Forward);
    }

    // Backspace removes the previous cluster, except that a trailing combining mark goes on its own (as TextEditor).
    private static int BackspaceStop(ReadOnlySpan<char> text, int i)
    {
        int stop = TextEditor.PreviousStop(text, i);
        if (i - stop < 2) return stop;
        int last = char.IsLowSurrogate(text[i - 1]) && char.IsHighSurrogate(text[i - 2]) ? i - 2 : i - 1;
        int cp = i - last == 2 ? char.ConvertToUtf32(text[last], text[last + 1]) : text[last];
        bool mark = CharUnicodeInfo.GetUnicodeCategory(cp) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        bool emojiPart = cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or 0x20E3;
        return mark && !emojiPart ? last : stop;
    }

    /// <summary>Replaces the document with plain text: one paragraph per line.</summary>
    public void SetText(ReadOnlySpan<char> text)
    {
        _length = 0;
        EnsureCapacity(text.Length + 1);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') continue; c = '\n'; }
            if (c == '\0') continue;
            _text[_length] = c;
            _attr[_length++] = c == '\n' ? NewTerminator(RichBlockKind.Paragraph, 0) : 0;
        }
        _text[_length] = BlockSeparator;
        _attr[_length++] = NewTerminator(RichBlockKind.Paragraph, 0);
        Reset();
    }

    // After the document was replaced: no history, the caret at the start.
    private void Reset()
    {
        RebuildBlocks();
        _undoCount = _redoCount = 0;
        _undoUsed = _redoUsed = 0;
        _coalesce = Coalesce.None;
        _hasPending = false;
        _preeditLength = 0;
        Caret = Anchor = 0;
        Version++;
        TextVersion++;
    }

    private void InsertGrouped(ReadOnlySpan<char> text, int group)
    {
        uint a = TypingAttr();
        EnsureScratch(text.Length);
        for (int i = 0; i < text.Length; i++) { _scratchChars[i] = text[i]; _scratchAttrs[i] = a; }
        _scratchLength = text.Length;
        int c = SelectionStart;
        Replace(c, SelectionEnd - c, group, Coalesce.None, caretAfter: c + text.Length);
    }

    private void SetBlocksGrouped(int b, RichBlockKind kind, int level, int group)
    {
        int end = _blockEnd[b];
        int caret = Caret, anchor = Anchor;
        EnsureScratch(1);
        _scratchChars[0] = BlockSeparator;
        _scratchAttrs[0] = WithBlock(_attr[end], kind, level);
        _scratchLength = 1;
        Replace(end, 1, group, Coalesce.None, caretAfter: -1);
        Select(anchor, caret);
    }

    // Deletes [a, b) inside one block, coalescing runs of Backspace or Delete.
    private void DeleteSimple(int a, int b, Coalesce kind)
    {
        if (b <= a) return;
        _scratchLength = 0;
        Replace(a, b - a, CanCoalesce(kind, a, b - a) ? _group : NextGroup(), kind, caretAfter: a);
    }

    // Deletes [a, b), which may cross blocks: what is left of the last block joins the first, which keeps its
    // kind (its '\n' takes the place of the last one's).
    private void DeleteRange(int a, int b, int group)
    {
        if (b <= a) return;
        int first = _text.AsSpan(a, b - a).IndexOf(BlockSeparator);
        if (first < 0)
        {
            _scratchLength = 0;
            Replace(a, b - a, group, Coalesce.None, caretAfter: a);
            return;
        }
        uint keep = _attr[a + first];
        int t = _blockEnd[BlockOf(b)];
        int rest = t - b;
        EnsureScratch(rest + 1);
        Array.Copy(_text, b, _scratchChars, 0, rest);
        Array.Copy(_attr, b, _scratchAttrs, 0, rest);
        _scratchChars[rest] = BlockSeparator;
        _scratchAttrs[rest] = keep;
        _scratchLength = rest + 1;
        Replace(a, t + 1 - a, group, Coalesce.None, caretAfter: a);
    }

    // Puts the scratch text over the selection: an insert spanning blocks, as for a paste.
    private void ReplaceSelectionWithScratch(Coalesce kind)
    {
        int s = SelectionStart, e = SelectionEnd;
        int group = kind == Coalesce.Typing && CanCoalesceTyping(s, e) ? _group : NextGroup();
        if (e > s && _text.AsSpan(s, e - s).Contains(BlockSeparator))
        {
            // Deleting across blocks first keeps the first block's kind; then the text goes in.
            CopyScratchAside();
            DeleteRange(s, e, group);
            RestoreScratch();
            e = s;
            kind = Coalesce.None;
        }
        int n = _scratchLength;
        Replace(s, e - s, group, kind, caretAfter: s + n);
    }

    private bool CanCoalesceTyping(int s, int e)
    {
        if (_coalesce != Coalesce.Typing || e != s || _undoCount == 0) return false;
        ref Edit top = ref _undo[_undoCount - 1];
        if (top.Pos + top.Other != s) return false;
        // A new word starts a new step: typing a non-space after a space.
        return !(_scratchLength > 0 && !char.IsWhiteSpace(_scratchChars[0]) && s > 0 && char.IsWhiteSpace(_text[s - 1]));
    }

    // Formatting rewrite: copy [s, e) to scratch, change attributes there, write it back as one step.
    private void BeginRewrite(int s, int e)
    {
        EnsureScratch(e - s);
        Array.Copy(_text, s, _scratchChars, 0, e - s);
        Array.Copy(_attr, s, _scratchAttrs, 0, e - s);
        _scratchLength = e - s;
    }

    private void EndRewrite(int s, int e, bool keepSelection)
    {
        if (_attr.AsSpan(s, e - s).SequenceEqual(_scratchAttrs.AsSpan(0, e - s))) return;
        int anchor = Anchor, caret = Caret;
        Replace(s, e - s, NextGroup(), Coalesce.None, caretAfter: -1);
        if (keepSelection) Select(anchor, caret);
        else MoveTo(caret);
        Version++;
    }

    // Scratch: the text and attributes an edit puts in.
    private char[] _scratchChars = new char[64];
    private uint[] _scratchAttrs = new uint[64];
    private int _scratchLength;
    private char[] _asideChars = new char[64];
    private uint[] _asideAttrs = new uint[64];
    private int _asideLength;

    private void EnsureScratch(int n)
    {
        if (_scratchChars.Length >= n) return;
        int size = Math.Max(n, _scratchChars.Length * 2);
        Array.Resize(ref _scratchChars, size);
        Array.Resize(ref _scratchAttrs, size);
    }

    private void CopyScratchAside()
    {
        if (_asideChars.Length < _scratchLength)
        {
            int size = Math.Max(_scratchLength, _asideChars.Length * 2);
            Array.Resize(ref _asideChars, size);
            Array.Resize(ref _asideAttrs, size);
        }
        Array.Copy(_scratchChars, _asideChars, _scratchLength);
        Array.Copy(_scratchAttrs, _asideAttrs, _scratchLength);
        _asideLength = _scratchLength;
    }

    private void RestoreScratch()
    {
        EnsureScratch(_asideLength);
        Array.Copy(_asideChars, _scratchChars, _asideLength);
        Array.Copy(_asideAttrs, _scratchAttrs, _asideLength);
        _scratchLength = _asideLength;
    }

    private void EnsureCapacity(int n)
    {
        if (_text.Length >= n) return;
        int size = Math.Max(n, _text.Length * 2);
        Array.Resize(ref _text, size);
        Array.Resize(ref _attr, size);
    }

    private void RebuildBlocks()
    {
        _blockCount = 0;
        for (int i = 0; i < _length; i++)
        {
            if (_text[i] != BlockSeparator) continue;
            if (_blockCount == _blockEnd.Length) Array.Resize(ref _blockEnd, _blockCount * 2);
            _blockEnd[_blockCount++] = i;
        }
    }

    // The primitive: [pos, pos + remove) becomes the scratch text, recorded for undo (coalescing typing and
    // deletion runs into the step on top). The caret goes to caretAfter (-1: left for the caller).
    private void Replace(int pos, int remove, int group, Coalesce kind, int caretAfter)
    {
        int insert = _scratchLength;
        Record(pos, remove, insert, group, kind);
        _redoCount = 0;
        _redoUsed = 0;
        Splice(pos, remove, _scratchChars, _scratchAttrs, 0, insert);
        if (caretAfter >= 0)
        {
            Caret = Anchor = Math.Clamp(caretAfter, 0, Length);
            _hasPending = false;
        }
        else
        {
            Caret = Math.Clamp(Caret, 0, Length);
            Anchor = Math.Clamp(Anchor, 0, Length);
        }
        _coalesce = kind;
        Version++;
        TextVersion++;
    }

    // Writes chars and attrs over [pos, pos + remove) and keeps the block table.
    private void Splice(int pos, int remove, char[] chars, uint[] attrs, int offset, int insert)
    {
        bool structural = _text.AsSpan(pos, remove).Contains(BlockSeparator) || chars.AsSpan(offset, insert).Contains(BlockSeparator);
        EnsureCapacity(_length - remove + insert);
        int tail = _length - (pos + remove);
        Array.Copy(_text, pos + remove, _text, pos + insert, tail);
        Array.Copy(_attr, pos + remove, _attr, pos + insert, tail);
        Array.Copy(chars, offset, _text, pos, insert);
        Array.Copy(attrs, offset, _attr, pos, insert);
        _length += insert - remove;
        if (structural) RebuildBlocks();
        else
        {
            int delta = insert - remove;
            if (delta != 0)
                for (int b = BlockOf(pos); b < _blockCount; b++) _blockEnd[b] += delta;
        }
    }
}
