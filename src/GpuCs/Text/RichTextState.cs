using System.Globalization;

namespace GpuCs.Text;

/// <summary>
/// Inline formatting of rich text. <see cref="Link"/> is set where a run has an address (see <see
/// cref="RichTextState.LinkAt"/>).
/// </summary>
[Flags]
public enum RichMark : byte { None = 0, Bold = 1, Italic = 2, Underline = 4, Strikethrough = 8, Code = 16, Link = 32 }

/// <summary>What a block of rich text is.</summary>
public enum RichBlockKind : byte
{
    Paragraph,
    Bullet,
    Numbered,
    Quote,
    Code,
    Heading1,
    Heading2,
    Heading3,
    Heading4,
    Heading5,
    Heading6,
    /// <summary>
    /// A horizontal rule (Markdown's <c>---</c>, HTML's <c>&lt;hr&gt;</c>): a line across, with no text.
    /// </summary>
    Rule,
    /// <summary>A bulleted item with an empty box in place of its bullet (Markdown's <c>- [ ]</c>).</summary>
    Task,
    /// <summary>A bulleted item with a checked box in place of its bullet (Markdown's <c>- [x]</c>).</summary>
    TaskDone,
}

/// <summary>A block's kind and, for list items, its level (0 is the outermost).</summary>
public readonly record struct RichBlock(RichBlockKind Kind, int Level = 0)
{
    public bool IsList => IsListKind(Kind);
    /// <summary>A task item, its box checked or not.</summary>
    public bool IsTask => Kind is RichBlockKind.Task or RichBlockKind.TaskDone;
    public bool IsHeading => Kind is >= RichBlockKind.Heading1 and <= RichBlockKind.Heading6;
    /// <summary>1 to 6 for a heading, 0 for any other block.</summary>
    public int HeadingLevel => IsHeading ? Kind - RichBlockKind.Heading1 + 1 : 0;
    /// <summary>The heading kind for a level, 1 to 6 (deeper levels are 6).</summary>
    public static RichBlockKind Heading(int level) =>
        (RichBlockKind)((int)RichBlockKind.Heading1 + Math.Clamp(level, 1, 6) - 1);
    /// <summary>A list item's kind: bulleted, numbered or a task.</summary>
    public static bool IsListKind(RichBlockKind kind) =>
        kind is RichBlockKind.Bullet or RichBlockKind.Numbered or RichBlockKind.Task or RichBlockKind.TaskDone;
}

/// <summary>Whether a mark is on across the selection (or for what is typed next), off, or on for part of it.</summary>
public enum RichMarkState : byte { Off, On, Mixed }

/// <summary>
/// Why a rich text editor sent its link message: Ctrl+K (edit the link here), or Ctrl+click on one (open it).
/// </summary>
public enum RichLinkAction : byte { None, Edit, Open }

/// <summary>
/// An app-owned rich text document with its caret, selection, IME composition and undo history: paragraphs,
/// headings at six levels, rules, bullet, numbered and task list items with levels, quotes and code blocks, holding
/// text with bold, italic, underline, strikethrough, code and links. Shown and edited by <c>ui.RichTextEditor</c>.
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

    // A block's terminator: its kind in 4 bits, its level in 4 and its id in 24.
    private static uint Terminator(RichBlockKind kind, int level, int id) =>
        (uint)kind | (uint)Math.Clamp(level, 0, MaxLevel) << 4 | (uint)(id & 0xFFFFFF) << 8;
    private static RichBlockKind KindOf(uint attr) => (RichBlockKind)(attr & 15);
    private static int LevelOf(uint attr) => (int)(attr >> 4 & 15);
    private static int IdOf(uint attr) => (int)(attr >> 8);
    private static uint WithBlock(uint attr, RichBlockKind kind, int level) => Terminator(kind, level, IdOf(attr));
    private static int LinkOf(uint attr) => (int)(attr >> LinkShift);
    private static RichMark MarksOf(uint attr) => (RichMark)(attr & MarkBits) | (LinkOf(attr) != 0 ? RichMark.Link : 0);
    private uint NewTerminator(RichBlockKind kind, int level)
    {
        if (_nextId >= 0xFFFFFF)
        {
            _nextId = 1;
        }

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
    /// <summary>The index of block <paramref name="block"/>'s first character.</summary>
    public int BlockStart(int block) => block == 0 ? 0 : _blockEnd[block - 1] + 1;
    /// <summary>The index just after block <paramref name="block"/>'s last character (where its '\n' is).</summary>
    public int BlockEnd(int block) => _blockEnd[block];
    public RichBlock Block(int block) => new(KindOf(_attr[_blockEnd[block]]), LevelOf(_attr[_blockEnd[block]]));
    /// <summary>A number that stays with a block while it is edited (for keys).</summary>
    public int BlockId(int block) => IdOf(_attr[_blockEnd[block]]);
    /// <summary>Block <paramref name="block"/>'s text (line breaks are U+2028).</summary>
    public ReadOnlySpan<char> BlockText(int block) =>
        _text.AsSpan(BlockStart(block), _blockEnd[block] - BlockStart(block));

    /// <summary>The block holding <paramref name="index"/> (an index at a block's end is in that block).</summary>
    public int BlockOf(int index)
    {
        int lo = 0, hi = _blockCount - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_blockEnd[mid] < index)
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

    /// <summary>The block at the caret.</summary>
    public RichBlock BlockAt(int index) => Block(BlockOf(Math.Clamp(index, 0, Length)));

    /// <summary>The marks of the character at <paramref name="index"/>.</summary>
    public RichMark MarksAt(int index) =>
        (uint)index < (uint)Length && _text[index] != BlockSeparator ? MarksOf(_attr[index]) : RichMark.None;

    /// <summary>The address of the link at <paramref name="index"/> (or just before it, at its end), or null.</summary>
    public string? LinkAt(int index)
    {
        int id = LinkIdAt(index);
        return id == 0 ? null : _links[id - 1];
    }

    private int LinkIdAt(int index)
    {
        if ((uint)index < (uint)Length && _text[index] != BlockSeparator && LinkOf(_attr[index]) is var link and not 0)
        {
            return link;
        }

        if (index > 0 && index <= Length && _text[index - 1] != BlockSeparator)
        {
            return LinkOf(_attr[index - 1]);
        }

        return 0;
    }

    /// <summary>
    /// The run of characters around <paramref name="index"/> sharing its link, or (index, index) for none.
    /// </summary>
    public (int Start, int End) LinkRange(int index)
    {
        int id = LinkIdAt(index);
        if (id == 0)
        {
            return (index, index);
        }

        int at = (uint)index < (uint)Length && _text[index] != BlockSeparator && LinkOf(_attr[index]) == id
            ? index
            : index - 1;
        int start = at, end = at + 1;
        while (start > 0 && _text[start - 1] != BlockSeparator && LinkOf(_attr[start - 1]) == id)
        {
            start--;
        }

        while (end < Length && _text[end] != BlockSeparator && LinkOf(_attr[end]) == id)
        {
            end++;
        }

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

    // The Markdown document this state is a part of, which hears of its links' clicks too.
    internal MarkdownDocument? Document { get; set; }

    // A character of an image's text (Markdown's ![text](address)): its link is the image's address, and the link
    // the image is in, if any, is kept apart.
    internal const uint ImageBit = 0x20;
    private Dictionary<int, int>? _imageTargets; // an image's own link id: the id of the link it is in

    private Dictionary<int, TextAlign>? _blockAligns; // a block's id: how its lines go, from HTML's align
    private Dictionary<int, (float Width, float Height)>? _imageSizes; // an image's own link id: HTML's width, height

    internal void SetBlockAlign(int id, TextAlign align) => (_blockAligns ??= [])[id] = align;

    // How a read-only block's lines go: as HTML's align in Markdown said, or from the start.
    internal TextAlign BlockAlign(int block) =>
        _blockAligns != null && _blockAligns.TryGetValue(BlockId(block), out TextAlign align) ? align : TextAlign.Start;

    internal void SetImageSize(int image, float width, float height) => (_imageSizes ??= [])[image] = (width, height);

    // The width and height an image's HTML gave, 0 for its own.
    internal (float Width, float Height) ImageSize(int image) =>
        _imageSizes != null && _imageSizes.TryGetValue(image, out (float, float) size) ? size : default;

    internal static bool IsImage(uint attr) => (attr & ImageBit) != 0;

    internal void SetImageTarget(int image, int target) => (_imageTargets ??= [])[image] = target;

    // The address of the link an image is in, or null.
    internal string? ImageTarget(int image) =>
        _imageTargets != null && _imageTargets.TryGetValue(image, out int target) ? LinkAddress(target) : null;

    // A link drawn read-only, starting at index, was clicked or pressed: an image's is the link it is in, or with
    // none the image's own address.
    internal void LinkClickedAt(int index)
    {
        LinkAction = RichLinkAction.Open;
        uint attr = _attr[index];
        LinkClicked = IsImage(attr) ? ImageTarget(LinkOf(attr)) ?? LinkAt(index) : LinkAt(index);
        if (Document != null)
        {
            Document.LinkClicked = LinkClicked;
        }
    }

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

        Moved();
    }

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
        Moved();
    }

    public void SelectAll() => Select(0, Length);

    /// <summary>The word (or run of spaces or punctuation) at <paramref name="index"/>, within its block.</summary>
    public void SelectWord(int index)
    {
        int block = BlockOf(Math.Clamp(index, 0, Length));
        int start = BlockStart(block);
        (int wordStart, int wordEnd) = TextEditor.WordAt(_text.AsSpan(start, _blockEnd[block] - start), index - start);
        Select(start + wordStart, start + wordEnd);
    }

    /// <summary>The whole block at <paramref name="index"/> (a triple click).</summary>
    public void SelectBlock(int index)
    {
        int block = BlockOf(Math.Clamp(index, 0, Length));
        Select(BlockStart(block), _blockEnd[block]);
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
            CaretMove.WordRight => TextEditor.WordRight(text, Caret),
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

    /// <summary>
    /// Sets the IME's composition (shown at the caret, typed over the selection when committed). Empty ends it.
    /// </summary>
    public void SetPreedit(ReadOnlySpan<char> text, int cursor)
    {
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
        _preeditStamp++;
        Version++;
    }

    // Marks --------------------------------------------------------------------------------------------

    // What typing at the caret takes: the pending marks, else the character before it in its block (or after
    // it, at the block's start). A link carries on only inside it, not past its end.
    private uint TypingAttr()
    {
        if (_hasPending)
        {
            return _pending;
        }

        int caret = Caret, block = BlockOf(caret), start = BlockStart(block), end = _blockEnd[block];
        if (caret > start)
        {
            uint attr = _attr[caret - 1];
            if (LinkOf(attr) != 0 && (caret >= end || LinkOf(_attr[caret]) != LinkOf(attr)))
            {
                attr &= MarkBits;
            }

            return attr;
        }

        return caret < end ? _attr[caret] & MarkBits : 0;
    }

    /// <summary>
    /// Whether <paramref name="mark"/> is on across the selection (Mixed when on for part of it), or, with no
    /// selection, for what is typed next.
    /// </summary>
    public RichMarkState MarkState(RichMark mark)
    {
        if (!HasSelection)
        {
            return (MarksOf(TypingAttr()) & mark) != 0 ? RichMarkState.On : RichMarkState.Off;
        }

        bool on = false, off = false;
        for (int i = SelectionStart; i < SelectionEnd; i++)
        {
            if (_text[i] == BlockSeparator)
            {
                continue;
            }

            if ((MarksOf(_attr[i]) & mark) != 0)
            {
                on = true;
            }
            else
            {
                off = true;
            }

            if (on && off)
            {
                return RichMarkState.Mixed;
            }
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
        if (bits == 0)
        {
            return;
        }

        if (!HasSelection)
        {
            uint attr = TypingAttr();
            _pending = (attr & bits) != 0 ? attr & ~bits : attr | bits;
            _hasPending = true;
            Version++;
            return;
        }

        bool remove = MarkState(mark) == RichMarkState.On;
        int selectionStart = SelectionStart, selectionEnd = SelectionEnd;
        BeginRewrite(selectionStart, selectionEnd);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator)
            {
                _scratchAttrs[i] = remove ? _scratchAttrs[i] & ~bits : _scratchAttrs[i] | bits;
            }
        }

        EndRewrite(selectionStart, selectionEnd, keepSelection: true);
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

        int selectionStart = SelectionStart, selectionEnd = SelectionEnd;
        BeginRewrite(selectionStart, selectionEnd);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator)
            {
                _scratchAttrs[i] = 0;
            }
        }

        EndRewrite(selectionStart, selectionEnd, keepSelection: true);
    }

    // A link of its own, as an image is: what link it is in is its own, though another uses the same address.
    private int AddLink(string address)
    {
        if (_linkCount == _links.Length)
        {
            Array.Resize(ref _links, _linkCount * 2);
        }

        _links[_linkCount++] = address;
        return _linkCount;
    }

    private int InternLink(string address)
    {
        if (_linkIds != null)
        {
            if (_linkIds.TryGetValue(address, out int known))
            {
                return known;
            }
        }
        else
        {
            for (int i = 0; i < _linkCount; i++)
            {
                if (_links[i] == address || string.Equals(_links[i], address, StringComparison.Ordinal))
                {
                    return i + 1;
                }
            }
        }

        if (_linkCount == _links.Length)
        {
            Array.Resize(ref _links, _linkCount * 2);
        }

        _links[_linkCount++] = address;
        if (_linkIds != null)
        {
            _linkIds[address] = _linkCount;
        }
        else if (_linkCount > LinksSearched)
        {
            _linkIds = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _linkCount; i++)
            {
                _linkIds.TryAdd(_links[i]!, i + 1);
            }
        }

        return _linkCount;
    }

    /// <summary>
    /// Makes the selection a link to <paramref name="address"/> (null removes links from it). With no selection,
    /// changes (or removes) the link at the caret; outside a link, inserts the address as a link.
    /// </summary>
    public void SetLink(string? address)
    {
        if (address != null && address.Length == 0)
        {
            address = null;
        }

        int rangeStart = SelectionStart, rangeEnd = SelectionEnd;
        if (!HasSelection)
        {
            (rangeStart, rangeEnd) = LinkRange(Caret);
            if (rangeStart == rangeEnd)
            {
                if (address == null)
                {
                    return;
                }

                uint attr = (TypingAttr() & MarkBits) | (uint)InternLink(address) << LinkShift;
                EnsureScratch(address.Length);
                for (int i = 0; i < address.Length; i++)
                {
                    _scratchChars[i] = address[i] == '\n' ? ' ' : address[i];
                    _scratchAttrs[i] = attr;
                }

                _scratchLength = address.Length;
                ReplaceSelectionWithScratch(Coalesce.None);
                return;
            }
        }

        uint link = address == null ? 0 : (uint)InternLink(address) << LinkShift;
        BeginRewrite(rangeStart, rangeEnd);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator)
            {
                _scratchAttrs[i] = (_scratchAttrs[i] & MarkBits) | link;
            }
        }

        EndRewrite(rangeStart, rangeEnd, keepSelection: HasSelection);
    }

    // Blocks -------------------------------------------------------------------------------------------

    /// <summary>
    /// Makes the blocks the selection touches <paramref name="kind"/>, or paragraphs where they all are already.
    /// List items moved between bullets and numbers keep their level.
    /// </summary>
    public void ToggleBlock(RichBlockKind kind)
    {
        int firstBlock = BlockOf(SelectionStart), lastBlock = BlockOf(SelectionEnd);
        bool all = true;
        for (int block = firstBlock; block <= lastBlock; block++)
        {
            all &= Block(block).Kind == kind;
        }

        RichBlockKind to = all ? RichBlockKind.Paragraph : kind;
        SetBlocks(firstBlock, lastBlock, to, keepLevel: true, delta: 0);
    }

    /// <summary>Makes the blocks the selection touches <paramref name="block"/>.</summary>
    public void SetBlock(RichBlock block)
    {
        int firstBlock = BlockOf(SelectionStart), lastBlock = BlockOf(SelectionEnd);
        SetBlocks(firstBlock, lastBlock, block.Kind, keepLevel: false, delta: block.Level);
    }

    /// <summary>One level deeper for the list items the selection touches. False if none is a list item.</summary>
    public bool Indent() => ChangeLevel(1);

    /// <summary>
    /// One level out for the list items the selection touches; from the outermost, out of the list. False if none is a
    /// list item.
    /// </summary>
    public bool Outdent() => ChangeLevel(-1);

    private bool ChangeLevel(int by)
    {
        int firstBlock = BlockOf(SelectionStart), lastBlock = BlockOf(SelectionEnd);
        bool any = false;
        for (int block = firstBlock; block <= lastBlock; block++)
        {
            any |= Block(block).IsList;
        }

        if (!any)
        {
            return false;
        }

        int rangeStart = BlockStart(firstBlock), rangeEnd = _blockEnd[lastBlock] + 1;
        BeginRewrite(rangeStart, rangeEnd);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator)
            {
                continue;
            }

            uint attr = _scratchAttrs[i];
            RichBlockKind kind = KindOf(attr);
            if (!RichBlock.IsListKind(kind))
            {
                continue;
            }

            int level = LevelOf(attr) + by;
            _scratchAttrs[i] = level < 0
                ? WithBlock(attr, RichBlockKind.Paragraph, 0)
                : WithBlock(attr, kind, Math.Min(level, MaxLevel));
        }

        EndRewrite(rangeStart, rangeEnd, keepSelection: true);
        return true;
    }

    private void SetBlocks(int firstBlock, int lastBlock, RichBlockKind kind, bool keepLevel, int delta)
    {
        bool list = RichBlock.IsListKind(kind);
        int rangeStart = BlockStart(firstBlock), rangeEnd = _blockEnd[lastBlock] + 1;
        BeginRewrite(rangeStart, rangeEnd);
        for (int i = 0; i < _scratchLength; i++)
        {
            if (_scratchChars[i] != BlockSeparator)
            {
                continue;
            }

            uint attr = _scratchAttrs[i];
            bool wasList = RichBlock.IsListKind(KindOf(attr));
            int level;
            if (!list)
            {
                level = 0;
            }
            else if (keepLevel)
            {
                level = wasList ? LevelOf(attr) : 0;
            }
            else
            {
                level = delta;
            }

            _scratchAttrs[i] = WithBlock(attr, kind, level);
        }

        EndRewrite(rangeStart, rangeEnd, keepSelection: true);
    }

    // Editing ------------------------------------------------------------------------------------------

    /// <summary>
    /// Types <paramref name="text"/> over the selection with the marks at the caret. '\n' starts a new block like
    /// the caret's. Consecutive typing is undone a word at a time.
    /// </summary>
    public void Insert(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return;
        }

        uint attr = TypingAttr();
        uint block = _attr[_blockEnd[BlockOf(SelectionStart)]];
        EnsureScratch(text.Length);
        int count = 0;
        bool blocks = false;
        for (int i = 0; i < text.Length; i++)
        {
            char character = text[i];
            if (character == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }

                character = '\n';
            }

            if (character == '\n')
            {
                _scratchChars[count] = BlockSeparator;
                _scratchAttrs[count++] = NewTerminator(KindOf(block), LevelOf(block));
                attr &= MarkBits; // a link doesn't run on into the next block
                blocks = true;
                continue;
            }

            if (character == '\0')
            {
                continue;
            }

            _scratchChars[count] = character;
            _scratchAttrs[count++] = attr;
        }

        _scratchLength = count;
        if (count > 0)
        {
            ReplaceSelectionWithScratch(blocks ? Coalesce.None : Coalesce.Typing);
        }

        if (MarkdownShortcuts && count == 1 && !blocks)
        {
            Shortcut(text[^1]);
        }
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
        if (HasSelection)
        {
            DeleteRange(SelectionStart, SelectionEnd, group);
        }

        int caret = Caret, block = BlockOf(caret), start = BlockStart(block), end = _blockEnd[block];
        uint term = _attr[end];
        RichBlockKind kind = KindOf(term);
        if (start == end && kind != RichBlockKind.Paragraph && kind != RichBlockKind.Code)
        {
            SetBlocksGrouped(block, RichBlockKind.Paragraph, 0, group);
            return;
        }

        if (kind == RichBlockKind.Code)
        {
            if (caret == end && caret > start && _text[caret - 1] == LineBreak)
            {
                // From an empty last line: the line goes, and a paragraph follows the code.
                EnsureScratch(2);
                _scratchChars[0] = BlockSeparator;
                _scratchAttrs[0] = term;
                _scratchChars[1] = BlockSeparator;
                _scratchAttrs[1] = NewTerminator(RichBlockKind.Paragraph, 0);
                _scratchLength = 2;
                Replace(caret - 1, 2, group, Coalesce.None, caretAfter: caret);
                return;
            }

            Span<char> one = [LineBreak];
            InsertGrouped(one, group);
            return;
        }

        uint marks = caret > start ? _attr[caret - 1] & MarkBits : 0;
        EnsureScratch(1);
        _scratchChars[0] = BlockSeparator;
        _scratchAttrs[0] = NewTerminator(kind, LevelOf(term));
        _scratchLength = 1;
        Replace(caret, 0, group, Coalesce.None, caretAfter: caret + 1);
        // From a heading's end, the text goes on in a paragraph.
        if (new RichBlock(kind).IsHeading && caret == end)
        {
            SetBlocksGrouped(block + 1, RichBlockKind.Paragraph, 0, group);
        }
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

        int caret = Caret, blockIndex = BlockOf(caret), start = BlockStart(blockIndex);
        if (caret == start)
        {
            RichBlock block = Block(blockIndex);
            if (block.IsList)
            {
                SetBlocksGrouped(blockIndex, block.Level > 0 ? block.Kind : RichBlockKind.Paragraph,
                    Math.Max(0, block.Level - 1), NextGroup());
                return;
            }

            if (block.Kind != RichBlockKind.Paragraph)
            {
                SetBlocksGrouped(blockIndex, RichBlockKind.Paragraph, 0, NextGroup());
                return;
            }

            if (blockIndex == 0)
            {
                return;
            }

            DeleteRange(caret - 1, caret, NextGroup());
            return;
        }

        ReadOnlySpan<char> text = _text.AsSpan(start, caret - start);
        int to = start + (word ? TextEditor.WordStart(text, caret - start) : BackspaceStop(text, caret - start));
        DeleteSimple(to, caret, Coalesce.Backward);
    }

    /// <summary>
    /// Delete: the selection, or the character (Ctrl: the word) after the caret; at a block's end the next block joins
    /// it.
    /// </summary>
    public void DeleteForward(bool word = false)
    {
        if (HasSelection)
        {
            DeleteRange(SelectionStart, SelectionEnd, NextGroup());
            return;
        }

        int caret = Caret, block = BlockOf(caret), end = _blockEnd[block];
        if (caret == end)
        {
            if (block == _blockCount - 1)
            {
                return;
            }

            DeleteRange(caret, caret + 1, NextGroup());
            return;
        }

        int start = BlockStart(block);
        ReadOnlySpan<char> text = _text.AsSpan(start, end - start);
        int to = start + (word ? TextEditor.WordRight(text, caret - start) : TextEditor.NextStop(text, caret - start));
        DeleteSimple(caret, to, Coalesce.Forward);
    }

    // Backspace removes the previous cluster, except that a trailing combining mark goes on its own (as TextEditor).
    private static int BackspaceStop(ReadOnlySpan<char> text, int index)
    {
        int stop = TextEditor.PreviousStop(text, index);
        if (index - stop < 2)
        {
            return stop;
        }

        int last = char.IsLowSurrogate(text[index - 1]) && char.IsHighSurrogate(text[index - 2])
            ? index - 2
            : index - 1;
        int codePoint = index - last == 2 ? char.ConvertToUtf32(text[last], text[last + 1]) : text[last];
        bool mark = CharUnicodeInfo.GetUnicodeCategory(codePoint) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        bool emojiPart = codePoint is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or 0x20E3;
        return mark && !emojiPart ? last : stop;
    }

    /// <summary>Replaces the document with plain text: one paragraph per line.</summary>
    public void SetText(ReadOnlySpan<char> text)
    {
        _length = 0;
        EnsureCapacity(text.Length + 1);
        for (int i = 0; i < text.Length; i++)
        {
            char character = text[i];
            if (character == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }

                character = '\n';
            }

            if (character == '\0')
            {
                continue;
            }

            _text[_length] = character;
            _attr[_length++] = character == '\n' ? NewTerminator(RichBlockKind.Paragraph, 0) : 0;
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
        uint attr = TypingAttr();
        EnsureScratch(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            _scratchChars[i] = text[i];
            _scratchAttrs[i] = attr;
        }

        _scratchLength = text.Length;
        int start = SelectionStart;
        Replace(start, SelectionEnd - start, group, Coalesce.None, caretAfter: start + text.Length);
    }

    private void SetBlocksGrouped(int block, RichBlockKind kind, int level, int group)
    {
        int end = _blockEnd[block];
        int caret = Caret, anchor = Anchor;
        EnsureScratch(1);
        _scratchChars[0] = BlockSeparator;
        _scratchAttrs[0] = WithBlock(_attr[end], kind, level);
        _scratchLength = 1;
        Replace(end, 1, group, Coalesce.None, caretAfter: -1);
        Select(anchor, caret);
    }

    // Deletes [start, end) inside one block, coalescing runs of Backspace or Delete.
    private void DeleteSimple(int start, int end, Coalesce kind)
    {
        if (end <= start)
        {
            return;
        }

        _scratchLength = 0;
        Replace(start, end - start, CanCoalesce(kind, start, end - start) ? _group : NextGroup(), kind,
            caretAfter: start);
    }

    // Deletes [start, end), which may cross blocks: what is left of the last block joins the first, which keeps its
    // kind (its '\n' takes the place of the last one's).
    private void DeleteRange(int start, int end, int group)
    {
        if (end <= start)
        {
            return;
        }

        int first = _text.AsSpan(start, end - start).IndexOf(BlockSeparator);
        if (first < 0)
        {
            _scratchLength = 0;
            Replace(start, end - start, group, Coalesce.None, caretAfter: start);
            return;
        }

        uint keep = _attr[start + first];
        int terminator = _blockEnd[BlockOf(end)];
        int rest = terminator - end;
        EnsureScratch(rest + 1);
        Array.Copy(_text, end, _scratchChars, 0, rest);
        Array.Copy(_attr, end, _scratchAttrs, 0, rest);
        _scratchChars[rest] = BlockSeparator;
        _scratchAttrs[rest] = keep;
        _scratchLength = rest + 1;
        Replace(start, terminator + 1 - start, group, Coalesce.None, caretAfter: start);
    }

    // Puts the scratch text over the selection: an insert spanning blocks, as for a paste.
    private void ReplaceSelectionWithScratch(Coalesce kind)
    {
        int selectionStart = SelectionStart, selectionEnd = SelectionEnd;
        int group = kind == Coalesce.Typing && CanCoalesceTyping(selectionStart, selectionEnd) ? _group : NextGroup();
        if (selectionEnd > selectionStart
            && _text.AsSpan(selectionStart, selectionEnd - selectionStart).Contains(BlockSeparator))
        {
            // Deleting across blocks first keeps the first block's kind; then the text goes in.
            CopyScratchAside();
            DeleteRange(selectionStart, selectionEnd, group);
            RestoreScratch();
            selectionEnd = selectionStart;
            kind = Coalesce.None;
        }

        int length = _scratchLength;
        Replace(selectionStart, selectionEnd - selectionStart, group, kind, caretAfter: selectionStart + length);
    }

    private bool CanCoalesceTyping(int start, int end)
    {
        if (_coalesce != Coalesce.Typing || end != start || _undoCount == 0)
        {
            return false;
        }

        ref Edit top = ref _undo[_undoCount - 1];
        if (top.Pos + top.Other != start)
        {
            return false;
        }
        // A new word starts a new step: typing a non-space after a space.
        return !(_scratchLength > 0
            && !char.IsWhiteSpace(_scratchChars[0])
            && start > 0
            && char.IsWhiteSpace(_text[start - 1]));
    }

    // Formatting rewrite: copy [start, end) to scratch, change attributes there, write it back as one step.
    private void BeginRewrite(int start, int end)
    {
        EnsureScratch(end - start);
        Array.Copy(_text, start, _scratchChars, 0, end - start);
        Array.Copy(_attr, start, _scratchAttrs, 0, end - start);
        _scratchLength = end - start;
    }

    private void EndRewrite(int start, int end, bool keepSelection)
    {
        if (_attr.AsSpan(start, end - start).SequenceEqual(_scratchAttrs.AsSpan(0, end - start)))
        {
            return;
        }

        int anchor = Anchor, caret = Caret;
        Replace(start, end - start, NextGroup(), Coalesce.None, caretAfter: -1);
        if (keepSelection)
        {
            Select(anchor, caret);
        }
        else
        {
            MoveTo(caret);
        }

        Version++;
    }

    // Scratch: the text and attributes an edit puts in.
    private char[] _scratchChars = new char[64];
    private uint[] _scratchAttrs = new uint[64];
    private int _scratchLength;
    private char[] _asideChars = new char[64];
    private uint[] _asideAttrs = new uint[64];
    private int _asideLength;

    private void EnsureScratch(int length)
    {
        if (_scratchChars.Length >= length)
        {
            return;
        }

        int size = Math.Max(length, _scratchChars.Length * 2);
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

    private void EnsureCapacity(int length)
    {
        if (_text.Length >= length)
        {
            return;
        }

        int size = Math.Max(length, _text.Length * 2);
        Array.Resize(ref _text, size);
        Array.Resize(ref _attr, size);
    }

    private void RebuildBlocks()
    {
        _blockCount = 0;
        for (int i = 0; i < _length; i++)
        {
            if (_text[i] != BlockSeparator)
            {
                continue;
            }

            if (_blockCount == _blockEnd.Length)
            {
                Array.Resize(ref _blockEnd, _blockCount * 2);
            }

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
        bool structural = _text.AsSpan(pos, remove).Contains(BlockSeparator)
            || chars.AsSpan(offset, insert).Contains(BlockSeparator);
        EnsureCapacity(_length - remove + insert);
        int tail = _length - (pos + remove);
        Array.Copy(_text, pos + remove, _text, pos + insert, tail);
        Array.Copy(_attr, pos + remove, _attr, pos + insert, tail);
        Array.Copy(chars, offset, _text, pos, insert);
        Array.Copy(attrs, offset, _attr, pos, insert);
        _length += insert - remove;
        if (structural)
        {
            RebuildBlocks();
        }
        else
        {
            int delta = insert - remove;
            if (delta != 0)
            {
                for (int block = BlockOf(pos); block < _blockCount; block++)
                {
                    _blockEnd[block] += delta;
                }
            }
        }
    }
}
