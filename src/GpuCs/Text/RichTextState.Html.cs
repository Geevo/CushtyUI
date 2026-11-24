using System.Text;

namespace GpuCs.Text;

// HTML in and out, and plain text out. The reader is forgiving: it keeps the text of tags it doesn't know,
// drops scripts, styles and comments, decodes entities, and reads the inline styles browsers, webmail and
// word processors write (font-weight, font-style, text-decoration, monospace fonts, Word's list paragraphs).
public sealed partial class RichTextState
{
    /// <summary>A document read from HTML.</summary>
    public static RichTextState FromHtml(string html)
    {
        var state = new RichTextState(html.Length + 16);
        state.SetHtml(html);
        return state;
    }

    /// <summary>Replaces the document with one read from HTML.</summary>
    public void SetHtml(ReadOnlySpan<char> html)
    {
        _length = 0;
        _linkCount = 0;
        _linkIds?.Clear();
        new HtmlReader(this).Read(html);
        if (_length == 0 || _text[_length - 1] != BlockSeparator) AppendRaw(BlockSeparator, NewTerminator(RichBlockKind.Paragraph, 0));
        Reset();
    }

    /// <summary>
    /// Pastes HTML over the selection as one step: its blocks keep their kinds, and its last block joins the
    /// caret's (taking its kind when the caret's block was empty).
    /// </summary>
    public void PasteHtml(string html)
    {
        var fragment = new RichTextState(html.Length + 16);
        fragment.SetHtml(html);
        PasteFrom(fragment, 0, fragment.Length);
    }

    /// <summary>Pastes plain text over the selection as one step ('\n' starts a block like the caret's).</summary>
    public void Paste(ReadOnlySpan<char> text)
    {
        _coalesce = Coalesce.None;
        Insert(text);
        _coalesce = Coalesce.None;
        _group++;
    }

    // Inserts [s, e) of another document over the selection: one group of steps.
    private void PasteFrom(RichTextState from, int s, int e)
    {
        int n = e - s;
        EnsureScratch(n);
        for (int i = 0; i < n; i++)
        {
            char c = from._text[s + i];
            uint a = from._attr[s + i];
            if (c == BlockSeparator) a = NewTerminator(KindOf(a), LevelOf(a));
            else if (LinkOf(a) is var link and not 0) a = (a & MarkBits) | (uint)InternLink(from._links[link - 1]!) << LinkShift;
            _scratchChars[i] = c;
            _scratchAttrs[i] = a;
        }
        _scratchLength = n;
        int group = NextGroup();
        int target = BlockOf(SelectionStart);
        bool emptyTarget = !HasSelection && BlockStart(target) == _blockEnd[target];
        RichBlock last = from.Block(from.BlockOf(e));
        int st = SelectionStart, en = SelectionEnd;
        if (en > st)
        {
            CopyScratchAside();
            DeleteRange(st, en, group);
            RestoreScratch();
        }
        Replace(st, 0, group, Coalesce.None, caretAfter: st + n);
        int into = BlockOf(Caret);
        if (emptyTarget && Block(into) != last)
        {
            int t = _blockEnd[into], caret = Caret;
            EnsureScratch(1);
            _scratchChars[0] = BlockSeparator;
            _scratchAttrs[0] = WithBlock(_attr[t], last.Kind, last.Level);
            _scratchLength = 1;
            Replace(t, 1, group, Coalesce.None, caretAfter: caret);
        }
        _group++;
    }

    private void AppendRaw(char c, uint attr)
    {
        EnsureCapacity(_length + 1);
        _text[_length] = c;
        _attr[_length++] = attr;
    }

    // Writing ------------------------------------------------------------------------------------------

    /// <summary>The document as HTML (p, br, ul/ol/li, blockquote, pre, b, i, u, s, code, a href).</summary>
    public string ToHtml() => WriteHtml(0, Length);

    /// <summary>The selection as HTML, or "" when nothing is selected.</summary>
    public string SelectedHtml() => HasSelection ? WriteHtml(SelectionStart, SelectionEnd) : "";

    /// <summary>The document as plain text: blocks on their own lines, list items with "- " or "1. ", quotes with "> ".</summary>
    public string ToPlainText() => WritePlain(0, Length);

    /// <summary>The selection as plain text (as <see cref="ToPlainText"/>).</summary>
    public string SelectedText() => HasSelection ? WritePlain(SelectionStart, SelectionEnd) : "";

    private string WritePlain(int s, int e)
    {
        var sb = new StringBuilder(e - s + 16);
        int b0 = BlockOf(s), b1 = BlockOf(e);
        for (int b = b0; b <= b1; b++)
        {
            int start = Math.Max(s, BlockStart(b)), end = Math.Min(e, _blockEnd[b]);
            if (b > b0) sb.Append('\n');
            RichBlock block = Block(b);
            string prefix = PlainPrefix(b, block);
            sb.Append(prefix);
            for (int i = start; i < end; i++)
            {
                char c = _text[i];
                if (c == LineBreak)
                {
                    sb.Append('\n');
                    if (block.Kind == RichBlockKind.Quote) sb.Append("> ");
                    else if (block.IsList) sb.Append(' ', prefix.Length);
                }
                else sb.Append(c == ' ' ? ' ' : c);
            }
        }
        return sb.ToString();
    }

    private string PlainPrefix(int b, RichBlock block) => block.Kind switch
    {
        RichBlockKind.Bullet => new string(' ', block.Level * 2) + "- ",
        RichBlockKind.Numbered => new string(' ', block.Level * 3) + ListNumber(b).ToString(CultureInfo) + ". ",
        RichBlockKind.Quote => "> ",
        _ => "",
    };

    private static readonly System.Globalization.CultureInfo CultureInfo = System.Globalization.CultureInfo.InvariantCulture;

    private string WriteHtml(int s, int e)
    {
        var sb = new StringBuilder((e - s) * 2 + 32);
        int b0 = BlockOf(s), b1 = BlockOf(e);
        Span<RichBlockKind> lists = stackalloc RichBlockKind[MaxLevel + 1];
        int depth = 0;
        bool quote = false;
        for (int b = b0; b <= b1; b++)
        {
            int start = Math.Max(s, BlockStart(b)), end = Math.Min(e, _blockEnd[b]);
            RichBlock block = Block(b);
            if (block.IsList)
            {
                if (quote) { sb.Append("</blockquote>"); quote = false; }
                int want = block.Level + 1;
                while (depth > want) { sb.Append("</li>").Append(lists[depth - 1] == RichBlockKind.Numbered ? "</ol>" : "</ul>"); depth--; }
                if (depth == want && lists[depth - 1] != block.Kind) { sb.Append("</li>").Append(lists[depth - 1] == RichBlockKind.Numbered ? "</ol>" : "</ul>"); depth--; }
                if (depth == want) sb.Append("</li>");
                while (depth < want)
                {
                    lists[depth] = depth == want - 1 ? block.Kind : RichBlockKind.Bullet;
                    sb.Append(lists[depth] == RichBlockKind.Numbered ? "<ol>" : "<ul>");
                    depth++;
                    if (depth < want) sb.Append("<li>");
                }
                sb.Append("<li>");
                WriteInline(sb, start, end, emptyBreak: false);
                if (start < end && _text[end - 1] == LineBreak) sb.Append("<br>");
                continue;
            }
            while (depth > 0) { sb.Append("</li>").Append(lists[depth - 1] == RichBlockKind.Numbered ? "</ol>" : "</ul>"); depth--; }
            if (block.Kind == RichBlockKind.Quote && !quote) { sb.Append("<blockquote>"); quote = true; }
            else if (block.Kind != RichBlockKind.Quote && quote) { sb.Append("</blockquote>"); quote = false; }
            if (block.Kind == RichBlockKind.Code)
            {
                sb.Append("<pre>");
                if (start < end && _text[start] == LineBreak) sb.Append('\n'); // a reader skips the first newline
                WriteInline(sb, start, end, emptyBreak: false, pre: true);
                sb.Append("</pre>");
            }
            else if (block.IsHeading)
            {
                char n = (char)('0' + block.HeadingLevel);
                sb.Append("<h").Append(n).Append('>');
                WriteInline(sb, start, end, emptyBreak: true);
                if (start < end && _text[end - 1] == LineBreak) sb.Append("<br>");
                sb.Append("</h").Append(n).Append('>');
            }
            else
            {
                sb.Append("<p>");
                WriteInline(sb, start, end, emptyBreak: true);
                if (start < end && _text[end - 1] == LineBreak) sb.Append("<br>"); // a last <br> shows nothing
                sb.Append("</p>");
            }
        }
        while (depth > 0) { sb.Append("</li>").Append(lists[depth - 1] == RichBlockKind.Numbered ? "</ol>" : "</ul>"); depth--; }
        if (quote) sb.Append("</blockquote>");
        return sb.ToString();
    }

    // Tags in nesting order, outermost first: a link, then b, i, u, s, code.
    private static readonly string[] OpenTags = ["<b>", "<i>", "<u>", "<s>", "<code>"];
    private static readonly string[] CloseTags = ["</b>", "</i>", "</u>", "</s>", "</code>"];

    private void WriteInline(StringBuilder sb, int s, int e, bool emptyBreak, bool pre = false)
    {
        if (s >= e)
        {
            if (emptyBreak) sb.Append("<br>");
            return;
        }
        // The open tags, outermost first: 0 = link, 1.. = marks in OpenTags order.
        Span<int> open = stackalloc int[6];
        int count = 0, link = 0;
        uint marks = 0;
        for (int i = s; i <= e; i++)
        {
            uint a = i < e ? _attr[i] : 0;
            int wantLink = i < e ? LinkOf(a) : 0;
            uint wantMarks = i < e ? a & MarkBits : 0;
            if (pre) wantMarks &= ~(uint)RichMark.Code; // a code block is code already
            if (wantLink != link || wantMarks != marks)
            {
                // Close from the innermost down to the first tag that no longer holds.
                int keep = 0;
                for (; keep < count; keep++)
                {
                    int t = open[keep];
                    bool holds = t == 0 ? wantLink == link && link != 0 : (wantMarks & 1u << (t - 1)) != 0;
                    if (!holds) break;
                }
                for (int k = count - 1; k >= keep; k--)
                {
                    int t = open[k];
                    sb.Append(t == 0 ? "</a>" : CloseTags[t - 1]);
                    if (t == 0) link = 0;
                    else marks &= ~(1u << (t - 1));
                }
                count = keep;
                if (i == e) break;
                if (wantLink != 0 && link != wantLink)
                {
                    sb.Append("<a href=\"");
                    Escape(sb, _links[wantLink - 1], attribute: true);
                    sb.Append("\">");
                    open[count++] = 0;
                    link = wantLink;
                }
                for (int t = 0; t < 5; t++)
                {
                    uint bit = 1u << t;
                    if ((wantMarks & bit) == 0 || (marks & bit) != 0) continue;
                    sb.Append(OpenTags[t]);
                    open[count++] = t + 1;
                    marks |= bit;
                }
            }
            if (i == e) break;
            char c = _text[i];
            if (c == LineBreak) sb.Append(pre ? "\n" : "<br>");
            else if (c == ' ' && !pre && (i == s || i == e - 1 || _text[i - 1] is ' ' or LineBreak || _text[i + 1] == LineBreak))
                sb.Append("&nbsp;"); // a space HTML would collapse
            else Escape(sb, c);
        }
    }

    private static void Escape(StringBuilder sb, string? s, bool attribute)
    {
        if (s == null) return;
        foreach (char c in s)
        {
            if (attribute && c == '"') sb.Append("&quot;");
            else Escape(sb, c);
        }
    }

    private static void Escape(StringBuilder sb, char c)
    {
        switch (c)
        {
            case '&': sb.Append("&amp;"); break;
            case '<': sb.Append("&lt;"); break;
            case '>': sb.Append("&gt;"); break;
            case ' ': sb.Append("&nbsp;"); break;
            default: sb.Append(c); break;
        }
    }

    // Numbers --------------------------------------------------------------------------------------------

    private int[] _numbers = new int[16];
    private int _numbersVersion = -1;

    /// <summary>
    /// The number a numbered item shows: items count up at their level; a block outside a list, or a bullet at
    /// the same level, starts the count again, and so does going back out to a shallower level for the deeper ones.
    /// </summary>
    public int ListNumber(int b)
    {
        if (_numbersVersion != TextVersion || _numbers.Length < _blockCount) Number();
        return _numbers[b];
    }

    private void Number()
    {
        if (_numbers.Length < _blockCount) Array.Resize(ref _numbers, Math.Max(_blockCount, _numbers.Length * 2));
        Span<int> count = stackalloc int[MaxLevel + 1];
        count.Clear();
        for (int b = 0; b < _blockCount; b++)
        {
            RichBlock block = Block(b);
            if (!block.IsList)
            {
                count.Clear();
                _numbers[b] = 0;
                continue;
            }
            for (int l = block.Level + 1; l <= MaxLevel; l++) count[l] = 0;
            if (block.Kind == RichBlockKind.Numbered) _numbers[b] = ++count[block.Level];
            else
            {
                count[block.Level] = 0;
                _numbers[b] = 0;
            }
        }
        _numbersVersion = TextVersion;
    }
}
