namespace GpuCs.Text;

public sealed partial class RichTextState
{
    // Reads HTML into the state's buffers (which the caller has emptied).
    private sealed class HtmlReader(RichTextState s)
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

        private readonly RichTextState _s = s;
        private readonly List<Open> _stack = new();
        // Where in the stack each name is open, innermost last: an end tag for a name not open, 40,000 of them
        // after 40,000 open tags, was a walk down the whole stack each.
        private readonly Dictionary<string, List<int>> _openAt = new(StringComparer.Ordinal);
        private readonly List<RichBlockKind> _lists = new();
        private uint _marks;
        private int _link, _quote, _pre, _skip, _li, _wordLevel, _heading;
        private byte _wordMarker; // a Word list paragraph's hidden marker: 0 not seen yet, 1 a bullet, 2 a number
        private bool _hasContent, _pendingSpace, _afterPre;
        private bool _pendingItem; // an <li> or <pre> with nothing in it yet
        private uint _spaceAttr; // the marks a collapsed space was seen with
        private RichBlockKind _kind;
        private int _level;

        public void Read(ReadOnlySpan<char> html)
        {
            int i = 0;
            while (i < html.Length)
            {
                int lt = html[i..].IndexOf('<');
                int end = lt < 0 ? html.Length : i + lt;
                if (end > i) Text(html[i..end]);
                if (lt < 0) break;
                i = Tag(html, end);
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
            int p = closing ? 2 : 1;
            int nameStart = p;
            while (p < rest.Length && (char.IsAsciiLetterOrDigit(rest[p]) || rest[p] is ':' or '-' or '_')) p++;
            if (p == nameStart)
            {
                // Not a tag: a lone '<' is text.
                Text("<");
                return at + 1;
            }
            string name = rest[nameStart..p].ToString().ToLowerInvariant();
            string? href = null, style = null, cls = null;
            bool selfClosing = false;
            while (p < rest.Length && rest[p] != '>')
            {
                char c = rest[p];
                if (char.IsWhiteSpace(c)) { p++; continue; }
                if (c == '/') { selfClosing = true; p++; continue; }
                int an = p;
                while (p < rest.Length && !char.IsWhiteSpace(rest[p]) && rest[p] is not ('=' or '>' or '/')) p++;
                ReadOnlySpan<char> attr = rest[an..p];
                if (p == an) { p++; continue; }
                while (p < rest.Length && char.IsWhiteSpace(rest[p])) p++;
                string? value = null;
                if (p < rest.Length && rest[p] == '=')
                {
                    p++;
                    while (p < rest.Length && char.IsWhiteSpace(rest[p])) p++;
                    if (p < rest.Length && rest[p] is '"' or '\'')
                    {
                        char q = rest[p++];
                        int vs = p;
                        while (p < rest.Length && rest[p] != q) p++;
                        value = Decode(rest[vs..p]);
                        if (p < rest.Length) p++;
                    }
                    else
                    {
                        int vs = p;
                        while (p < rest.Length && !char.IsWhiteSpace(rest[p]) && rest[p] != '>') p++;
                        value = Decode(rest[vs..p]);
                    }
                }
                if (attr.Equals("href", StringComparison.OrdinalIgnoreCase)) href = value;
                else if (attr.Equals("style", StringComparison.OrdinalIgnoreCase)) style = value;
                else if (attr.Equals("class", StringComparison.OrdinalIgnoreCase)) cls = value;
            }
            int next = p < rest.Length ? at + p + 1 : html.Length;
            if (closing)
            {
                Close(name);
                return next;
            }
            // Elements whose content is not text: jump past their end.
            if (name is "script" or "style" or "head" or "title" or "xml" or "template" or "noscript" or "object")
            {
                if (selfClosing) return next;
                int close = IndexOfClose(html, next, name);
                return close < 0 ? html.Length : close;
            }
            switch (name)
            {
                case "br":
                    if (_skip == 0) Emit(LineBreak);
                    return next;
                case "hr":
                    Break();
                    return next;
                case "img" or "meta" or "link" or "input" or "wbr" or "col" or "area" or "base" or "source" or "param" or "embed":
                    return next;
                case "td" or "th":
                    if (_hasContent && !_pendingSpace) { _pendingSpace = true; _spaceAttr = 0; }
                    break;
            }
            if (selfClosing) return next;
            OpenTag(name, href, style, cls);
            return next;
        }

        // Just past "</name ... >" from html[from], or -1.
        private static int IndexOfClose(ReadOnlySpan<char> html, int from, string name)
        {
            for (int i = from; i < html.Length; i++)
            {
                if (html[i] != '<' || i + 2 + name.Length > html.Length || html[i + 1] != '/') continue;
                if (!html.Slice(i + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                int gt = html[i..].IndexOf('>');
                return gt < 0 ? html.Length : i + gt + 1;
            }
            return -1;
        }

        private static bool IsBlock(string name) => name is "p" or "div" or "li" or "ul" or "ol" or "blockquote" or "pre"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "tr" or "table" or "section" or "article" or "header"
            or "footer" or "dl" or "dt" or "dd" or "address" or "figure" or "figcaption" or "form" or "center" or "nav"
            or "aside" or "main" or "body" or "html" or "caption" or "fieldset" or "details" or "summary";

        private void OpenTag(string name, string? href, string? style, string? cls)
        {
            // Implied ends: a new item ends the open one, a new paragraph the open paragraph.
            if (name == "li") CloseImplied("li", "ul", "ol");
            else if (name == "p") CloseImplied("p", "div", "blockquote");
            bool block = IsBlock(name);
            if (block) Break(flushItem: name is "li" or "ul" or "ol"); // a paragraph in an item is the item
            _stack.Add(new Open
            {
                Name = name, Marks = _marks, Link = _link, Lists = _lists.Count, Quote = _quote, Pre = _pre, Skip = _skip,
                Li = _li, Heading = _heading, WordLevel = _wordLevel, Block = block,
            });
            if (!_openAt.TryGetValue(name, out List<int>? positions))
            {
                positions = new List<int>();
                _openAt[name] = positions;
            }
            positions.Add(_stack.Count - 1);
            switch (name)
            {
                // A heading at the top level is one; in a list, a quote or code, bold.
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" when _lists.Count == 0 && _quote == 0 && _pre == 0 && _wordLevel == 0:
                    _heading = Math.Min(name[1] - '0', 3);
                    break;
                case "b" or "strong" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6": _marks |= (uint)RichMark.Bold; break;
                case "i" or "em" or "cite" or "var" or "dfn": _marks |= (uint)RichMark.Italic; break;
                case "u" or "ins": _marks |= (uint)RichMark.Underline; break;
                case "s" or "strike" or "del": _marks |= (uint)RichMark.Strikethrough; break;
                case "code" or "kbd" or "samp" or "tt": _marks |= (uint)RichMark.Code; break;
                case "a" when !string.IsNullOrWhiteSpace(href): _link = _s.InternLink(href.Trim()); break;
                case "ul": _lists.Add(RichBlockKind.Bullet); break;
                case "ol": _lists.Add(RichBlockKind.Numbered); break;
                case "li":
                    _li++;
                    _pendingItem = true; // an empty item is still an item
                    break;
                case "blockquote": _quote++; break;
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
                if (at >= 0 && at + 5 < style!.Length && char.IsAsciiDigit(style[at + 5])) level = style[at + 5] - '0';
                _wordLevel = level;
                _wordMarker = 0;
            }
            if (style != null) Style(style);
        }

        // Inline styles: weight, slant, decoration, a monospace family, and Word's hidden list markers.
        private void Style(string style)
        {
            foreach (Range r in style.AsSpan().Split(';'))
            {
                ReadOnlySpan<char> decl = style.AsSpan()[r];
                int colon = decl.IndexOf(':');
                if (colon < 0) continue;
                ReadOnlySpan<char> prop = decl[..colon].Trim(), value = decl[(colon + 1)..].Trim();
                if (prop.Equals("font-weight", StringComparison.OrdinalIgnoreCase))
                {
                    bool bold = value.StartsWith("bold", StringComparison.OrdinalIgnoreCase)
                        || (int.TryParse(value, out int w) && w >= 600);
                    if (bold) _marks |= (uint)RichMark.Bold;
                    else _marks &= ~(uint)RichMark.Bold;
                }
                else if (prop.Equals("font-style", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.StartsWith("italic", StringComparison.OrdinalIgnoreCase) || value.StartsWith("oblique", StringComparison.OrdinalIgnoreCase))
                        _marks |= (uint)RichMark.Italic;
                    else _marks &= ~(uint)RichMark.Italic;
                }
                else if (prop.Equals("text-decoration", StringComparison.OrdinalIgnoreCase) || prop.Equals("text-decoration-line", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Contains("underline", StringComparison.OrdinalIgnoreCase)) _marks |= (uint)RichMark.Underline;
                    if (value.Contains("line-through", StringComparison.OrdinalIgnoreCase)) _marks |= (uint)RichMark.Strikethrough;
                    if (value.StartsWith("none", StringComparison.OrdinalIgnoreCase)) _marks &= ~(uint)(RichMark.Underline | RichMark.Strikethrough);
                }
                else if (prop.Equals("font-family", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Contains("monospace", StringComparison.OrdinalIgnoreCase) || value.Contains("courier", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("consolas", StringComparison.OrdinalIgnoreCase) || value.Contains("menlo", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("monaco", StringComparison.OrdinalIgnoreCase))
                        _marks |= (uint)RichMark.Code;
                }
                else if (prop.Equals("mso-list", StringComparison.OrdinalIgnoreCase) && value.Equals("Ignore", StringComparison.OrdinalIgnoreCase))
                    _skip++;
            }
        }

        private int Innermost(string name) =>
            _openAt.TryGetValue(name, out List<int>? at) && at.Count > 0 ? at[^1] : -1;

        private void CloseImplied(string name, string stopAt1, string stopAt2)
        {
            int open = Innermost(name);
            if (open >= 0 && open > Innermost(stopAt1) && open > Innermost(stopAt2)) PopTo(open);
        }

        private void Close(string name)
        {
            int open = Innermost(name);
            if (open >= 0) PopTo(open);
            else if (IsBlock(name)) Break(); // a stray end of a block still ends one
        }

        // Closes the elements from the innermost to stack[k], restoring what each changed.
        private void PopTo(int k)
        {
            for (int j = _stack.Count - 1; j >= k; j--)
            {
                Open o = _stack[j];
                if (o.Block) Break();
                _marks = o.Marks;
                _link = o.Link;
                while (_lists.Count > o.Lists) _lists.RemoveAt(_lists.Count - 1);
                _quote = o.Quote;
                _pre = o.Pre;
                _skip = o.Skip;
                _li = o.Li;
                _heading = o.Heading;
                _wordLevel = o.WordLevel;
                List<int> at = _openAt[o.Name];
                at.RemoveAt(at.Count - 1);
                _stack.RemoveAt(j);
            }
        }

        private void Text(ReadOnlySpan<char> raw)
        {
            if (_skip > 0)
            {
                if (_wordLevel > 0 && _wordMarker == 0 && !_hasContent) WordMarker(raw);
                return;
            }
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                int skip = 0;
                string? entity = null;
                if (c == '&') entity = Entity(raw[i..], out skip);
                if (entity != null)
                {
                    foreach (char e in entity) Char(e);
                    i += skip - 1;
                    continue;
                }
                Char(c);
            }
        }

        private void Char(char c)
        {
            if (_pre > 0)
            {
                if (c == '\r') return;
                if (c == '\n')
                {
                    if (_afterPre && !_hasContent) { _afterPre = false; return; } // the newline just after <pre>
                    Emit(LineBreak);
                    return;
                }
                _afterPre = false;
                Emit(c);
                return;
            }
            if (c is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (!_pendingSpace && _hasContent && _s._length > 0 && _s._text[_s._length - 1] != LineBreak && _s._text[_s._length - 1] != BlockSeparator)
                {
                    _pendingSpace = true;
                    _spaceAttr = _marks | (uint)_link << LinkShift;
                }
                return;
            }
            if (_pendingSpace)
            {
                _pendingSpace = false;
                if (_skip == 0) _s.AppendRaw(' ', _spaceAttr);
            }
            Emit(c == '\u00A0' ? ' ' : c); // a no-break space is kept, as a space
        }

        // The first text of the marker Word drew: letters or digits then "." or ")" ("1.", "a.", "iv)") are a number;
        // anything else ("·", "o", "§") a bullet.
        private void WordMarker(ReadOnlySpan<char> raw)
        {
            raw = raw.TrimStart();
            if (raw.IsEmpty) return;
            int n = 0;
            while (n < raw.Length && char.IsAsciiLetterOrDigit(raw[n])) n++;
            _wordMarker = n > 0 && n < raw.Length && raw[n] is '.' or ')' ? (byte)2 : (byte)1;
        }

        private void StartBlock()
        {
            if (_hasContent) return;
            _hasContent = true;
            _pendingSpace = false;
            _pendingItem = false;
            if (_pre > 0) { _kind = RichBlockKind.Code; _level = 0; }
            else if (_lists.Count > 0 && _li > 0) { _kind = _lists[^1]; _level = Math.Min(_lists.Count - 1, MaxLevel); }
            else if (_wordLevel > 0) { _kind = _wordMarker == 2 ? RichBlockKind.Numbered : RichBlockKind.Bullet; _level = Math.Min(_wordLevel - 1, MaxLevel); }
            else if (_quote > 0) { _kind = RichBlockKind.Quote; _level = 0; }
            else if (_heading > 0) { _kind = RichBlock.Heading(_heading); _level = 0; }
            else { _kind = RichBlockKind.Paragraph; _level = 0; }
        }

        private void Emit(char c)
        {
            if (_skip > 0) return;
            StartBlock();
            _s.AppendRaw(c, _marks | (uint)_link << LinkShift);
        }

        // Ends the open block, if it has anything (a trailing line break and spaces go).
        private void Break(bool flushItem = true)
        {
            _pendingSpace = false;
            if (!_hasContent)
            {
                if (!_pendingItem || !flushItem || _skip > 0) return;
                StartBlock();
            }
            if (_s._length > 0 && _s._text[_s._length - 1] == LineBreak && _kind != RichBlockKind.Code) _s._length--;
            _s.AppendRaw(BlockSeparator, _s.NewTerminator(_kind, _level));
            _hasContent = false;
        }

        private static string Decode(ReadOnlySpan<char> s)
        {
            if (s.IndexOf('&') < 0) return s.ToString();
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '&' && Entity(s[i..], out int skip) is { } e)
                {
                    sb.Append(e);
                    i += skip - 1;
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // An entity at s[0] == '&': its text and length, or null.
        internal static string? Entity(ReadOnlySpan<char> s, out int length)
        {
            length = 0;
            int semi = s[..Math.Min(s.Length, 12)].IndexOf(';');
            if (semi < 2) return null;
            ReadOnlySpan<char> name = s[1..semi];
            length = semi + 1;
            if (name[0] == '#')
            {
                bool hex = name.Length > 1 && name[1] is 'x' or 'X';
                if (!int.TryParse(name[(hex ? 2 : 1)..], hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out int cp) || cp <= 0 || cp > 0x10FFFF || cp is >= 0xD800 and <= 0xDFFF)
                    return null;
                return cp == 0xA0 ? " " : char.ConvertFromUtf32(cp);
            }
            return name switch
            {
                "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", "apos" => "'", "nbsp" => " ",
                "copy" => "©", "reg" => "®", "trade" => "™", "hellip" => "…", "mdash" => "—",
                "ndash" => "–", "lsquo" => "‘", "rsquo" => "’", "ldquo" => "“", "rdquo" => "”",
                "bull" => "•", "middot" => "·", "euro" => "€", "pound" => "£", "laquo" => "«",
                "raquo" => "»", "times" => "×", "divide" => "÷", "deg" => "°", "shy" => "­",
                "zwj" => "‍", "zwnj" => "‌", "ensp" => " ", "emsp" => " ", "thinsp" => " ",
                _ => null,
            };
        }
    }
}
