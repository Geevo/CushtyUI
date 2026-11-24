namespace GpuCs.Text;

public sealed partial class RichTextState
{
    // Reads Markdown into the state's buffers (which the caller has emptied): a line at a time into blocks,
    // then each block's text through CommonMark's inline rules.
    private sealed class MarkdownReader(RichTextState s)
    {
        private readonly RichTextState _s = s;
        private readonly System.Text.StringBuilder _raw = new(); // the open block's text, lines joined by '\n'
        private readonly List<int> _items = new(); // the content column of each open list item, outermost first
        private RichBlockKind _kind;
        private int _level;
        private bool _open; // a block is open
        private bool _blank; // the line before was blank
        private char _fence; // the open fence's character, '\0' for none
        private int _fenceLength, _fenceIndent;
        private bool _indented; // the open code block is indented, not fenced
        private int _pendingBlanks; // blank lines inside an indented code block, not yet known to be in it

        public void Read(ReadOnlySpan<char> md)
        {
            int i = 0;
            while (i <= md.Length)
            {
                int nl = md[i..].IndexOfAny('\n', '\r');
                int end = nl < 0 ? md.Length : i + nl;
                Line(md[i..end]);
                if (nl < 0) break;
                i = end + (md[end] == '\r' && end + 1 < md.Length && md[end + 1] == '\n' ? 2 : 1);
            }
            Flush();
        }

        // Columns of leading space, a tab going on to the next multiple of 4, and where the text after it starts.
        private static int Indent(ReadOnlySpan<char> line, out int at)
        {
            int col = 0;
            at = 0;
            while (at < line.Length && line[at] is ' ' or '\t')
            {
                col = line[at] == '\t' ? (col / 4 + 1) * 4 : col + 1;
                at++;
            }
            return col;
        }

        // Drops up to n columns of leading space.
        private static ReadOnlySpan<char> Unindent(ReadOnlySpan<char> line, int n)
        {
            int col = 0, at = 0;
            while (at < line.Length && col < n && line[at] is ' ' or '\t')
            {
                col = line[at] == '\t' ? (col / 4 + 1) * 4 : col + 1;
                at++;
            }
            return line[at..];
        }

        private void Line(ReadOnlySpan<char> line)
        {
            if (_fence != '\0')
            {
                FenceLine(line);
                return;
            }
            int indent = Indent(line, out int at);
            ReadOnlySpan<char> rest = line[at..];
            if (rest.IsEmpty)
            {
                if (_indented) { _pendingBlanks++; return; }
                Flush();
                _blank = true;
                return;
            }
            if (_indented)
            {
                if (indent >= 4)
                {
                    for (; _pendingBlanks > 0; _pendingBlanks--) _raw.Append('\n');
                    _raw.Append('\n').Append(Unindent(line, 4));
                    return;
                }
                Flush();
            }
            bool blankBefore = _blank;
            _blank = false;
            // The deepest open item the line reaches into, and how far past where its text starts the line is.
            int inside = 0;
            bool inItem = false;
            for (int k = _items.Count - 1; k >= 0; k--)
                if (indent >= _items[k]) { inside = _items[k]; inItem = true; break; }
            int relative = indent - inside;

            // An indented code block: four columns in, not continuing a paragraph.
            if (relative >= 4 && !(_open && !blankBefore))
            {
                Flush();
                if (!inItem) _items.Clear();
                StartCode(indented: true);
                _raw.Append(Unindent(line, (inItem ? inside : 0) + 4));
                return;
            }
            if (relative < 4)
            {
                // A fence.
                if (rest.Length >= 3 && rest[0] is '`' or '~')
                {
                    char f = rest[0];
                    int n = 0;
                    while (n < rest.Length && rest[n] == f) n++;
                    if (n >= 3 && (f == '~' || !rest[n..].Contains('`')))
                    {
                        Flush();
                        if (!inItem) _items.Clear();
                        StartCode(indented: false);
                        _fence = f;
                        _fenceLength = n;
                        _fenceIndent = indent;
                        return;
                    }
                }
                // A quote.
                if (rest[0] == '>')
                {
                    if (!inItem) _items.Clear();
                    ReadOnlySpan<char> q = rest;
                    while (!q.IsEmpty && q[0] == '>')
                    {
                        q = q[1..];
                        if (!q.IsEmpty && q[0] is ' ' or '\t') q = q[1..];
                        q = q.TrimStart();
                    }
                    if (q.IsEmpty) { Flush(); return; } // ">" alone ends the quote's paragraph
                    if (_open && _kind == RichBlockKind.Quote) _raw.Append('\n');
                    else { Flush(); Start(RichBlockKind.Quote, 0); }
                    Append(q);
                    return;
                }
                // A setext heading's underline: the paragraph above is a heading.
                if (_open && !blankBefore && _kind == RichBlockKind.Paragraph && _items.Count == 0 && IsUnderline(rest))
                {
                    _kind = rest[0] == '=' ? RichBlockKind.Heading1 : RichBlockKind.Heading2;
                    Flush();
                    return;
                }
                // A rule.
                if (IsRule(rest))
                {
                    Flush();
                    if (!inItem) _items.Clear();
                    return;
                }
                // A heading.
                int h = 0;
                while (h < rest.Length && rest[h] == '#') h++;
                if (h is >= 1 and <= 6 && (h == rest.Length || rest[h] is ' ' or '\t'))
                {
                    Flush();
                    if (!inItem) _items.Clear();
                    ReadOnlySpan<char> text = rest[h..].Trim();
                    int close = text.Length;
                    while (close > 0 && text[close - 1] == '#') close--;
                    if (close == 0 || text[close - 1] is ' ' or '\t') text = text[..close].TrimEnd();
                    Start(RichBlock.Heading(h), 0);
                    Append(text);
                    Flush();
                    return;
                }
                // A list item.
                if (ListMarker(rest, out RichBlockKind kind, out int marker, out bool one))
                {
                    ReadOnlySpan<char> text = rest[marker..];
                    int gap = Indent(text, out int textAt);
                    bool empty = textAt == text.Length;
                    // An item breaks into a paragraph only if it has text, and a numbered one only from 1.
                    bool interrupts = !(_open && !blankBefore && _kind == RichBlockKind.Paragraph) || (!empty && (kind == RichBlockKind.Bullet || one));
                    if (interrupts)
                    {
                        Flush();
                        while (_items.Count > 0 && indent < _items[^1]) _items.RemoveAt(_items.Count - 1);
                        int content = indent + marker + (empty || gap > 4 ? 1 : gap);
                        Start(kind, Math.Min(_items.Count, MaxLevel));
                        _items.Add(content);
                        Append(empty ? default : gap > 4 ? Unindent(text, 1) : text[textAt..]);
                        return;
                    }
                }
            }
            // Text: it carries on the open block, unless a blank line came before.
            if (_open && !blankBefore && _kind != RichBlockKind.Code)
            {
                _raw.Append('\n');
                Append(rest);
                return;
            }
            Flush();
            if (!inItem) _items.Clear(); // a paragraph in an item (after a blank line) is a paragraph, and the list goes on
            Start(RichBlockKind.Paragraph, 0);
            Append(rest);
        }

        private void FenceLine(ReadOnlySpan<char> line)
        {
            int indent = Indent(line, out int at);
            ReadOnlySpan<char> rest = line[at..];
            if (indent < _fenceIndent + 4 && rest.Length >= _fenceLength && rest[0] == _fence)
            {
                int n = 0;
                while (n < rest.Length && rest[n] == _fence) n++;
                if (n >= _fenceLength && rest[n..].IsWhiteSpace())
                {
                    Flush();
                    return;
                }
            }
            if (_open && _rawLines > 0) _raw.Append('\n');
            _raw.Append(Unindent(line, _fenceIndent));
            _rawLines++;
        }

        private int _rawLines; // lines in the open fenced block

        private static bool IsUnderline(ReadOnlySpan<char> rest)
        {
            rest = rest.TrimEnd();
            char c = rest[0];
            if (c is not ('=' or '-')) return false;
            foreach (char x in rest) if (x != c) return false;
            return true;
        }

        private static bool IsRule(ReadOnlySpan<char> rest)
        {
            char c = rest[0];
            if (c is not ('-' or '*' or '_')) return false;
            int n = 0;
            foreach (char x in rest)
            {
                if (x == c) n++;
                else if (x is not (' ' or '\t')) return false;
            }
            return n >= 3;
        }

        // "-", "*" or "+", or 1 to 9 digits and "." or ")", then a space, a tab or the line's end.
        private static bool ListMarker(ReadOnlySpan<char> rest, out RichBlockKind kind, out int length, out bool one)
        {
            kind = RichBlockKind.Bullet;
            one = false;
            length = 0;
            if (rest[0] is '-' or '*' or '+') length = 1;
            else
            {
                int d = 0;
                while (d < rest.Length && d < 10 && char.IsAsciiDigit(rest[d])) d++;
                if (d is 0 or > 9 || d >= rest.Length || rest[d] is not ('.' or ')')) return false;
                kind = RichBlockKind.Numbered;
                one = int.Parse(rest[..d], System.Globalization.CultureInfo.InvariantCulture) == 1;
                length = d + 1;
            }
            return length == rest.Length || rest[length] is ' ' or '\t';
        }

        private void StartCode(bool indented)
        {
            Start(RichBlockKind.Code, 0);
            _indented = indented;
            _pendingBlanks = 0;
            _rawLines = 0;
        }

        private void Start(RichBlockKind kind, int level)
        {
            _open = true;
            _kind = kind;
            _level = level;
            _raw.Clear();
        }

        private void Append(ReadOnlySpan<char> text) => _raw.Append(text);

        // Ends the open block: its text read for inlines (a code block's kept as it is) and its terminator.
        private void Flush()
        {
            if (!_open) return;
            _open = false;
            if (_kind == RichBlockKind.Code)
            {
                for (int i = 0; i < _raw.Length; i++) _s.AppendRaw(_raw[i] == '\n' ? LineBreak : _raw[i], 0);
                _fence = '\0';
                _indented = false;
                _pendingBlanks = 0;
            }
            else
            {
                string text = _raw.ToString().TrimEnd();
                new MarkdownInline(_s, 0).Read(text);
            }
            _s.AppendRaw(BlockSeparator, _s.NewTerminator(_kind, _level));
            _raw.Clear();
        }
    }

    // One block's text through CommonMark's inline rules: escapes, code spans, emphasis by its delimiter runs,
    // links and bare addresses, a few HTML tags for marks, entities and line breaks.
    private sealed class MarkdownInline(RichTextState s, uint marks)
    {
        private struct Delimiter
        {
            public int Pos, Length, Original;
            public char Char;
            public bool CanOpen, CanClose;
        }

        private struct Bracket
        {
            public int Pos, Delimiters;
            public bool Active, Image;
        }

        private readonly RichTextState _s = s;
        private readonly uint _marks = marks;
        private readonly List<char> _chars = new();
        private readonly List<uint> _attrs = new();
        private readonly List<bool> _dead = new();
        private readonly List<Delimiter> _delims = new();
        private readonly List<Bracket> _brackets = new();
        private int _u, _b, _i, _st, _code; // HTML tags open

        // What keeps a block's reading in proportion to its length, each once a walk over the rest of the line per
        // character, found by fuzzing: the delimiters still open, as a stack; the marks of emphasis and links, as
        // spans added up once the block is read rather than written over their text each time one closes; each
        // run of backticks by its length; where the last search for '>' ended; and the bare addresses tried in one
        // run of text with no space.
        private readonly List<int> _openers = new();
        private readonly List<(int From, int To, uint Mark)> _markSpans = new();
        private readonly List<(int From, int To, uint Link)> _linkSpans = new();
        private Dictionary<int, Queue<int>>? _ticks;
        private int _gtFrom = -1, _gt = -1;
        private int _bareRunEnd = -1, _bareTries;

        public void Read(string t)
        {
            int i = 0;
            while (i < t.Length)
            {
                char c = t[i];
                switch (c)
                {
                    case '\\':
                        if (i + 1 < t.Length && t[i + 1] == '\n') { Break(); i += 2; continue; }
                        if (i + 1 < t.Length && IsAsciiPunctuation(t[i + 1])) { Emit(t[i + 1]); i += 2; continue; }
                        Emit('\\');
                        i++;
                        continue;
                    case '`':
                        i = CodeSpan(t, i);
                        continue;
                    case '*' or '_' or '~':
                        i = Run(t, i);
                        continue;
                    case '[':
                        _brackets.Add(new Bracket { Pos = _chars.Count, Delimiters = _delims.Count, Active = true });
                        Emit('[');
                        i++;
                        continue;
                    case '!' when i + 1 < t.Length && t[i + 1] == '[':
                        // An image: its text, linked to it.
                        Emit('!');
                        _brackets.Add(new Bracket { Pos = _chars.Count, Delimiters = _delims.Count, Active = true, Image = true });
                        Emit('[');
                        i += 2;
                        continue;
                    case ']':
                        i = CloseBracket(t, i);
                        continue;
                    case '<':
                        i = Angle(t, i);
                        continue;
                    case '&':
                    {
                        string? e = HtmlReader.Entity(t.AsSpan(i), out int n);
                        if (e == null) { Emit('&'); i++; continue; }
                        // "&#10;" is a character, not the end of a block: a newline among the text's own would
                        // split the block it's in, and the marks running over it, from what the reader knows.
                        foreach (char x in e) Emit(char.IsControl(x) ? ' ' : x);
                        i += n;
                        continue;
                    }
                    case '\n':
                    {
                        // Two spaces before a newline break the line; otherwise it reads as a space.
                        int spaces = 0;
                        while (_chars.Count > 0 && _chars[^1] == ' ' && !_dead[^1]) { spaces++; Pop(); }
                        if (spaces >= 2) Break();
                        else Emit(' ');
                        i++;
                        while (i < t.Length && t[i] is ' ' or '\t') i++;
                        continue;
                    }
                    case 'h' or 'w' or 'H' or 'W':
                        if (Bare(t, i, out int after)) { i = after; continue; }
                        Emit(c);
                        i++;
                        continue;
                    default:
                        Emit(c == '\t' ? ' ' : c == ' ' ? ' ' : c);
                        i++;
                        continue;
                }
            }
            Emphasis(0);
            ApplySpans();
            for (int k = 0; k < _chars.Count; k++)
                if (!_dead[k]) _s.AppendRaw(_chars[k], _attrs[k]);
        }

        // Emphasis by how many of its spans each character is in, counted at the spans' ends; then the links, the
        // spans left being apart, an outer link having taken the place of those inside it.
        private void ApplySpans()
        {
            if (_markSpans.Count > 0)
            {
                int stride = _chars.Count + 1;
                var ends = new int[3 * stride];
                foreach ((int from, int to, uint mark) in _markSpans)
                {
                    int slot = mark switch
                    {
                        (uint)RichMark.Bold => 0,
                        (uint)RichMark.Italic => 1,
                        _ => 2,
                    };
                    ends[slot * stride + from]++;
                    ends[slot * stride + to]--;
                }
                int bold = 0, italic = 0, struck = 0;
                for (int k = 0; k < _chars.Count; k++)
                {
                    bold += ends[k];
                    italic += ends[stride + k];
                    struck += ends[2 * stride + k];
                    if (bold > 0) _attrs[k] |= (uint)RichMark.Bold;
                    if (italic > 0) _attrs[k] |= (uint)RichMark.Italic;
                    if (struck > 0) _attrs[k] |= (uint)RichMark.Strikethrough;
                }
            }
            foreach ((int from, int to, uint link) in _linkSpans)
            {
                for (int k = from; k < to; k++)
                    _attrs[k] = (_attrs[k] & MarkBits) | link;
            }
        }

        private uint Marks()
        {
            uint m = _marks;
            if (_u > 0) m |= (uint)RichMark.Underline;
            if (_b > 0) m |= (uint)RichMark.Bold;
            if (_i > 0) m |= (uint)RichMark.Italic;
            if (_st > 0) m |= (uint)RichMark.Strikethrough;
            if (_code > 0) m |= (uint)RichMark.Code;
            return m;
        }

        private void Emit(char c, uint extra = 0)
        {
            _chars.Add(c);
            _attrs.Add(Marks() | extra);
            _dead.Add(false);
        }

        private void Pop()
        {
            _chars.RemoveAt(_chars.Count - 1);
            _attrs.RemoveAt(_attrs.Count - 1);
            _dead.RemoveAt(_dead.Count - 1);
            // A link's text ending in spaces before a newline loses them, and its span with them.
            if (_linkSpans.Count > 0 && _linkSpans[^1].To > _chars.Count)
            {
                (int from, _, uint link) = _linkSpans[^1];
                _linkSpans[^1] = (from, _chars.Count, link);
            }
        }

        private void Break() => Emit(LineBreak);

        // A run of n backticks up to the next run of exactly n: code, its newlines spaces, one space trimmed from
        // both ends when both have one. With no closing run the backticks are text.
        private int CodeSpan(string t, int i)
        {
            int n = 0;
            while (i + n < t.Length && t[i + n] == '`') n++;
            int from = i + n;
            int j = NextTicks(t, from, n);
            if (j >= 0)
            {
                ReadOnlySpan<char> code = t.AsSpan(from, j - from);
                bool allSpace = true;
                foreach (char x in code) if (x is not (' ' or '\n')) { allSpace = false; break; }
                if (!allSpace && code.Length >= 2 && code[0] is ' ' or '\n' && code[^1] is ' ' or '\n') code = code[1..^1];
                foreach (char x in code) Emit(x == '\n' ? ' ' : x, (uint)RichMark.Code);
                return j + n;
            }
            for (int k = 0; k < n; k++) Emit('`');
            return from;
        }

        // Where the next run of exactly n backticks starts at or after from, or -1. The runs are found on the first
        // call, and as the reading only goes forward, those passed are dropped.
        private int NextTicks(string t, int from, int n)
        {
            if (_ticks == null)
            {
                _ticks = new Dictionary<int, Queue<int>>();
                int at = t.IndexOf('`');
                while (at >= 0)
                {
                    int length = 0;
                    while (at + length < t.Length && t[at + length] == '`') length++;
                    if (!_ticks.TryGetValue(length, out Queue<int>? runs))
                    {
                        runs = new Queue<int>();
                        _ticks[length] = runs;
                    }
                    runs.Enqueue(at);
                    at = t.IndexOf('`', at + length);
                }
            }
            if (!_ticks.TryGetValue(n, out Queue<int>? same)) return -1;
            while (same.Count > 0 && same.Peek() < from) same.Dequeue();
            return same.Count > 0 ? same.Peek() : -1;
        }

        // A run of '*', '_' or '~': text for now, and a delimiter that may open or close emphasis.
        private int Run(string t, int i)
        {
            char c = t[i];
            int n = 0;
            while (i + n < t.Length && t[i + n] == c) n++;
            char before = i > 0 ? t[i - 1] : '\n', after = i + n < t.Length ? t[i + n] : '\n';
            bool ws0 = char.IsWhiteSpace(before), ws1 = char.IsWhiteSpace(after);
            bool p0 = IsPunct(before), p1 = IsPunct(after);
            bool left = !ws1 && (!p1 || ws0 || p0);
            bool right = !ws0 && (!p0 || ws1 || p1);
            bool open = left, close = right;
            if (c == '_')
            {
                open = left && (!right || p0);
                close = right && (!left || p1);
            }
            if (c == '~' && n > 2) open = close = false;
            int pos = _chars.Count;
            for (int k = 0; k < n; k++) Emit(c);
            if (open || close) _delims.Add(new Delimiter { Pos = pos, Length = n, Original = n, Char = c, CanOpen = open, CanClose = close });
            return i + n;
        }

        // What a backslash escapes: ASCII's punctuation and symbols.
        private static bool IsAsciiPunctuation(char c) => c is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

        private static bool IsPunct(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

        // CommonMark's emphasis: each closer, from the first, matched with the nearest opener it may close. The
        // openers still open are a stack, everything between a closer and its opener being spent; and a closer
        // that finds no opener leaves a floor that closers of its kind don't search below again, as nothing below
        // it can become one they may close (cmark's openers_bottom).
        private void Emphasis(int bottom)
        {
            _openers.Clear();
            Span<int> floors = stackalloc int[FloorKinds];
            floors.Fill(bottom);
            for (int c = bottom; c < _delims.Count; c++)
            {
                Delimiter closer = _delims[c];
                while (closer.CanClose && closer.Length > 0)
                {
                    int kind = FloorKind(closer);
                    int found = -1;
                    for (int top = _openers.Count - 1; top >= 0 && _openers[top] >= floors[kind]; top--)
                    {
                        if (Closes(_delims[_openers[top]], closer))
                        {
                            found = top;
                            break;
                        }
                    }
                    if (found < 0)
                    {
                        floors[kind] = c;
                        if (!closer.CanOpen) closer.Length = 0;
                        break;
                    }
                    int at = _openers[found];
                    Delimiter op = _delims[at];
                    int use = closer.Char == '~' ? closer.Length : op.Length >= 2 && closer.Length >= 2 ? 2 : 1;
                    RichMark mark = closer.Char switch
                    {
                        '~' => RichMark.Strikethrough,
                        _ => use == 2 ? RichMark.Bold : RichMark.Italic,
                    };
                    int from = op.Pos + op.Length, to = closer.Pos;
                    if (from < to) _markSpans.Add((from, to, (uint)mark));
                    for (int k = from - use; k < from; k++) _dead[k] = true;
                    for (int k = to; k < to + use; k++) _dead[k] = true;
                    // The openers between are spent, unmatched.
                    _openers.RemoveRange(found + 1, _openers.Count - found - 1);
                    op.Length -= use;
                    _delims[at] = op;
                    if (op.Length == 0) _openers.RemoveAt(found);
                    closer.Length -= use;
                    closer.Pos += use;
                }
                _delims[c] = closer;
                if (closer.CanOpen && closer.Length > 0) _openers.Add(c);
            }
            _delims.RemoveRange(bottom, _delims.Count - bottom);
        }

        // Closers that can be matched with the same openers: by character, and for '*' and '_' by whether the
        // closer can open and its run's length modulo 3, for '~' by its length (one or two).
        private const int FloorKinds = 14;

        private static int FloorKind(Delimiter closer) => closer.Char switch
        {
            '~' => 12 + closer.Length - 1,
            _ => (closer.Char == '*' ? 0 : 6) + (closer.CanOpen ? 3 : 0) + closer.Original % 3,
        };

        private static bool Closes(Delimiter opener, Delimiter closer)
        {
            if (opener.Char != closer.Char || !opener.CanOpen || opener.Length == 0) return false;
            if (closer.Char == '~') return opener.Length == closer.Length;
            // The rule of three: a run that can both open and close doesn't pair with one whose length makes a
            // multiple of three with its own, unless both are.
            bool both = opener.CanClose || closer.CanOpen;
            bool ofThree = (opener.Original + closer.Original) % 3 == 0;
            bool eachOfThree = opener.Original % 3 == 0 && closer.Original % 3 == 0;
            return !(both && ofThree && !eachOfThree);
        }

        // "]": with "(address)" after it, the text since the last "[" is a link; otherwise it is text.
        private int CloseBracket(string t, int i)
        {
            if (_brackets.Count == 0) { Emit(']'); return i + 1; }
            Bracket b = _brackets[^1];
            _brackets.RemoveAt(_brackets.Count - 1);
            if (!b.Active || !Destination(t, i + 1, out string? address, out int after))
            {
                Emit(']');
                return i + 1;
            }
            Emphasis(b.Delimiters);
            _dead[b.Pos] = true;
            if (b.Image) _dead[b.Pos - 1] = true;
            uint link = (uint)_s.InternLink(address!) << LinkShift;
            // The links inside this one (images) give way to it.
            while (_linkSpans.Count > 0 && _linkSpans[^1].From > b.Pos)
                _linkSpans.RemoveAt(_linkSpans.Count - 1);
            _linkSpans.Add((b.Pos + 1, _chars.Count, link));
            // No link in a link. The brackets still active are those opened since the last link, at the top.
            if (!b.Image)
            {
                for (int k = _brackets.Count - 1; k >= 0 && _brackets[k].Active; k--)
                {
                    Bracket outer = _brackets[k];
                    outer.Active = false;
                    _brackets[k] = outer;
                }
            }
            return after;
        }

        // "(" address, an optional title, ")".
        private static bool Destination(string t, int i, out string? address, out int after)
        {
            address = null;
            after = i;
            if (i >= t.Length || t[i] != '(') return false;
            int j = i + 1;
            while (j < t.Length && t[j] is ' ' or '\n' or '\t') j++;
            var sb = new System.Text.StringBuilder();
            if (j < t.Length && t[j] == '<')
            {
                j++;
                while (j < t.Length && t[j] != '>')
                {
                    if (t[j] is '\n' or '<') return false;
                    if (t[j] == '\\' && j + 1 < t.Length && IsAsciiPunctuation(t[j + 1])) j++;
                    sb.Append(t[j++]);
                }
                if (j >= t.Length) return false;
                j++;
            }
            else
            {
                int depth = 0;
                while (j < t.Length && !char.IsWhiteSpace(t[j]) && !char.IsControl(t[j]))
                {
                    char c = t[j];
                    if (c == '\\' && j + 1 < t.Length && IsAsciiPunctuation(t[j + 1])) { sb.Append(t[j + 1]); j += 2; continue; }
                    // Parentheses nest 32 deep, as in cmark: "[a](" over and over was a search to the line's end each.
                    if (c == '(') { if (++depth > 32) return false; }
                    else if (c == ')') { if (depth == 0) break; depth--; }
                    sb.Append(c);
                    j++;
                }
                if (depth != 0) return false;
            }
            while (j < t.Length && t[j] is ' ' or '\n' or '\t') j++;
            if (j < t.Length && t[j] is '"' or '\'' or '(')
            {
                char open = t[j];
                char close = open == '(' ? ')' : open;
                j++;
                // A title in parentheses holds no "(" of its own: '[](a (' over and over searched to the end each.
                while (j < t.Length && t[j] != close)
                {
                    if (open == '(' && t[j] == '(') return false;
                    j += t[j] == '\\' ? 2 : 1;
                }
                if (j >= t.Length) return false;
                j++;
                while (j < t.Length && t[j] is ' ' or '\n' or '\t') j++;
            }
            if (j >= t.Length || t[j] != ')') return false;
            address = HtmlDecode(sb.ToString());
            after = j + 1;
            return address.Length > 0;
        }

        private static string HtmlDecode(string s)
        {
            if (!s.Contains('&')) return s;
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '&' && HtmlReader.Entity(s.AsSpan(i), out int n) is { } e) { sb.Append(e); i += n - 1; }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // "<": an address in angle brackets, a mark's HTML tag, a comment, or text.
        private int Angle(string t, int i)
        {
            // The '>' found last is the next one for every '<' before it.
            if (_gtFrom < 0 || i + 1 < _gtFrom || _gt >= 0 && i + 1 > _gt)
            {
                _gtFrom = i + 1;
                _gt = t.IndexOf('>', i + 1);
            }
            int gt = _gt;
            if (gt < 0) { Emit('<'); return i + 1; }
            ReadOnlySpan<char> inner = t.AsSpan(i + 1, gt - i - 1);
            if (inner.StartsWith("!--"))
            {
                int end = t.IndexOf("-->", i + 4, StringComparison.Ordinal);
                return end < 0 ? t.Length : end + 3;
            }
            // No address or tag has a '<' in it; and what's left, ending at a '>' with none, is read once.
            if (inner.Contains('<')) { Emit('<'); return i + 1; }
            int colon = inner.IndexOf(':');
            if (colon > 1 && inner.IndexOfAny(' ', '<', '\n') < 0 && IsScheme(inner[..colon]))
            {
                Linked(inner.ToString(), inner);
                return gt + 1;
            }
            int at = inner.IndexOf('@');
            if (at > 0 && inner.IndexOfAny(' ', '<', '\n') < 0 && inner[(at + 1)..].Contains('.'))
            {
                Linked("mailto:" + inner.ToString(), inner);
                return gt + 1;
            }
            bool closing = inner.StartsWith("/");
            ReadOnlySpan<char> name = inner[(closing ? 1 : 0)..].TrimEnd('/').Trim();
            int space = name.IndexOf(' ');
            if (space > 0) name = name[..space];
            int by = closing ? -1 : 1;
            if (Is(name, "u") || Is(name, "ins")) _u = Math.Max(0, _u + by);
            else if (Is(name, "b") || Is(name, "strong")) _b = Math.Max(0, _b + by);
            else if (Is(name, "i") || Is(name, "em")) _i = Math.Max(0, _i + by);
            else if (Is(name, "s") || Is(name, "del") || Is(name, "strike")) _st = Math.Max(0, _st + by);
            else if (Is(name, "code") || Is(name, "kbd")) _code = Math.Max(0, _code + by);
            else if (Is(name, "br")) Break();
            else { Emit('<'); return i + 1; }
            return gt + 1;
        }

        private static bool Is(ReadOnlySpan<char> name, string tag) => name.Equals(tag, StringComparison.OrdinalIgnoreCase);

        private static bool IsScheme(ReadOnlySpan<char> s)
        {
            if (s.Length > 32 || !char.IsAsciiLetter(s[0])) return false;
            foreach (char c in s) if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '.' or '-')) return false;
            return true;
        }

        private void Linked(string address, ReadOnlySpan<char> text)
        {
            uint link = (uint)_s.InternLink(address) << LinkShift;
            foreach (char c in text) Emit(c, link);
        }

        private const int MaxBareTries = 8;

        // A bare "http://", "https://" or "www." address after a space or the text's start, as GitHub links them.
        private bool Bare(string t, int i, out int after)
        {
            after = i;
            if (i > 0 && !char.IsWhiteSpace(t[i - 1]) && t[i - 1] is not ('(' or '*' or '_' or '~')) return false;
            ReadOnlySpan<char> r = t.AsSpan(i);
            bool www = r.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
            if (!www && !r.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !r.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            // An address starts after a space, or after '(', '*', '_' or '~' in a run of text with none, and ends
            // where the run does: a few tries in one run, each reading to its end, and the rest of the run is text.
            if (i >= _bareRunEnd)
            {
                int stop = 0;
                while (stop < r.Length && !char.IsWhiteSpace(r[stop]) && r[stop] != '<') stop++;
                _bareRunEnd = i + stop;
                _bareTries = 0;
            }
            if (++_bareTries > MaxBareTries) return false;
            int end = _bareRunEnd - i;
            // Trailing punctuation is the sentence's, and so is a ")" with no "(" for it.
            int opens = r[..end].Count('('), closes = r[..end].Count(')');
            while (end > 0)
            {
                char c = r[end - 1];
                if (c is '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"') { end--; continue; }
                if (c == ')' && opens < closes)
                {
                    end--;
                    closes--;
                    continue;
                }
                break;
            }
            int scheme = www ? 4 : r.IndexOf("//") + 2;
            if (end <= scheme || !r[scheme..end].Contains('.') && !www) return false;
            ReadOnlySpan<char> text = r[..end];
            Linked(www ? "http://" + text.ToString() : text.ToString(), text);
            after = i + end;
            return true;
        }
    }
}
