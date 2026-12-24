namespace CushtyUI.Text;

public sealed partial class RichTextState
{
    // Reads Markdown into the state's buffers (which the caller has emptied): a line at a time into blocks,
    // then each block's text through CommonMark's inline rules.
    // references: those of the larger document this is a part of, which its own add to.
    private sealed class MarkdownReader(RichTextState document, Dictionary<string, string>? references = null)
    {
        private readonly RichTextState _document = document;
        private readonly System.Text.StringBuilder _raw = new(); // the open block's text, lines joined by '\n'
        private readonly List<int> _items = []; // the content column of each open list item, outermost first
        private RichBlockKind _kind;
        private int _level;
        private bool _open; // a block is open
        private bool _blank; // the line before was blank
        private char _fence; // the open fence's character, '\0' for none
        private int _fenceLength, _fenceIndent;
        private bool _indented; // the open code block is indented, not fenced
        private int _pendingBlanks; // blank lines inside an indented code block, not yet known to be in it

        // a reference definition's label, normalised: its address
        private Dictionary<string, string>? _references = references;
        private HashSet<int>? _definitionLines; // the lines that are definitions, read and not shown

        // Reads lines for where their blocks go, writing nothing: FindChunkStarts.
        public bool Dry { get; init; }

        // No block is open and the line before was blank: a line in the first column starts afresh here.
        private bool Fresh => !_open && _fence == '\0' && !_indented && _blank;

        // Where a chunk of this Markdown may start and be read on its own, reading as it reads here: a line in the
        // first column, after a blank line closed every block, that opens no list item (whose count and spacing go
        // on from the items before it), no quote (one box with the quote before it) and no fence.
        public static void FindChunkStarts(ReadOnlySpan<char> markdown, List<int> starts)
        {
            var reader = new MarkdownReader(new RichTextState(16)) { Dry = true };
            if (markdown.Contains("]:", StringComparison.Ordinal))
            {
                reader.FindDefinitions(markdown);
            }

            int position = 0;
            for (int lineIndex = 0; position <= markdown.Length; lineIndex++)
            {
                int newline = markdown[position..].IndexOfAny('\n', '\r');
                int end = newline < 0 ? markdown.Length : position + newline;
                ReadOnlySpan<char> line = markdown[position..end];
                if (lineIndex > 0 && reader.Fresh && StartsChunk(line))
                {
                    starts.Add(position);
                }

                if (reader._definitionLines != null && reader._definitionLines.Contains(lineIndex))
                {
                    reader.Flush();
                }
                else
                {
                    reader.Line(line);
                }

                if (newline < 0)
                {
                    break;
                }

                position = end
                    + (markdown[end] == '\r' && end + 1 < markdown.Length && markdown[end + 1] == '\n' ? 2 : 1);
            }
        }

        private static bool StartsChunk(ReadOnlySpan<char> line) =>
            !line.IsEmpty
            && line[0] is not (' ' or '\t' or '>' or '`' or '~')
            && !ListMarker(line, out _, out _, out _);

        public void Read(ReadOnlySpan<char> markdown)
        {
            if (markdown.Contains("]:", StringComparison.Ordinal))
            {
                FindDefinitions(markdown);
            }

            int position = 0;
            for (int lineIndex = 0; position <= markdown.Length; lineIndex++)
            {
                int newline = markdown[position..].IndexOfAny('\n', '\r');
                int end = newline < 0 ? markdown.Length : position + newline;
                if (_definitionLines != null && _definitionLines.Contains(lineIndex))
                {
                    Flush();
                }
                else
                {
                    Line(markdown[position..end]);
                }

                if (newline < 0)
                {
                    break;
                }

                position = end
                    + (markdown[end] == '\r' && end + 1 < markdown.Length && markdown[end + 1] == '\n' ? 2 : 1);
            }

            Flush();
        }

        // The reference definitions, [label]: address "title", each on a line of its own outside code, after a blank
        // line, a heading, a code block or another definition, as one can't go on a paragraph; the first holds.
        public Dictionary<string, string>? FindDefinitions(ReadOnlySpan<char> markdown)
        {
            int position = 0;
            bool canStart = true;
            char fence = '\0';
            for (int lineIndex = 0; position <= markdown.Length; lineIndex++)
            {
                int newline = markdown[position..].IndexOfAny('\n', '\r');
                int end = newline < 0 ? markdown.Length : position + newline;
                ReadOnlySpan<char> line = markdown[position..end];
                int indent = Indent(line, out int at);
                ReadOnlySpan<char> rest = line[at..];
                if (indent < 4 && (rest.StartsWith("```") || rest.StartsWith("~~~")))
                {
                    fence = fence == '\0' ? rest[0] : (rest[0] == fence ? '\0' : fence);
                    // A closing fence ends its block, so a definition can follow it at once.
                    canStart = fence == '\0';
                }
                else if (fence == '\0'
                    && canStart
                    && indent < 4
                    && Definition(rest, out string? label, out string? address))
                {
                    (_definitionLines ??= []).Add(lineIndex);
                    (_references ??= new Dictionary<string, string>(StringComparer.Ordinal)).TryAdd(label!, address!);
                }
                else
                {
                    // An indented line where a block could start is code, which a definition can follow too.
                    bool indentedCode = indent >= 4 && canStart;
                    canStart = fence == '\0' && (rest.IsEmpty || rest[0] == '#' || indentedCode);
                }

                if (newline < 0)
                {
                    break;
                }

                position = end
                    + (markdown[end] == '\r' && end + 1 < markdown.Length && markdown[end + 1] == '\n' ? 2 : 1);
            }

            return _references;
        }

        // [label]: address, or <address>, with an optional title after it, and nothing else on the line.
        private static bool Definition(ReadOnlySpan<char> line, out string? label, out string? address)
        {
            label = address = null;
            int close = line.IndexOf("]:", StringComparison.Ordinal);
            if (line.IsEmpty || line[0] != '[' || close < 2 || line[1..close].ContainsAny('[', ']'))
            {
                return false;
            }

            label = Label(line[1..close]);
            ReadOnlySpan<char> rest = line[(close + 2)..].Trim();
            ReadOnlySpan<char> destination;
            ReadOnlySpan<char> after;
            if (rest.StartsWith("<"))
            {
                int end = rest.IndexOf('>');
                if (end < 0)
                {
                    return false;
                }

                destination = rest[1..end];
                after = rest[(end + 1)..].Trim();
            }
            else
            {
                int end = rest.IndexOfAny(' ', '\t');
                destination = end < 0 ? rest : rest[..end];
                after = end < 0 ? [] : rest[end..].Trim();
            }

            char titleClose = !after.IsEmpty && after[0] == '(' ? ')' : '"';
            if (!after.IsEmpty && after[0] == '\'')
            {
                titleClose = '\'';
            }

            bool titled = after.IsEmpty
                || (after.Length >= 2 && after[0] is '"' or '\'' or '(' && after[^1] == titleClose);
            if (destination.IsEmpty || label.Length == 0 || !titled)
            {
                return false;
            }

            address = MarkdownInline.HtmlDecode(destination.ToString());
            return true;
        }

        // A label as references match it: trimmed, its spaces one, case folded.
        internal static string Label(ReadOnlySpan<char> label)
        {
            var normal = new System.Text.StringBuilder(label.Length);
            bool space = false;
            foreach (char character in label.Trim())
            {
                if (char.IsWhiteSpace(character))
                {
                    space = true;
                    continue;
                }

                if (space)
                {
                    normal.Append(' ');
                    space = false;
                }

                normal.Append(char.ToUpperInvariant(char.ToLowerInvariant(character)));
            }

            return normal.ToString();
        }

        // Columns of leading space, a tab going on to the next multiple of 4, and where the text after it starts.
        private static int Indent(ReadOnlySpan<char> line, out int at)
        {
            int column = 0;
            at = 0;
            while (at < line.Length && line[at] is ' ' or '\t')
            {
                column = line[at] == '\t' ? (column / 4 + 1) * 4 : column + 1;
                at++;
            }

            return column;
        }

        // Drops up to n columns of leading space.
        private static ReadOnlySpan<char> Unindent(ReadOnlySpan<char> line, int columns)
        {
            int column = 0, at = 0;
            while (at < line.Length && column < columns && line[at] is ' ' or '\t')
            {
                column = line[at] == '\t' ? (column / 4 + 1) * 4 : column + 1;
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
                BlankLine();
                return;
            }

            if (_indented)
            {
                if (indent >= 4)
                {
                    CodeLine(line);
                    return;
                }

                Flush();
            }

            bool blankBefore = _blank;
            _blank = false;
            int inside = InnermostItem(indent, out bool inItem);
            int relative = indent - inside;

            // An indented code block: four columns in, not continuing a paragraph.
            if (relative >= 4 && !(_open && !blankBefore))
            {
                Flush();
                EndListsUnless(inItem);
                StartCode(indented: true);
                _raw.Append(Unindent(line, (inItem ? inside : 0) + 4));
                return;
            }

            bool block = relative < 4
                && (TryFence(rest, indent, inItem)
                    || TryQuote(rest, inItem)
                    || TrySetextUnderline(rest, blankBefore)
                    || TryRule(rest, inItem)
                    || TryHeading(rest, inItem)
                    || TryListItem(rest, indent, blankBefore));
            if (block)
            {
                return;
            }

            // Text: it carries on the open block, unless a blank line came before.
            if (_open && !blankBefore && _kind != RichBlockKind.Code)
            {
                _raw.Append('\n');
                Append(rest);
                return;
            }

            Flush();
            // A paragraph in an item (after a blank line) is a paragraph, and the list goes on.
            EndListsUnless(inItem);
            Start(RichBlockKind.Paragraph, 0);
            Append(rest);
        }

        // A blank line ends the block, but within indented code it is held: code that follows keeps it, code that
        // doesn't leaves it out.
        private void BlankLine()
        {
            if (_indented)
            {
                _pendingBlanks++;
                return;
            }

            Flush();
            _blank = true;
        }

        // A line of indented code, after the blank lines held before it.
        private void CodeLine(ReadOnlySpan<char> line)
        {
            for (; _pendingBlanks > 0; _pendingBlanks--)
            {
                _raw.Append('\n');
            }

            _raw.Append('\n').Append(Unindent(line, 4));
        }

        // The column where the text of the deepest open item the line reaches into starts, 0 for none.
        private int InnermostItem(int indent, out bool inItem)
        {
            for (int item = _items.Count - 1; item >= 0; item--)
            {
                if (indent >= _items[item])
                {
                    inItem = true;
                    return _items[item];
                }
            }

            inItem = false;
            return 0;
        }

        // A block that is not in a list item ends the lists open.
        private void EndListsUnless(bool inItem)
        {
            if (!inItem)
            {
                _items.Clear();
            }
        }

        // Three or more backticks or tildes open a fenced code block; a backtick fence's info has no backtick.
        private bool TryFence(ReadOnlySpan<char> rest, int indent, bool inItem)
        {
            if (rest.Length < 3 || rest[0] is not ('`' or '~'))
            {
                return false;
            }

            char fenceChar = rest[0];
            int fenceLength = 0;
            while (fenceLength < rest.Length && rest[fenceLength] == fenceChar)
            {
                fenceLength++;
            }

            if (fenceLength < 3 || (fenceChar == '`' && rest[fenceLength..].Contains('`')))
            {
                return false;
            }

            Flush();
            EndListsUnless(inItem);
            StartCode(indented: false);
            _fence = fenceChar;
            _fenceLength = fenceLength;
            _fenceIndent = indent;
            return true;
        }

        // A quote: its markers taken off, the text carries on the quote open or starts one. ">" alone ends the
        // quote's paragraph.
        private bool TryQuote(ReadOnlySpan<char> rest, bool inItem)
        {
            if (rest[0] != '>')
            {
                return false;
            }

            EndListsUnless(inItem);
            ReadOnlySpan<char> quoted = rest;
            while (!quoted.IsEmpty && quoted[0] == '>')
            {
                quoted = quoted[1..];
                if (!quoted.IsEmpty && quoted[0] is ' ' or '\t')
                {
                    quoted = quoted[1..];
                }

                quoted = quoted.TrimStart();
            }

            if (quoted.IsEmpty)
            {
                Flush();
                return true;
            }

            if (_open && _kind == RichBlockKind.Quote)
            {
                _raw.Append('\n');
            }
            else
            {
                Flush();
                Start(RichBlockKind.Quote, 0);
            }

            Append(quoted);
            return true;
        }

        // A setext heading's underline: the paragraph above is a heading.
        private bool TrySetextUnderline(ReadOnlySpan<char> rest, bool blankBefore)
        {
            bool underline = _open
                && !blankBefore
                && _kind == RichBlockKind.Paragraph
                && _items.Count == 0
                && IsUnderline(rest);
            if (!underline)
            {
                return false;
            }

            _kind = rest[0] == '=' ? RichBlockKind.Heading1 : RichBlockKind.Heading2;
            Flush();
            return true;
        }

        private bool TryRule(ReadOnlySpan<char> rest, bool inItem)
        {
            if (!IsRule(rest))
            {
                return false;
            }

            Flush();
            EndListsUnless(inItem);
            Start(RichBlockKind.Rule, 0);
            Flush();
            return true;
        }

        // One to six #s and a space: a heading, its closing #s left off.
        private bool TryHeading(ReadOnlySpan<char> rest, bool inItem)
        {
            int hashes = 0;
            while (hashes < rest.Length && rest[hashes] == '#')
            {
                hashes++;
            }

            bool heading = hashes is >= 1 and <= 6 && (hashes == rest.Length || rest[hashes] is ' ' or '\t');
            if (!heading)
            {
                return false;
            }

            Flush();
            EndListsUnless(inItem);
            ReadOnlySpan<char> text = rest[hashes..].Trim();
            int close = text.Length;
            while (close > 0 && text[close - 1] == '#')
            {
                close--;
            }

            if (close == 0 || text[close - 1] is ' ' or '\t')
            {
                text = text[..close].TrimEnd();
            }

            Start(RichBlock.Heading(hashes), 0);
            Append(text);
            Flush();
            return true;
        }

        // A list item, at the depth its indent reaches, its text starting where the marker's gap ends. An item breaks
        // into a paragraph only if it has text, and a numbered one only from 1.
        private bool TryListItem(ReadOnlySpan<char> rest, int indent, bool blankBefore)
        {
            if (!ListMarker(rest, out RichBlockKind kind, out int marker, out bool one))
            {
                return false;
            }

            ReadOnlySpan<char> text = rest[marker..];
            int gap = Indent(text, out int textAt);
            bool empty = textAt == text.Length;
            bool interrupts = !(_open && !blankBefore && _kind == RichBlockKind.Paragraph)
                || (!empty && (kind == RichBlockKind.Bullet || one));
            if (!interrupts)
            {
                return false;
            }

            Flush();
            while (_items.Count > 0 && indent < _items[^1])
            {
                _items.RemoveAt(_items.Count - 1);
            }

            int content = indent + marker + (empty || gap > 4 ? 1 : gap);
            // More than four spaces after the marker: the item's text is code, one space in.
            ReadOnlySpan<char> itemText = empty switch
            {
                true => default,
                false when gap > 4 => Unindent(text, 1),
                false => text[textAt..],
            };
            // "[ ] " or "[x] " first in a bulleted item: a task, its box in place of the bullet.
            if (kind == RichBlockKind.Bullet && gap <= 4 && TaskBox(itemText, out bool done, out int box))
            {
                kind = done ? RichBlockKind.TaskDone : RichBlockKind.Task;
                itemText = itemText[box..];
            }

            Start(kind, Math.Min(_items.Count, MaxLevel));
            _items.Add(content);
            Append(itemText);
            return true;
        }

        private void FenceLine(ReadOnlySpan<char> line)
        {
            int indent = Indent(line, out int at);
            ReadOnlySpan<char> rest = line[at..];
            if (indent < _fenceIndent + 4 && rest.Length >= _fenceLength && rest[0] == _fence)
            {
                int fenceLength = 0;
                while (fenceLength < rest.Length && rest[fenceLength] == _fence)
                {
                    fenceLength++;
                }

                if (fenceLength >= _fenceLength && rest[fenceLength..].IsWhiteSpace())
                {
                    Flush();
                    return;
                }
            }

            if (_open && _rawLines > 0)
            {
                _raw.Append('\n');
            }

            _raw.Append(Unindent(line, _fenceIndent));
            _rawLines++;
        }

        private int _rawLines; // lines in the open fenced block

        private static bool IsUnderline(ReadOnlySpan<char> rest)
        {
            rest = rest.TrimEnd();
            char marker = rest[0];
            if (marker is not ('=' or '-'))
            {
                return false;
            }

            foreach (char character in rest)
            {
                if (character != marker)
                {
                    return false;
                }
            }

            return true;
        }

        // A task item's box, "[ ]", "[x]" or "[X]", then a space or a tab and some text.
        private static bool TaskBox(ReadOnlySpan<char> text, out bool done, out int length)
        {
            done = false;
            length = 0;
            if (text.Length < 5 || text[0] != '[' || text[2] != ']' || text[1] is not (' ' or 'x' or 'X')
                || text[3] is not (' ' or '\t'))
            {
                return false;
            }

            Indent(text[3..], out int textAt);
            if (textAt == text.Length - 3)
            {
                return false;
            }

            done = text[1] != ' ';
            length = 3 + textAt;
            return true;
        }

        private static bool IsRule(ReadOnlySpan<char> rest)
        {
            char marker = rest[0];
            if (marker is not ('-' or '*' or '_'))
            {
                return false;
            }

            int count = 0;
            foreach (char character in rest)
            {
                if (character == marker)
                {
                    count++;
                }
                else if (character is not (' ' or '\t'))
                {
                    return false;
                }
            }

            return count >= 3;
        }

        // "-", "*" or "+", or 1 to 9 digits and "." or ")", then a space, a tab or the line's end.
        private static bool ListMarker(ReadOnlySpan<char> rest, out RichBlockKind kind, out int length, out bool one)
        {
            kind = RichBlockKind.Bullet;
            one = false;
            length = 0;
            if (rest[0] is '-' or '*' or '+')
            {
                length = 1;
            }
            else
            {
                int digitCount = 0;
                while (digitCount < rest.Length && digitCount < 10 && char.IsAsciiDigit(rest[digitCount]))
                {
                    digitCount++;
                }

                if (digitCount is 0 or > 9 || digitCount >= rest.Length || rest[digitCount] is not ('.' or ')'))
                {
                    return false;
                }

                kind = RichBlockKind.Numbered;
                one = int.Parse(rest[..digitCount], System.Globalization.CultureInfo.InvariantCulture) == 1;
                length = digitCount + 1;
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
            if (!_open)
            {
                return;
            }

            _open = false;
            if (Dry)
            {
                if (_kind == RichBlockKind.Code)
                {
                    _fence = '\0';
                    _indented = false;
                    _pendingBlanks = 0;
                }

                _raw.Clear();
                return;
            }

            TextAlign align = TextAlign.Start;
            if (_kind == RichBlockKind.Code)
            {
                for (int i = 0; i < _raw.Length; i++)
                {
                    _document.AppendRaw(_raw[i] == '\n' ? LineBreak : _raw[i], 0);
                }

                _fence = '\0';
                _indented = false;
                _pendingBlanks = 0;
            }
            else
            {
                string text = _raw.ToString().TrimEnd();
                int before = _document.Length;
                var inline = new MarkdownInline(_document, 0) { References = _references };
                inline.Read(text);
                // A paragraph that was only HTML that goes (a <script>, a comment) is no paragraph, as on a forge.
                if (_kind == RichBlockKind.Paragraph && _document.Length == before)
                {
                    _raw.Clear();
                    return;
                }

                align = inline.Align;
                if (_kind == RichBlockKind.Paragraph && inline.HeadingLevel > 0)
                {
                    _kind = RichBlock.Heading(inline.HeadingLevel);
                    _level = 0;
                }
            }

            uint terminator = _document.NewTerminator(_kind, _level);
            if (align != TextAlign.Start)
            {
                _document.SetBlockAlign(IdOf(terminator), align);
            }

            _document.AppendRaw(BlockSeparator, terminator);
            _raw.Clear();
        }
    }

    // One block's text through CommonMark's inline rules: escapes, code spans, emphasis by its delimiter runs,
    // links and bare addresses, a few HTML tags for marks, entities and line breaks.
    private sealed class MarkdownInline(RichTextState document, uint marks)
    {
        private struct Delimiter
        {
            public int Pos, Length, Original;
            public char Char;
            public bool CanOpen, CanClose;
        }

        private struct Bracket
        {
            public int Pos, Delimiters, Source; // Source: where its text starts in what is read
            public bool Active, Image;
        }

        private readonly RichTextState _document = document;
        private readonly uint _marks = marks;
        private readonly List<char> _chars = [];
        private readonly List<uint> _attrs = [];
        private readonly List<bool> _dead = [];
        private readonly List<Delimiter> _delims = [];
        private readonly List<Bracket> _brackets = [];

        // The document's reference definitions, by label (MarkdownReader.Label), or null for none.
        public Dictionary<string, string>? References { get; init; }
        private int _underline, _bold, _italic, _struck, _code; // HTML tags open
        private bool _tagBreak; // a closing </p> or </summary>: a break before what comes next, if anything does

        // How the block's lines go, from its own HTML tag's align; and an <h1> to <h6>'s level, 0 for none.
        public TextAlign Align { get; private set; }

        public int HeadingLevel { get; private set; }

        // What keeps a block's reading in proportion to its length, each once a walk over the rest of the line per
        // character, found by fuzzing: the delimiters still open, as a stack; the marks of emphasis and links, as
        // spans added up once the block is read rather than written over their text each time one closes; each
        // run of backticks by its length; where the last search for '>' ended; and the bare addresses tried in one
        // run of text with no space.
        private readonly List<int> _openers = [];
        private readonly List<(int From, int To, uint Mark)> _markSpans = [];
        private readonly List<(int From, int To, uint Link)> _linkSpans = [];
        private readonly List<(int From, int To, uint Link)> _images = []; // the images inside a link closing
        private readonly List<(int From, string? Href)> _htmlLinks = []; // the <a> tags open
        private Dictionary<int, Queue<int>>? _ticks;
        private int _angleSearchFrom = -1, _angleClose = -1;
        private int _bareRunEnd = -1, _bareTries;

        public void Read(string text)
        {
            int position = 0;
            while (position < text.Length)
            {
                char character = text[position];
                bool imageOpens = character == '!' && position + 1 < text.Length && text[position + 1] == '[';
                position = character switch
                {
                    '\\' => Escape(text, position),
                    '`' => CodeSpan(text, position),
                    '*' or '_' or '~' => Run(text, position),
                    '[' => OpenBracket(position, image: false),
                    '!' when imageOpens => OpenBracket(position, image: true),
                    ']' => CloseBracket(text, position),
                    '<' => Angle(text, position),
                    '&' => EntityAt(text, position),
                    '\n' => LineEnd(text, position),
                    'h' or 'w' or 'H' or 'W' => BareOrLetter(text, position),
                    _ => Character(character, position),
                };
            }

            Emphasis(0);
            ApplySpans();
            for (int index = 0; index < _chars.Count; index++)
            {
                if (!_dead[index])
                {
                    _document.AppendRaw(_chars[index], _attrs[index]);
                }
            }
        }

        // A backslash: before a newline a line break, before punctuation that character as itself, else itself.
        private int Escape(string text, int position)
        {
            if (position + 1 < text.Length && text[position + 1] == '\n')
            {
                Break();
                return position + 2;
            }

            if (position + 1 < text.Length && IsAsciiPunctuation(text[position + 1]))
            {
                Emit(text[position + 1]);
                return position + 2;
            }

            Emit('\\');
            return position + 1;
        }

        // "[" or an image's "![": a bracket that a "]" may close as a link.
        private int OpenBracket(int position, bool image)
        {
            if (image)
            {
                Emit('!');
            }

            int length = image ? 2 : 1;
            _brackets.Add(new Bracket
            {
                Pos = _chars.Count,
                Delimiters = _delims.Count,
                Source = position + length,
                Active = true,
                Image = image,
            });
            Emit('[');
            return position + length;
        }

        // "&amp;" and the like as the character it stands for, "&" alone as itself.
        private int EntityAt(string text, int position)
        {
            string? entity = HtmlReader.Entity(text.AsSpan(position), out int entityLength);
            if (entity == null)
            {
                Emit('&');
                return position + 1;
            }

            // "&#10;" is a character, not the end of a block: a newline among the text's own would split the block
            // it's in, and the marks running over it, from what the reader knows.
            foreach (char decoded in entity)
            {
                Emit(char.IsControl(decoded) ? ' ' : decoded);
            }

            return position + entityLength;
        }

        // A newline: after two spaces a line break, otherwise a space; the next line's indent goes.
        private int LineEnd(string text, int position)
        {
            int spaces = 0;
            while (_chars.Count > 0 && _chars[^1] == ' ' && !_dead[^1])
            {
                spaces++;
                Pop();
            }

            if (spaces >= 2)
            {
                Break();
            }
            else if (_chars.Count > 0)
            {
                Emit(' ');
            }

            position++;
            while (position < text.Length && text[position] is ' ' or '\t')
            {
                position++;
            }

            return position;
        }

        // An address with no brackets (http, www), or the letter it starts with.
        private int BareOrLetter(string text, int position)
        {
            if (Bare(text, position, out int after))
            {
                return after;
            }

            Emit(text[position]);
            return position + 1;
        }

        // Any other character; a tab and a no-break space are written as spaces.
        private int Character(char character, int position)
        {
            char written = character switch
            {
                '\t' or ' ' => ' ',
                _ => character,
            };
            Emit(written);
            return position + 1;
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
                for (int index = 0; index < _chars.Count; index++)
                {
                    bold += ends[index];
                    italic += ends[stride + index];
                    struck += ends[2 * stride + index];
                    if (bold > 0)
                    {
                        _attrs[index] |= (uint)RichMark.Bold;
                    }

                    if (italic > 0)
                    {
                        _attrs[index] |= (uint)RichMark.Italic;
                    }

                    if (struck > 0)
                    {
                        _attrs[index] |= (uint)RichMark.Strikethrough;
                    }
                }
            }

            foreach ((int from, int to, uint link) in _linkSpans)
            {
                for (int index = from; index < to; index++)
                {
                    _attrs[index] = (_attrs[index] & MarkBits) | link;
                }
            }
        }

        private uint Marks()
        {
            uint marks = _marks;
            if (_underline > 0)
            {
                marks |= (uint)RichMark.Underline;
            }

            if (_bold > 0)
            {
                marks |= (uint)RichMark.Bold;
            }

            if (_italic > 0)
            {
                marks |= (uint)RichMark.Italic;
            }

            if (_struck > 0)
            {
                marks |= (uint)RichMark.Strikethrough;
            }

            if (_code > 0)
            {
                marks |= (uint)RichMark.Code;
            }

            return marks;
        }

        private void Emit(char character, uint extra = 0)
        {
            if (_tagBreak)
            {
                if (character == ' ')
                {
                    return; // the space a newline after the tag reads as
                }

                _tagBreak = false;
                if (character != LineBreak)
                {
                    _chars.Add(LineBreak);
                    _attrs.Add(Marks());
                    _dead.Add(false);
                }
            }

            _chars.Add(character);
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
        private int CodeSpan(string text, int position)
        {
            int ticks = 0;
            while (position + ticks < text.Length && text[position + ticks] == '`')
            {
                ticks++;
            }

            int from = position + ticks;
            int close = NextTicks(text, from, ticks);
            if (close >= 0)
            {
                ReadOnlySpan<char> code = text.AsSpan(from, close - from);
                bool allSpace = true;
                foreach (char character in code)
                {
                    if (character is not (' ' or '\n'))
                    {
                        allSpace = false;
                        break;
                    }
                }

                if (!allSpace && code.Length >= 2 && code[0] is ' ' or '\n' && code[^1] is ' ' or '\n')
                {
                    code = code[1..^1];
                }

                foreach (char character in code)
                {
                    Emit(character == '\n' ? ' ' : character, (uint)RichMark.Code);
                }

                return close + ticks;
            }

            for (int tick = 0; tick < ticks; tick++)
            {
                Emit('`');
            }

            return from;
        }

        // Where the next run of exactly n backticks starts at or after from, or -1. The runs are found on the first
        // call, and as the reading only goes forward, those passed are dropped.
        private int NextTicks(string text, int from, int ticks)
        {
            if (_ticks == null)
            {
                _ticks = [];
                int at = text.IndexOf('`');
                while (at >= 0)
                {
                    int length = 0;
                    while (at + length < text.Length && text[at + length] == '`')
                    {
                        length++;
                    }

                    if (!_ticks.TryGetValue(length, out Queue<int>? runs))
                    {
                        runs = new Queue<int>();
                        _ticks[length] = runs;
                    }

                    runs.Enqueue(at);
                    at = text.IndexOf('`', at + length);
                }
            }

            if (!_ticks.TryGetValue(ticks, out Queue<int>? same))
            {
                return -1;
            }

            while (same.Count > 0 && same.Peek() < from)
            {
                same.Dequeue();
            }

            return same.Count > 0 ? same.Peek() : -1;
        }

        // A run of '*', '_' or '~': text for now, and a delimiter that may open or close emphasis.
        private int Run(string text, int position)
        {
            char delimiter = text[position];
            int runLength = 0;
            while (position + runLength < text.Length && text[position + runLength] == delimiter)
            {
                runLength++;
            }

            char before = position > 0 ? text[position - 1] : '\n';
            char after = position + runLength < text.Length ? text[position + runLength] : '\n';
            bool spaceBefore = char.IsWhiteSpace(before), spaceAfter = char.IsWhiteSpace(after);
            bool punctBefore = IsPunct(before), punctAfter = IsPunct(after);
            bool left = !spaceAfter && (!punctAfter || spaceBefore || punctBefore);
            bool right = !spaceBefore && (!punctBefore || spaceAfter || punctAfter);
            bool open = left, close = right;
            if (delimiter == '_')
            {
                open = left && (!right || punctBefore);
                close = right && (!left || punctAfter);
            }

            if (delimiter == '~' && runLength > 2)
            {
                open = close = false;
            }

            int pos = _chars.Count;
            for (int index = 0; index < runLength; index++)
            {
                Emit(delimiter);
            }

            if (open || close)
            {
                _delims.Add(new Delimiter
                {
                    Pos = pos,
                    Length = runLength,
                    Original = runLength,
                    Char = delimiter,
                    CanOpen = open,
                    CanClose = close
                });
            }

            return position + runLength;
        }

        // What a backslash escapes: ASCII's punctuation and symbols.
        private static bool IsAsciiPunctuation(char character) =>
            character is (>= '!' and <= '/') or (>= ':' and <= '@') or (>= '[' and <= '`') or (>= '{' and <= '~');

        private static bool IsPunct(char character) => char.IsPunctuation(character) || char.IsSymbol(character);

        // CommonMark's emphasis: each closer, from the first, matched with the nearest opener it may close. The
        // openers still open are a stack, everything between a closer and its opener being spent; and a closer
        // that finds no opener leaves a floor that closers of its kind don't search below again, as nothing below
        // it can become one they may close (cmark's openers_bottom).
        private void Emphasis(int bottom)
        {
            _openers.Clear();
            Span<int> floors = stackalloc int[FloorKinds];
            floors.Fill(bottom);
            for (int closerIndex = bottom; closerIndex < _delims.Count; closerIndex++)
            {
                Delimiter closer = _delims[closerIndex];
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
                        floors[kind] = closerIndex;
                        if (!closer.CanOpen)
                        {
                            closer.Length = 0;
                        }

                        break;
                    }

                    int at = _openers[found];
                    Delimiter op = _delims[at];
                    // Strikethrough takes the whole run; emphasis two (bold) where both runs have them, else one.
                    bool bothDouble = op.Length >= 2 && closer.Length >= 2;
                    int use = closer.Char switch
                    {
                        '~' => closer.Length,
                        _ => bothDouble ? 2 : 1,
                    };
                    RichMark mark = closer.Char switch
                    {
                        '~' => RichMark.Strikethrough,
                        _ => use == 2 ? RichMark.Bold : RichMark.Italic,
                    };
                    int from = op.Pos + op.Length, to = closer.Pos;
                    if (from < to)
                    {
                        _markSpans.Add((from, to, (uint)mark));
                    }

                    for (int index = from - use; index < from; index++)
                    {
                        _dead[index] = true;
                    }

                    for (int index = to; index < to + use; index++)
                    {
                        _dead[index] = true;
                    }
                    // The openers between are spent, unmatched.
                    _openers.RemoveRange(found + 1, _openers.Count - found - 1);
                    op.Length -= use;
                    _delims[at] = op;
                    if (op.Length == 0)
                    {
                        _openers.RemoveAt(found);
                    }

                    closer.Length -= use;
                    closer.Pos += use;
                }

                _delims[closerIndex] = closer;
                if (closer.CanOpen && closer.Length > 0)
                {
                    _openers.Add(closerIndex);
                }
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
            if (opener.Char != closer.Char || !opener.CanOpen || opener.Length == 0)
            {
                return false;
            }

            if (closer.Char == '~')
            {
                return opener.Length == closer.Length;
            }
            // The rule of three: a run that can both open and close doesn't pair with one whose length makes a
            // multiple of three with its own, unless both are.
            bool both = opener.CanClose || closer.CanOpen;
            bool ofThree = (opener.Original + closer.Original) % 3 == 0;
            bool eachOfThree = opener.Original % 3 == 0 && closer.Original % 3 == 0;
            return !(both && ofThree && !eachOfThree);
        }

        // "]": with "(address)" after it, the text since the last "[" is a link; otherwise it is text.
        private int CloseBracket(string text, int position)
        {
            if (_brackets.Count == 0)
            {
                Emit(']');
                return position + 1;
            }

            Bracket bracket = _brackets[^1];
            _brackets.RemoveAt(_brackets.Count - 1);
            string? address = null;
            int after = position + 1;
            bool linked = bracket.Active
                && (Destination(text, position + 1, out address, out after)
                    || Reference(text, bracket.Source, position, out address, out after));
            if (!linked)
            {
                Emit(']');
                return position + 1;
            }

            Emphasis(bracket.Delimiters);
            _dead[bracket.Pos] = true;
            if (bracket.Image)
            {
                _dead[bracket.Pos - 1] = true;
            }

            int linkId = bracket.Image ? _document.AddLink(address!) : _document.InternLink(address!);
            AddLinkSpan(bracket.Pos + 1, linkId, bracket.Image);
            // No link in a link. The brackets still active are those opened since the last link, at the top.
            if (!bracket.Image)
            {
                for (int index = _brackets.Count - 1; index >= 0 && _brackets[index].Active; index--)
                {
                    Bracket outer = _brackets[index];
                    outer.Active = false;
                    _brackets[index] = outer;
                }
            }

            return after;
        }

        // After the "]" at close, "[label]", "[]" (the text is the label) or nothing (the same), a reference defined.
        private bool Reference(string text, int textStart, int close, out string? address, out int after)
        {
            address = null;
            after = close + 1;
            if (References == null)
            {
                return false;
            }

            ReadOnlySpan<char> label = text.AsSpan(textStart, close - textStart);
            if (after < text.Length && text[after] == '[')
            {
                // A label is 999 characters at most, so "[a][" over and over searches no further than that each.
                ReadOnlySpan<char> within = text.AsSpan(after + 1, Math.Min(1000, text.Length - after - 1));
                int length = within.IndexOf(']');
                if (length < 0 || within[..length].Contains('['))
                {
                    return false;
                }

                int end = after + 1 + length;
                if (end > after + 1)
                {
                    label = text.AsSpan(after + 1, end - after - 1);
                }

                after = end + 1;
            }

            return label.Length <= 999 && References.TryGetValue(MarkdownReader.Label(label), out address);
        }

        // "(" address, an optional title, ")".
        private static bool Destination(string text, int position, out string? address, out int after)
        {
            address = null;
            after = position;
            if (position >= text.Length || text[position] != '(')
            {
                return false;
            }

            int at = SkipSpace(text, position + 1);
            var destination = new System.Text.StringBuilder();
            bool read = at < text.Length && text[at] == '<'
                ? AngledDestination(text, ref at, destination)
                : BareDestination(text, ref at, destination);
            if (!read)
            {
                return false;
            }

            at = SkipSpace(text, at);
            if (at < text.Length && text[at] is '"' or '\'' or '(' && !SkipTitle(text, ref at))
            {
                return false;
            }

            if (at >= text.Length || text[at] != ')')
            {
                return false;
            }

            address = destination.ToString();
            after = at + 1;
            return address.Length > 0;
        }

        // Past the spaces, newlines and tabs from at.
        private static int SkipSpace(string text, int at)
        {
            while (at < text.Length && text[at] is ' ' or '\n' or '\t')
            {
                at++;
            }

            return at;
        }

        // "<address>", from its '<' to just past its '>': no newline or '<' inside it.
        private static bool AngledDestination(string text, ref int at, System.Text.StringBuilder destination)
        {
            at++;
            while (at < text.Length && text[at] != '>')
            {
                if (text[at] is '\n' or '<')
                {
                    return false;
                }

                if (text[at] == '\\' && at + 1 < text.Length && IsAsciiPunctuation(text[at + 1]))
                {
                    at++;
                }
                else if (Entity(text, ref at, destination))
                {
                    continue;
                }

                destination.Append(text[at++]);
            }

            if (at >= text.Length)
            {
                return false;
            }

            at++;
            return true;
        }

        // An address up to a space, a control character or the ')' that closes the link, its parentheses balanced.
        private static bool BareDestination(string text, ref int at, System.Text.StringBuilder destination)
        {
            int depth = 0;
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && !char.IsControl(text[at]))
            {
                char character = text[at];
                if (character == '\\' && at + 1 < text.Length && IsAsciiPunctuation(text[at + 1]))
                {
                    destination.Append(text[at + 1]);
                    at += 2;
                    continue;
                }

                if (Entity(text, ref at, destination))
                {
                    continue;
                }

                // Parentheses nest 32 deep, as in cmark: "[a](" over and over was a search to the line's end each.
                if (character == '(')
                {
                    if (++depth > 32)
                    {
                        return false;
                    }
                }
                else if (character == ')')
                {
                    if (depth == 0)
                    {
                        break;
                    }

                    depth--;
                }

                destination.Append(character);
                at++;
            }

            return depth == 0;
        }

        // A title in quotes or parentheses, passed over with the spaces after it.
        private static bool SkipTitle(string text, ref int at)
        {
            char open = text[at];
            char close = open == '(' ? ')' : open;
            at++;
            // A title in parentheses holds no "(" of its own: '[](a (' over and over searched to the end each.
            while (at < text.Length && text[at] != close)
            {
                if (open == '(' && text[at] == '(')
                {
                    return false;
                }

                at += text[at] == '\\' ? 2 : 1;
            }

            if (at >= text.Length)
            {
                return false;
            }

            at = SkipSpace(text, at + 1);
            return true;
        }

        // An entity at this place in a destination, "&amp;", is the character it stands for; one after a backslash
        // isn't one ("\&amp;" is those five characters), so they're decoded as the destination is read, not after.
        private static bool Entity(string text, ref int at, System.Text.StringBuilder destination)
        {
            if (text[at] != '&' || HtmlReader.Entity(text.AsSpan(at), out int length) is not { } entity)
            {
                return false;
            }

            destination.Append(entity);
            at += length;
            return true;
        }

        internal static string HtmlDecode(string text)
        {
            if (!text.Contains('&'))
            {
                return text;
            }

            var decoded = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '&' && HtmlReader.Entity(text.AsSpan(i), out int entityLength) is { } entity)
                {
                    decoded.Append(entity);
                    i += entityLength - 1;
                }
                else
                {
                    decoded.Append(text[i]);
                }
            }

            return decoded.ToString();
        }

        // "<": an address in angle brackets, a mark's HTML tag, a comment, or text.
        private int Angle(string text, int position)
        {
            // The '>' found last is the next one for every '<' before it.
            if (_angleSearchFrom < 0
                || position + 1 < _angleSearchFrom
                || _angleClose >= 0 && position + 1 > _angleClose)
            {
                _angleSearchFrom = position + 1;
                _angleClose = text.IndexOf('>', position + 1);
            }

            int angleClose = _angleClose;
            if (angleClose < 0)
            {
                Emit('<');
                return position + 1;
            }

            ReadOnlySpan<char> inner = text.AsSpan(position + 1, angleClose - position - 1);
            if (inner.StartsWith("!--"))
            {
                int end = text.IndexOf("-->", position + 4, StringComparison.Ordinal);
                return end < 0 ? text.Length : end + 3;
            }
            // No address or tag has a '<' in it; and what's left, ending at a '>' with none, is read once.
            if (inner.Contains('<'))
            {
                Emit('<');
                return position + 1;
            }

            int colon = inner.IndexOf(':');
            if (colon > 1 && inner.IndexOfAny(' ', '<', '\n') < 0 && IsScheme(inner[..colon]))
            {
                Linked(inner.ToString(), inner);
                return angleClose + 1;
            }

            int at = inner.IndexOf('@');
            if (at > 0 && inner.IndexOfAny(' ', '<', '\n') < 0 && inner[(at + 1)..].Contains('.'))
            {
                Linked("mailto:" + inner.ToString(), inner);
                return angleClose + 1;
            }

            bool closing = inner.StartsWith("/");
            ReadOnlySpan<char> name = inner[(closing ? 1 : 0)..].TrimEnd('/').Trim();
            int space = name.IndexOfAny(' ', '\t', '\n');
            if (space > 0)
            {
                name = name[..space];
            }

            // A tag starts with its name, a letter right after the "<" or "</": "a < b > c" is text.
            int nameAt = closing ? 1 : 0;
            bool tag = inner.Length > nameAt && char.IsAsciiLetter(inner[nameAt]) && IsTagName(name);
            if (!tag)
            {
                Emit('<');
                return position + 1;
            }

            return InlineTag(text, inner, name, closing, angleClose);
        }

        // A mark's HTML tag: bold, italic, underline, struck and code counted open, a line break, a link, an image, a
        // block's alignment; what a script or style holds is passed over, and any other tag goes, leaving its text, as
        // a forge's renderer does. Returns where reading goes on.
        private int InlineTag(
            string text, ReadOnlySpan<char> inner, ReadOnlySpan<char> name, bool closing, int angleClose)
        {
            int step = closing ? -1 : 1;
            if (Is(name, "u") || Is(name, "ins"))
            {
                _underline = Math.Max(0, _underline + step);
            }
            else if (Is(name, "b") || Is(name, "strong"))
            {
                _bold = Math.Max(0, _bold + step);
            }
            else if (Is(name, "i") || Is(name, "em"))
            {
                _italic = Math.Max(0, _italic + step);
            }
            else if (Is(name, "s") || Is(name, "del") || Is(name, "strike"))
            {
                _struck = Math.Max(0, _struck + step);
            }
            else if (Is(name, "code") || Is(name, "kbd"))
            {
                _code = Math.Max(0, _code + step);
            }
            else if (Is(name, "br"))
            {
                Break();
            }
            else if (Is(name, "a"))
            {
                Anchor(inner, closing);
            }
            else if (Is(name, "img") && !closing && Attribute(inner, "src") is { Length: > 0 } source)
            {
                InlineImage(inner, source);
            }
            else if (!closing && (Is(name, "script") || Is(name, "style") || Is(name, "textarea")))
            {
                // What these hold isn't text to read: up to their end goes.
                int end = text.IndexOf("</" + name.ToString(), angleClose, StringComparison.OrdinalIgnoreCase);
                int endClose = end < 0 ? -1 : text.IndexOf('>', end);
                return endClose < 0 ? text.Length : endClose + 1;
            }
            else if (closing && (Is(name, "summary") || Is(name, "p") || Is(name, "div") || HeadingTag(name) > 0))
            {
                // What follows a summary or a paragraph goes on the next line, if anything does.
                _tagBreak = _chars.Count > 0 && _chars[^1] != LineBreak;
            }
            else if (!closing && _chars.Count == 0 && (Is(name, "p") || Is(name, "div") || HeadingTag(name) > 0))
            {
                // A block's own tag starting it, as a README's <p align="center"> or <h1 align="center">.
                Align = Attribute(inner, "align") switch
                {
                    string align when align.Equals("center", StringComparison.OrdinalIgnoreCase) => TextAlign.Center,
                    string align when align.Equals("right", StringComparison.OrdinalIgnoreCase) => TextAlign.End,
                    _ => Align,
                };
                HeadingLevel = HeadingTag(name);
            }

            return angleClose + 1;
        }

        // <a href> opens a link, and </a> makes what it held one.
        private void Anchor(ReadOnlySpan<char> inner, bool closing)
        {
            if (!closing)
            {
                _htmlLinks.Add((_chars.Count, Attribute(inner, "href")));
                return;
            }

            if (_htmlLinks.Count == 0)
            {
                return;
            }

            (int from, string? href) = _htmlLinks[^1];
            _htmlLinks.RemoveAt(_htmlLinks.Count - 1);
            if (!string.IsNullOrEmpty(href))
            {
                AddLinkSpan(from, _document.InternLink(href), image: false);
            }
        }

        // An <img>: its text, or with none the file's name, as an image of its own, at the size it gives.
        private void InlineImage(ReadOnlySpan<char> inner, string source)
        {
            string? alt = Attribute(inner, "alt");
            ReadOnlySpan<char> shown = string.IsNullOrWhiteSpace(alt)
                ? source.AsSpan(source.LastIndexOf('/') + 1)
                : alt;
            int from = _chars.Count;
            foreach (char character in shown)
            {
                Emit(character);
            }

            int image = _document.AddLink(source);
            AddLinkSpan(from, image, image: true);
            float width = Pixels(Attribute(inner, "width")), height = Pixels(Attribute(inner, "height"));
            if (width > 0 || height > 0)
            {
                _document.SetImageSize(image, width, height);
            }
        }

        // h1 to h6's level, or 0.
        private static int HeadingTag(ReadOnlySpan<char> name) =>
            name.Length == 2 && name[0] is 'h' or 'H' && name[1] is >= '1' and <= '6' ? name[1] - '0' : 0;

        // An HTML length in px ("120" or "120px"), or 0 for none or a share ("50%").
        private static float Pixels(string? value)
        {
            ReadOnlySpan<char> number = value.AsSpan().Trim();
            if (number.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            {
                number = number[..^2];
            }

            bool read = float.TryParse(
                number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out float pixels);
            return read && pixels > 0 && pixels < 100_000 ? pixels : 0;
        }

        // An HTML tag's name: a letter, then letters, digits and "-".
        private static bool IsTagName(ReadOnlySpan<char> name)
        {
            if (name.IsEmpty || name.Length > 32 || !char.IsAsciiLetter(name[0]))
            {
                return false;
            }

            foreach (char character in name)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character != '-')
                {
                    return false;
                }
            }

            return true;
        }

        // An attribute's value in a tag's text (name="value", name='value' or name=value), decoded, or null.
        private static string? Attribute(ReadOnlySpan<char> tag, string name)
        {
            int at = 0;
            while (at < tag.Length)
            {
                int found = tag[at..].IndexOf(name, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    return null;
                }

                int start = at + found, after = start + name.Length;
                at = after;
                bool startsAName = start > 0 && char.IsWhiteSpace(tag[start - 1]);
                if (!startsAName)
                {
                    continue;
                }

                ReadOnlySpan<char> rest = tag[after..].TrimStart();
                if (rest.IsEmpty || rest[0] != '=')
                {
                    continue;
                }

                rest = rest[1..].TrimStart();
                if (rest.IsEmpty)
                {
                    return "";
                }

                char quote = rest[0];
                ReadOnlySpan<char> value;
                if (quote is '"' or '\'')
                {
                    int close = rest[1..].IndexOf(quote);
                    value = close < 0 ? rest[1..] : rest[1..(close + 1)];
                }
                else
                {
                    int end = rest.IndexOfAny(' ', '\t', '/');
                    value = end < 0 ? rest : rest[..end];
                }

                return HtmlDecode(value.ToString());
            }

            return null;
        }

        private static bool Is(ReadOnlySpan<char> name, string tag) =>
            name.Equals(tag, StringComparison.OrdinalIgnoreCase);

        private static bool IsScheme(ReadOnlySpan<char> scheme)
        {
            if (scheme.Length > 32 || !char.IsAsciiLetter(scheme[0]))
            {
                return false;
            }

            foreach (char character in scheme)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('+' or '.' or '-'))
                {
                    return false;
                }
            }

            return true;
        }

        // A link (or an image) over what was read since from. The links inside it give way to it; an image inside
        // keeps its own, and this is the link it is in.
        private void AddLinkSpan(int from, int linkId, bool image)
        {
            uint link = (uint)linkId << LinkShift | (image ? ImageBit : 0);
            int inner = _linkSpans.Count;
            while (inner > 0 && _linkSpans[inner - 1].From >= from)
            {
                inner--;
            }

            _images.Clear();
            for (int index = inner; index < _linkSpans.Count; index++)
            {
                uint innerLink = _linkSpans[index].Link;
                if ((innerLink & ImageBit) != 0 && !image)
                {
                    _images.Add(_linkSpans[index]);
                    _document.SetImageTarget((int)(innerLink >> LinkShift), linkId);
                }
            }

            _linkSpans.RemoveRange(inner, _linkSpans.Count - inner);
            _linkSpans.Add((from, _chars.Count, link));
            _linkSpans.AddRange(_images); // after, so their text keeps them
        }

        private void Linked(string address, ReadOnlySpan<char> text)
        {
            uint link = (uint)_document.InternLink(address) << LinkShift;
            foreach (char character in text)
            {
                Emit(character, link);
            }
        }

        private const int MaxBareTries = 8;

        // A bare "http://", "https://" or "www." address after a space or the text's start, as GitHub links them.
        private bool Bare(string text, int position, out int after)
        {
            after = position;
            if (position > 0
                && !char.IsWhiteSpace(text[position - 1])
                && text[position - 1] is not ('(' or '*' or '_' or '~'))
            {
                return false;
            }

            ReadOnlySpan<char> rest = text.AsSpan(position);
            bool www = rest.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
            if (!www
                && !rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            // An address starts after a space, or after '(', '*', '_' or '~' in a run of text with none, and ends
            // where the run does: a few tries in one run, each reading to its end, and the rest of the run is text.
            if (position >= _bareRunEnd)
            {
                int stop = 0;
                while (stop < rest.Length && !char.IsWhiteSpace(rest[stop]) && rest[stop] != '<')
                {
                    stop++;
                }

                _bareRunEnd = position + stop;
                _bareTries = 0;
            }

            if (++_bareTries > MaxBareTries)
            {
                return false;
            }

            int end = _bareRunEnd - position;
            // Trailing punctuation is the sentence's, and so is a ")" with no "(" for it.
            int opens = rest[..end].Count('('), closes = rest[..end].Count(')');
            while (end > 0)
            {
                char last = rest[end - 1];
                if (last is '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"')
                {
                    end--;
                    continue;
                }

                if (last == ')' && opens < closes)
                {
                    end--;
                    closes--;
                    continue;
                }

                break;
            }

            int scheme = www ? 4 : rest.IndexOf("//") + 2;
            if (end <= scheme || !rest[scheme..end].Contains('.') && !www)
            {
                return false;
            }

            ReadOnlySpan<char> address = rest[..end];
            Linked(www ? "http://" + address.ToString() : address.ToString(), address);
            after = position + end;
            return true;
        }
    }
}
