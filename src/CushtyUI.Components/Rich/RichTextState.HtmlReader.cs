namespace CushtyUI.Text;

public sealed partial class RichTextState
{
    // Reads HTML into the state's buffers (which the caller has emptied).
    private sealed class HtmlReader(RichTextState document)
    {
        private struct Open
        {
            public string Name;
            public uint Marks;
            public int Link;
            public int Lists, Quote, Pre, Skip, Li, Heading;
            public int WordLevel; // a Word list paragraph's level + 1, 0 = none
            public bool Block;
        }

        private readonly RichTextState _document = document;
        private readonly List<Open> _stack = [];
        // Where in the stack each name is open, innermost last: an end tag for a name not open, 40,000 of them
        // after 40,000 open tags, was a walk down the whole stack each.
        private readonly Dictionary<string, List<int>> _openAt = new(StringComparer.Ordinal);
        private readonly List<RichBlockKind> _lists = [];
        private uint _marks;
        private int _link, _quote, _pre, _skip, _li, _wordLevel, _heading;
        private RichBlockKind _task; // Task or TaskDone for the item a checkbox began, Paragraph for none
        private byte _wordMarker; // a Word list paragraph's hidden marker: 0 not seen yet, 1 a bullet, 2 a number
        private bool _hasContent, _pendingSpace, _afterPre;
        private bool _pendingItem; // an <li> or <pre> with nothing in it yet
        private uint _spaceAttr; // the marks a collapsed space was seen with
        private RichBlockKind _kind;
        private int _level;

        public void Read(ReadOnlySpan<char> html)
        {
            int position = 0;
            while (position < html.Length)
            {
                int tagStart = html[position..].IndexOf('<');
                int end = tagStart < 0 ? html.Length : position + tagStart;
                if (end > position)
                {
                    Text(html[position..end]);
                }

                if (tagStart < 0)
                {
                    break;
                }

                position = Tag(html, end);
            }

            Break();
        }

        // A tag (or comment, doctype, processing instruction) at html[at] == '<'; returns where reading goes on.
        private int Tag(ReadOnlySpan<char> html, int at)
        {
            ReadOnlySpan<char> rest = html[at..];
            if (rest.StartsWith("<!--"))
            {
                int close = rest[4..].IndexOf("-->");
                return close < 0 ? html.Length : at + 4 + close + 3;
            }

            if (rest.Length > 1 && (rest[1] == '!' || rest[1] == '?'))
            {
                int close = rest.IndexOf('>');
                return close < 0 ? html.Length : at + close + 1;
            }

            bool closing = rest.Length > 1 && rest[1] == '/';
            int position = closing ? 2 : 1;
            int nameStart = position;
            while (position < rest.Length
                && (char.IsAsciiLetterOrDigit(rest[position]) || rest[position] is ':' or '-' or '_'))
            {
                position++;
            }

            if (position == nameStart)
            {
                // Not a tag: a lone '<' is text.
                Text("<");
                return at + 1;
            }

            string name = rest[nameStart..position].ToString().ToLowerInvariant();
            var attributes = new TagAttributes();
            position = ReadAttributes(rest, position, ref attributes);
            int next = position < rest.Length ? at + position + 1 : html.Length;
            if (closing)
            {
                Close(name);
                return next;
            }

            // Elements whose content is not text: jump past their end.
            if (name is "script" or "style" or "head" or "title" or "xml" or "template" or "noscript" or "object")
            {
                if (attributes.SelfClosing)
                {
                    return next;
                }

                int close = IndexOfClose(html, next, name);
                return close < 0 ? html.Length : close;
            }

            OpenElement(name, in attributes);
            return next;
        }

        // What of a tag's attributes the reader uses, and whether it closes itself.
        private struct TagAttributes
        {
            public string? Href;
            public string? Style;
            public string? Class;
            public bool Checkbox;
            public bool Checked;
            public bool SelfClosing;
        }

        // Reads a tag's attributes from rest[position], after its name, up to its '>' (or the end); returns where that
        // is.
        private static int ReadAttributes(ReadOnlySpan<char> rest, int position, ref TagAttributes attributes)
        {
            while (position < rest.Length && rest[position] != '>')
            {
                char character = rest[position];
                if (char.IsWhiteSpace(character))
                {
                    position++;
                    continue;
                }

                if (character == '/')
                {
                    attributes.SelfClosing = true;
                    position++;
                    continue;
                }

                int attrStart = position;
                while (position < rest.Length
                    && !char.IsWhiteSpace(rest[position])
                    && rest[position] is not ('=' or '>' or '/'))
                {
                    position++;
                }

                ReadOnlySpan<char> attr = rest[attrStart..position];
                if (position == attrStart)
                {
                    position++;
                    continue;
                }

                while (position < rest.Length && char.IsWhiteSpace(rest[position]))
                {
                    position++;
                }

                string? value = null;
                if (position < rest.Length && rest[position] == '=')
                {
                    position = ReadValue(rest, position + 1, out value);
                }

                Take(attr, value, ref attributes);
            }

            return position;
        }

        // An attribute's value from rest[position], after its '=': quoted, or up to a space or the tag's end.
        private static int ReadValue(ReadOnlySpan<char> rest, int position, out string value)
        {
            while (position < rest.Length && char.IsWhiteSpace(rest[position]))
            {
                position++;
            }

            if (position < rest.Length && rest[position] is '"' or '\'')
            {
                char quote = rest[position++];
                int valueStart = position;
                while (position < rest.Length && rest[position] != quote)
                {
                    position++;
                }

                value = Decode(rest[valueStart..position]);
                return position < rest.Length ? position + 1 : position;
            }

            int start = position;
            while (position < rest.Length && !char.IsWhiteSpace(rest[position]) && rest[position] != '>')
            {
                position++;
            }

            value = Decode(rest[start..position]);
            return position;
        }

        private static void Take(ReadOnlySpan<char> attr, string? value, ref TagAttributes attributes)
        {
            if (attr.Equals("href", StringComparison.OrdinalIgnoreCase))
            {
                attributes.Href = value;
            }
            else if (attr.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                attributes.Style = value;
            }
            else if (attr.Equals("class", StringComparison.OrdinalIgnoreCase))
            {
                attributes.Class = value;
            }
            else if (attr.Equals("type", StringComparison.OrdinalIgnoreCase))
            {
                attributes.Checkbox = string.Equals(value, "checkbox", StringComparison.OrdinalIgnoreCase);
            }
            else if (attr.Equals("checked", StringComparison.OrdinalIgnoreCase))
            {
                attributes.Checked = true;
            }
        }

        // An opening tag: a line break, a rule, a task's checkbox, an empty element, or one that holds what follows.
        private void OpenElement(string name, in TagAttributes attributes)
        {
            switch (name)
            {
                case "br":
                    if (_skip == 0)
                    {
                        Emit(LineBreak);
                    }

                    return;
                case "hr":
                    Break();
                    if (_skip == 0)
                    {
                        _document.AppendRaw(BlockSeparator, _document.NewTerminator(RichBlockKind.Rule, 0));
                    }

                    return;
                // A checkbox first in a bulleted item makes it a task.
                case "input" when attributes.Checkbox && _li > 0 && !_hasContent && _lists.Count > 0
                    && _lists[^1] == RichBlockKind.Bullet:
                    _task = attributes.Checked ? RichBlockKind.TaskDone : RichBlockKind.Task;
                    return;
                case "img" or "meta" or "link" or "input" or "wbr" or "col" or "area" or "base" or "source" or "param"
                    or "embed":
                    return;
                case "td" or "th":
                    if (_hasContent && !_pendingSpace)
                    {
                        _pendingSpace = true;
                        _spaceAttr = 0;
                    }

                    break;
            }

            if (!attributes.SelfClosing)
            {
                OpenTag(name, attributes.Href, attributes.Style, attributes.Class);
            }
        }

        // Just past "</name ... >" from html[from], or -1.
        private static int IndexOfClose(ReadOnlySpan<char> html, int from, string name)
        {
            for (int i = from; i < html.Length; i++)
            {
                if (html[i] != '<' || i + 2 + name.Length > html.Length || html[i + 1] != '/')
                {
                    continue;
                }

                if (!html.Slice(i + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int tagEnd = html[i..].IndexOf('>');
                return tagEnd < 0 ? html.Length : i + tagEnd + 1;
            }

            return -1;
        }

        private static bool IsBlock(string name) =>
            name is "p" or "div" or "li" or "ul" or "ol" or "blockquote" or "pre"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "tr" or "table" or "section" or "article" or "header"
            or "footer" or "dl" or "dt" or "dd" or "address" or "figure" or "figcaption" or "form" or "center" or "nav"
            or "aside" or "main" or "body" or "html" or "caption" or "fieldset" or "details" or "summary";

        private void OpenTag(string name, string? href, string? style, string? cls)
        {
            // Implied ends: a new item ends the open one, a new paragraph the open paragraph.
            if (name == "li")
            {
                CloseImplied("li", "ul", "ol");
            }
            else if (name == "p")
            {
                CloseImplied("p", "div", "blockquote");
            }

            bool block = IsBlock(name);
            if (block)
            {
                Break(flushItem: name is "li" or "ul" or "ol"); // a paragraph in an item is the item
            }

            _stack.Add(new Open
            {
                Name = name,
                Marks = _marks,
                Link = _link,
                Lists = _lists.Count,
                Quote = _quote,
                Pre = _pre,
                Skip = _skip,
                Li = _li,
                Heading = _heading,
                WordLevel = _wordLevel,
                Block = block,
            });
            if (!_openAt.TryGetValue(name, out List<int>? positions))
            {
                positions = [];
                _openAt[name] = positions;
            }

            positions.Add(_stack.Count - 1);
            switch (name)
            {
                // A heading at the top level is one; in a list, a quote or code, bold.
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" when _lists.Count == 0
                    && _quote == 0
                    && _pre == 0
                    && _wordLevel == 0:
                    _heading = name[1] - '0';
                    break;
                case "b" or "strong" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    _marks |= (uint)RichMark.Bold;
                    break;
                case "i" or "em" or "cite" or "var" or "dfn":
                    _marks |= (uint)RichMark.Italic;
                    break;
                case "u" or "ins":
                    _marks |= (uint)RichMark.Underline;
                    break;
                case "s" or "strike" or "del":
                    _marks |= (uint)RichMark.Strikethrough;
                    break;
                case "code" or "kbd" or "samp" or "tt":
                    _marks |= (uint)RichMark.Code;
                    break;
                case "a" when !string.IsNullOrWhiteSpace(href):
                    _link = _document.InternLink(href.Trim());
                    break;
                case "ul":
                    _lists.Add(RichBlockKind.Bullet);
                    break;
                case "ol":
                    _lists.Add(RichBlockKind.Numbered);
                    break;
                case "li":
                    _li++;
                    _pendingItem = true; // an empty item is still an item
                    break;
                case "blockquote":
                    _quote++;
                    break;
                case "pre":
                    _pre++;
                    _afterPre = true;
                    _pendingItem = true; // an empty code block is still one
                    break;
            }

            if (cls != null && cls.Contains("MsoListParagraph", StringComparison.OrdinalIgnoreCase))
            {
                int level = 1;
                int at = style?.IndexOf("level", StringComparison.OrdinalIgnoreCase) ?? -1;
                if (at >= 0 && at + 5 < style!.Length && char.IsAsciiDigit(style[at + 5]))
                {
                    level = style[at + 5] - '0';
                }

                _wordLevel = level;
                _wordMarker = 0;
            }

            if (style != null)
            {
                Style(style);
            }
        }

        // Inline styles: weight, slant, decoration, a monospace family, and Word's hidden list markers.
        private void Style(string style)
        {
            foreach (Range range in style.AsSpan().Split(';'))
            {
                ReadOnlySpan<char> decl = style.AsSpan()[range];
                int colon = decl.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                ReadOnlySpan<char> prop = decl[..colon].Trim(), value = decl[(colon + 1)..].Trim();
                if (prop.Equals("font-weight", StringComparison.OrdinalIgnoreCase))
                {
                    bool bold = value.StartsWith("bold", StringComparison.OrdinalIgnoreCase)
                        || (int.TryParse(value, out int weight) && weight >= 600);
                    if (bold)
                    {
                        _marks |= (uint)RichMark.Bold;
                    }
                    else
                    {
                        _marks &= ~(uint)RichMark.Bold;
                    }
                }
                else if (prop.Equals("font-style", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.StartsWith("italic", StringComparison.OrdinalIgnoreCase)
                        || value.StartsWith("oblique", StringComparison.OrdinalIgnoreCase))
                    {
                        _marks |= (uint)RichMark.Italic;
                    }
                    else
                    {
                        _marks &= ~(uint)RichMark.Italic;
                    }
                }
                else if (prop.Equals("text-decoration", StringComparison.OrdinalIgnoreCase)
                    || prop.Equals("text-decoration-line", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Contains("underline", StringComparison.OrdinalIgnoreCase))
                    {
                        _marks |= (uint)RichMark.Underline;
                    }

                    if (value.Contains("line-through", StringComparison.OrdinalIgnoreCase))
                    {
                        _marks |= (uint)RichMark.Strikethrough;
                    }

                    if (value.StartsWith("none", StringComparison.OrdinalIgnoreCase))
                    {
                        _marks &= ~(uint)(RichMark.Underline | RichMark.Strikethrough);
                    }
                }
                else if (prop.Equals("font-family", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Contains("monospace", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("courier", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("consolas", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("menlo", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("monaco", StringComparison.OrdinalIgnoreCase))
                    {
                        _marks |= (uint)RichMark.Code;
                    }
                }
                else if (prop.Equals("mso-list", StringComparison.OrdinalIgnoreCase)
                    && value.Equals("Ignore", StringComparison.OrdinalIgnoreCase))
                {
                    _skip++;
                }
            }
        }

        private int Innermost(string name) =>
            _openAt.TryGetValue(name, out List<int>? at) && at.Count > 0 ? at[^1] : -1;

        private void CloseImplied(string name, string stopAt1, string stopAt2)
        {
            int open = Innermost(name);
            if (open >= 0 && open > Innermost(stopAt1) && open > Innermost(stopAt2))
            {
                PopTo(open);
            }
        }

        private void Close(string name)
        {
            int open = Innermost(name);
            if (open >= 0)
            {
                PopTo(open);
            }
            else if (IsBlock(name))
            {
                Break(); // a stray end of a block still ends one
            }
        }

        // Closes the elements from the innermost to stack[depth], restoring what each changed.
        private void PopTo(int depth)
        {
            for (int j = _stack.Count - 1; j >= depth; j--)
            {
                Open element = _stack[j];
                if (element.Block)
                {
                    Break();
                }

                _marks = element.Marks;
                _link = element.Link;
                while (_lists.Count > element.Lists)
                {
                    _lists.RemoveAt(_lists.Count - 1);
                }

                _quote = element.Quote;
                _pre = element.Pre;
                _skip = element.Skip;
                _li = element.Li;
                _heading = element.Heading;
                _wordLevel = element.WordLevel;
                List<int> at = _openAt[element.Name];
                at.RemoveAt(at.Count - 1);
                _stack.RemoveAt(j);
            }
        }

        private void Text(ReadOnlySpan<char> raw)
        {
            if (_skip > 0)
            {
                if (_wordLevel > 0 && _wordMarker == 0 && !_hasContent)
                {
                    WordMarker(raw);
                }

                return;
            }

            for (int i = 0; i < raw.Length; i++)
            {
                char character = raw[i];
                int skip = 0;
                string? entity = null;
                if (character == '&')
                {
                    entity = Entity(raw[i..], out skip);
                }

                if (entity != null)
                {
                    foreach (char decoded in entity)
                    {
                        Char(decoded);
                    }

                    i += skip - 1;
                    continue;
                }

                Char(character);
            }
        }

        private void Char(char character)
        {
            if (_pre > 0)
            {
                if (character == '\r')
                {
                    return;
                }

                if (character == '\n')
                {
                    if (_afterPre && !_hasContent)
                    {
                        // the newline just after <pre>
                        _afterPre = false;
                        return;
                    }

                    Emit(LineBreak);
                    return;
                }

                _afterPre = false;
                Emit(character);
                return;
            }

            if (character is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (!_pendingSpace
                    && _hasContent
                    && _document._length > 0
                    && _document._text[_document._length - 1] != LineBreak
                    && _document._text[_document._length - 1] != BlockSeparator)
                {
                    _pendingSpace = true;
                    _spaceAttr = _marks | (uint)_link << LinkShift;
                }

                return;
            }

            if (_pendingSpace)
            {
                _pendingSpace = false;
                if (_skip == 0)
                {
                    _document.AppendRaw(' ', _spaceAttr);
                }
            }

            Emit(character == '\u00A0' ? ' ' : character); // a no-break space is kept, as a space
        }

        // The first text of the marker Word drew: letters or digits then "." or ")" ("1.", "a.", "iv)") are a number;
        // anything else ("·", "o", "§") a bullet.
        private void WordMarker(ReadOnlySpan<char> raw)
        {
            raw = raw.TrimStart();
            if (raw.IsEmpty)
            {
                return;
            }

            int markerLength = 0;
            while (markerLength < raw.Length && char.IsAsciiLetterOrDigit(raw[markerLength]))
            {
                markerLength++;
            }

            _wordMarker = markerLength > 0 && markerLength < raw.Length && raw[markerLength] is '.' or ')'
                ? (byte)2
                : (byte)1;
        }

        private void StartBlock()
        {
            if (_hasContent)
            {
                return;
            }

            _hasContent = true;
            _pendingSpace = false;
            _pendingItem = false;
            if (_pre > 0)
            {
                _kind = RichBlockKind.Code;
                _level = 0;
            }
            else if (_lists.Count > 0 && _li > 0)
            {
                _kind = _task == RichBlockKind.Paragraph ? _lists[^1] : _task;
                _task = RichBlockKind.Paragraph;
                _level = Math.Min(_lists.Count - 1, MaxLevel);
            }
            else if (_wordLevel > 0)
            {
                _kind = _wordMarker == 2 ? RichBlockKind.Numbered : RichBlockKind.Bullet;
                _level = Math.Min(_wordLevel - 1, MaxLevel);
            }
            else if (_quote > 0)
            {
                _kind = RichBlockKind.Quote;
                _level = 0;
            }
            else if (_heading > 0)
            {
                _kind = RichBlock.Heading(_heading);
                _level = 0;
            }
            else
            {
                _kind = RichBlockKind.Paragraph;
                _level = 0;
            }
        }

        private void Emit(char character)
        {
            if (_skip > 0)
            {
                return;
            }

            StartBlock();
            _document.AppendRaw(character, _marks | (uint)_link << LinkShift);
        }

        // Ends the open block, if it has anything (a trailing line break and spaces go).
        private void Break(bool flushItem = true)
        {
            _pendingSpace = false;
            if (!_hasContent)
            {
                if (!_pendingItem || !flushItem || _skip > 0)
                {
                    return;
                }

                StartBlock();
            }

            if (_document._length > 0
                && _document._text[_document._length - 1] == LineBreak
                && _kind != RichBlockKind.Code)
            {
                _document._length--;
            }

            _document.AppendRaw(BlockSeparator, _document.NewTerminator(_kind, _level));
            _hasContent = false;
        }

        private static string Decode(ReadOnlySpan<char> text)
        {
            if (text.IndexOf('&') < 0)
            {
                return text.ToString();
            }

            var decoded = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '&' && Entity(text[i..], out int skip) is { } entity)
                {
                    decoded.Append(entity);
                    i += skip - 1;
                }
                else
                {
                    decoded.Append(text[i]);
                }
            }

            return decoded.ToString();
        }

        // An entity at text[0] == '&': its text and length, or null.
        internal static string? Entity(ReadOnlySpan<char> text, out int length)
        {
            length = 0;
            int semi = text[..Math.Min(text.Length, 12)].IndexOf(';');
            if (semi < 2)
            {
                return null;
            }

            ReadOnlySpan<char> name = text[1..semi];
            length = semi + 1;
            if (name[0] == '#')
            {
                bool hex = name.Length > 1 && name[1] is 'x' or 'X';
                if (!int.TryParse(name[(hex ? 2 : 1)..],
                    hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out int codePoint)
                            || codePoint <= 0
                            || codePoint > 0x10FFFF
                            || codePoint is >= 0xD800 and <= 0xDFFF)
                {
                    return null;
                }

                return codePoint == 0xA0 ? " " : char.ConvertFromUtf32(codePoint);
            }

            return name switch
            {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "nbsp" => " ",
                "copy" => "©",
                "reg" => "®",
                "trade" => "™",
                "hellip" => "…",
                "mdash" => "—",
                "ndash" => "–",
                "lsquo" => "‘",
                "rsquo" => "’",
                "ldquo" => "“",
                "rdquo" => "”",
                "bull" => "•",
                "middot" => "·",
                "euro" => "€",
                "pound" => "£",
                "laquo" => "«",
                "raquo" => "»",
                "times" => "×",
                "divide" => "÷",
                "deg" => "°",
                "shy" => "­",
                "zwj" => "‍",
                "zwnj" => "‌",
                "ensp" => " ",
                "emsp" => " ",
                "thinsp" => " ",
                _ => null,
            };
        }
    }
}
