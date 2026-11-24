using System.Text;

namespace GpuCs.Text;

// Markdown in and out. The writer writes CommonMark with GitHub's strikethrough: what the editor holds reads
// back the same. Underline has no Markdown of its own, so it is written as <u>. The reader reads CommonMark's
// blocks and inlines the editor can hold, with GitHub's strikethrough and bare links. Headings become bold
// paragraphs; images become links to the image; tables and HTML blocks stay as text.
public sealed partial class RichTextState
{
    /// <summary>A document read from Markdown.</summary>
    public static RichTextState FromMarkdown(string markdown)
    {
        var state = new RichTextState(markdown.Length + 16);
        state.SetMarkdown(markdown);
        return state;
    }

    /// <summary>Replaces the document with one read from Markdown.</summary>
    public void SetMarkdown(ReadOnlySpan<char> markdown)
    {
        _length = 0;
        _linkCount = 0;
        _linkIds?.Clear();
        new MarkdownReader(this).Read(markdown);
        if (_length == 0 || _text[_length - 1] != BlockSeparator) AppendRaw(BlockSeparator, NewTerminator(RichBlockKind.Paragraph, 0));
        Reset();
    }

    /// <summary>Pastes Markdown over the selection as one step, as <see cref="PasteHtml"/> pastes HTML.</summary>
    public void PasteMarkdown(string markdown)
    {
        var fragment = new RichTextState(markdown.Length + 16);
        fragment.SetMarkdown(markdown);
        PasteFrom(fragment, 0, fragment.Length);
    }

    /// <summary>The document as Markdown.</summary>
    public string ToMarkdown() => WriteMarkdown(0, Length);

    /// <summary>The selection as Markdown, or "" when nothing is selected.</summary>
    public string SelectedMarkdown() => HasSelection ? WriteMarkdown(SelectionStart, SelectionEnd) : "";

    // Writing ------------------------------------------------------------------------------------------

    private string WriteMarkdown(int s, int e)
    {
        var sb = new StringBuilder((e - s) * 5 / 4 + 32);
        int b0 = BlockOf(s), b1 = BlockOf(e);
        Span<int> column = stackalloc int[MaxLevel + 2]; // where the content of an item at each level starts
        column[0] = 0;
        int depth = 0; // how many of column's levels hold
        int previous = -1; // the kind written last, -1 for none (or an empty paragraph between)
        for (int b = b0; b <= b1; b++)
        {
            int start = Math.Max(s, BlockStart(b)), end = Math.Min(e, _blockEnd[b]);
            RichBlock block = Block(b);
            if (block.Kind == RichBlockKind.Paragraph && start == end)
            {
                // Markdown has no empty paragraph; it still ends a list or a quote.
                if (previous >= 0) previous = -2;
                continue;
            }
            if (previous != -1)
            {
                bool list = block.IsList && previous is (int)RichBlockKind.Bullet or (int)RichBlockKind.Numbered;
                if (list) sb.Append('\n');
                else if (block.Kind == RichBlockKind.Quote && previous == (int)RichBlockKind.Quote) sb.Append("\n>\n");
                else sb.Append("\n\n");
            }
            if (!block.IsList || previous is not ((int)RichBlockKind.Bullet or (int)RichBlockKind.Numbered)) depth = 0;
            previous = (int)block.Kind;
            switch (block.Kind)
            {
                case RichBlockKind.Code:
                    WriteFence(sb, start, end);
                    break;
                case RichBlockKind.Heading1 or RichBlockKind.Heading2 or RichBlockKind.Heading3:
                {
                    sb.Append('#', block.HeadingLevel).Append(' ');
                    int from = sb.Length;
                    WriteMarkdownInline(sb, start, end, null, 0);
                    // A heading's last #s would read as its closing marks.
                    int run = sb.Length;
                    while (run > from && sb[run - 1] == '#') run--;
                    if (run < sb.Length && (run == from || sb[run - 1] != '\\')) sb.Insert(run, '\\');
                    break;
                }
                case RichBlockKind.Quote:
                    sb.Append("> ");
                    WriteMarkdownInline(sb, start, end, "> ", 0);
                    break;
                case RichBlockKind.Bullet or RichBlockKind.Numbered:
                {
                    int level = block.Level;
                    while (depth < level) { column[depth + 1] = column[depth] + 2; depth++; } // a level with no item above it
                    int indent = column[level];
                    sb.Append(' ', indent);
                    int marker;
                    if (block.Kind == RichBlockKind.Bullet) { sb.Append("- "); marker = 2; }
                    else
                    {
                        int before = sb.Length;
                        sb.Append(ListNumber(b)).Append(". ");
                        marker = sb.Length - before;
                    }
                    column[level + 1] = indent + marker;
                    depth = level + 1;
                    WriteMarkdownInline(sb, start, end, null, indent + marker);
                    break;
                }
                default:
                    WriteMarkdownInline(sb, start, end, null, 0);
                    break;
            }
        }
        return sb.ToString();
    }

    // A code block: a fence longer than any run of backticks in it.
    private void WriteFence(StringBuilder sb, int start, int end)
    {
        int longest = 0, run = 0;
        for (int i = start; i < end; i++)
        {
            run = _text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        int fence = Math.Max(3, longest + 1);
        sb.Append('`', fence).Append('\n');
        for (int i = start; i < end; i++) sb.Append(_text[i] == LineBreak ? '\n' : _text[i]);
        sb.Append('\n').Append('`', fence);
    }

    // The order marks open in, outermost first (a link goes outside them all, code inside).
    private static readonly RichMark[] MarkdownOrder = [RichMark.Bold, RichMark.Italic, RichMark.Strikethrough, RichMark.Underline, RichMark.Code];

    // One block's text, a line at a time: a line break is "\" at the end of a line, and the next line starts
    // with the quote's "> " or the item's indent.
    private void WriteMarkdownInline(StringBuilder sb, int s, int e, string? quote, int indent)
    {
        int line = s;
        for (int i = s; i <= e; i++)
        {
            if (i < e && _text[i] != LineBreak) continue;
            WriteMarkdownLine(sb, line, i);
            if (i == e) break;
            if (i == e - 1)
            {
                sb.Append("<br>"); // a "\" at the block's end would be text
                break;
            }
            sb.Append("\\\n");
            if (quote != null) sb.Append(quote);
            else sb.Append(' ', indent);
            line = i + 1;
        }
    }

    // What a character is written with: a space keeps only the marks (and link) of the nearest characters on
    // both sides of it, so marks open and close next to their text, where Markdown reads them.
    private uint MarkdownAttr(int i, int s, int e)
    {
        uint a = _attr[i] & (MarkBits | ~0u << LinkShift);
        if (_text[i] != ' ') return a;
        int l = i - 1, r = i + 1;
        while (l >= s && _text[l] == ' ') l--;
        while (r < e && _text[r] == ' ') r++;
        uint left = l >= s ? _attr[l] : 0, right = r < e ? _attr[r] : 0;
        uint marks = a & left & right & MarkBits;
        int link = LinkOf(a);
        if (link != LinkOf(left) || link != LinkOf(right)) link = 0;
        return marks | (uint)link << LinkShift;
    }

    private void WriteMarkdownLine(StringBuilder sb, int s, int e)
    {
        // The open marks, outermost first: 0 is the link, 1.. a mark in MarkdownOrder; negative when written as HTML.
        Span<int> open = stackalloc int[6];
        int count = 0, link = 0;
        uint marks = 0;
        int codeTicks = 0;
        bool codePad = false;
        for (int i = s; i <= e; i++)
        {
            uint a = i < e ? MarkdownAttr(i, s, e) : 0;
            int wantLink = LinkOf(a);
            uint wantMarks = a & MarkBits;
            if (wantLink != link || wantMarks != marks)
            {
                int keep = 0;
                for (; keep < count; keep++)
                {
                    int t = Math.Abs(open[keep]);
                    bool holds = t == 0 ? wantLink == link && link != 0 : (wantMarks & (uint)MarkdownOrder[t - 1]) != 0;
                    if (!holds) break;
                }
                for (int k = count - 1; k >= keep; k--)
                {
                    int t = Math.Abs(open[k]);
                    if (t == 0)
                    {
                        sb.Append("](");
                        WriteDestination(sb, _links[link - 1]!);
                        sb.Append(')');
                        link = 0;
                        continue;
                    }
                    RichMark m = MarkdownOrder[t - 1];
                    if (m == RichMark.Code) { if (codePad) sb.Append(' '); sb.Append('`', codeTicks); }
                    else sb.Append(open[k] < 0 || m == RichMark.Underline ? CloseTag(m) : Delimiter(m));
                    marks &= ~(uint)m;
                }
                count = keep;
                if (i == e) break;
                if (wantLink != 0 && link != wantLink)
                {
                    sb.Append('[');
                    open[count++] = 0;
                    link = wantLink;
                }
                for (int t = 0; t < MarkdownOrder.Length; t++)
                {
                    uint bit = (uint)MarkdownOrder[t];
                    if ((wantMarks & bit) == 0 || (marks & bit) != 0) continue;
                    RichMark m = MarkdownOrder[t];
                    int end = MarkRunEnd(i, e, s, bit);
                    if (m == RichMark.Code)
                    {
                        codeTicks = LongestTicks(i, end) + 1;
                        sb.Append('`', codeTicks);
                        codePad = _text[i] == '`' || _text[end - 1] == '`' || (_text[i] == ' ' && _text[end - 1] == ' ');
                        if (codePad) sb.Append(' ');
                        open[count++] = t + 1;
                    }
                    else if (m == RichMark.Underline || !Flanks(i, end, s, e) || (sb.Length > 0 && sb[^1] == Delimiter(m)[0]))
                    {
                        sb.Append(OpenTag(m));
                        open[count++] = -(t + 1);
                    }
                    else
                    {
                        sb.Append(Delimiter(m));
                        open[count++] = t + 1;
                    }
                    marks |= bit;
                }
            }
            if (i == e) break;
            char c = _text[i];
            if ((marks & (uint)RichMark.Code) != 0)
            {
                sb.Append(c);
                continue;
            }
            if (c == ' ' && (i == s || i == e - 1)) { sb.Append("&#32;"); continue; } // Markdown drops a line's edge spaces
            if (i == s && LineStartEscape(s)) { sb.Append('\\'); }
            EscapeMarkdown(sb, c, i, s, e);
        }
    }

    private static string Delimiter(RichMark m) => m switch
    {
        RichMark.Bold => "**",
        RichMark.Italic => "*",
        RichMark.Strikethrough => "~~",
        _ => "",
    };

    private static string OpenTag(RichMark m) => m switch
    {
        RichMark.Bold => "<b>",
        RichMark.Italic => "<i>",
        RichMark.Strikethrough => "<s>",
        _ => "<u>",
    };

    private static string CloseTag(RichMark m) => m switch
    {
        RichMark.Bold => "</b>",
        RichMark.Italic => "</i>",
        RichMark.Strikethrough => "</s>",
        _ => "</u>",
    };

    // Where the run of characters from i holding the mark bit ends, before e.
    private int MarkRunEnd(int i, int e, int s, uint bit)
    {
        int j = i;
        while (j < e && (MarkdownAttr(j, s, e) & bit) != 0) j++;
        return j;
    }

    private int LongestTicks(int s, int e)
    {
        int longest = 0, run = 0;
        for (int i = s; i < e; i++)
        {
            run = _text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        return longest;
    }

    // Whether "*" or "~~" around [i, end) would read as a mark: the opener must be left-flanking and the closer
    // right-flanking. Text that starts or ends with punctuation next to a letter isn't; it gets an HTML tag.
    private bool Flanks(int i, int end, int s, int e)
    {
        char before = i > s ? _text[i - 1] : ' ', first = _text[i], last = _text[end - 1], after = end < e ? _text[end] : ' ';
        if (char.IsWhiteSpace(first) || char.IsWhiteSpace(last)) return false;
        if (IsPunctuation(first) && !char.IsWhiteSpace(before) && !IsPunctuation(before)) return false;
        if (IsPunctuation(last) && !char.IsWhiteSpace(after) && !IsPunctuation(after)) return false;
        return true;
    }

    private static bool IsPunctuation(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    // A line that would read as a block's start: a heading, quote, list item, rule or fence.
    private bool LineStartEscape(int s)
    {
        // A number's "." or ")" is escaped where it is written.
        return _text[s] is '#' or '>' or '-' or '+' or '=' or '|';
    }

    private void EscapeMarkdown(StringBuilder sb, char c, int i, int s, int e)
    {
        switch (c)
        {
            case '\\' or '`' or '*' or '[' or ']' or '<' or '~':
                sb.Append('\\').Append(c);
                return;
            case '_':
            {
                bool inWord = i > s && i + 1 < e && char.IsLetterOrDigit(_text[i - 1]) && char.IsLetterOrDigit(_text[i + 1]);
                if (!inWord) sb.Append('\\');
                sb.Append(c);
                return;
            }
            case '&':
                if (i + 1 < e && (char.IsAsciiLetter(_text[i + 1]) || _text[i + 1] == '#')) sb.Append('\\');
                sb.Append(c);
                return;
            case ':' when i + 2 < e && _text[i + 1] == '/' && _text[i + 2] == '/' && (EndsWith(i, s, "http") || EndsWith(i, s, "https")):
                // An address in plain text would read as a link.
                sb.Append('\\').Append(c);
                return;
            case '.' or ')':
            {
                if (c == '.' && EndsWith(i, s, "www")) { sb.Append("\\."); return; } // "www." would read as a link
                // "1." or "1)" at a line's start would start a numbered item.
                int j = i - 1;
                while (j >= s && char.IsAsciiDigit(_text[j])) j--;
                if (j == s - 1 && i > s && i - s <= 9) sb.Append('\\');
                sb.Append(c);
                return;
            }
            case '!':
                if (i + 1 < e && _text[i + 1] == '[') sb.Append('\\');
                sb.Append(c);
                return;
            default:
                sb.Append(c);
                return;
        }
    }

    // Whether the text just before i is word, as a word of its own (case aside).
    private bool EndsWith(int i, int s, string word)
    {
        int at = i - word.Length;
        if (at < s || (at > s && char.IsLetterOrDigit(_text[at - 1]))) return false;
        return _text.AsSpan(at, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteDestination(StringBuilder sb, string address)
    {
        bool plain = address.Length > 0;
        foreach (char c in address)
            if (c is ' ' or '(' or ')' or '<' or '>' or '\\' || char.IsControl(c)) { plain = false; break; }
        if (plain)
        {
            sb.Append(address);
            return;
        }
        sb.Append('<');
        foreach (char c in address)
        {
            if (c is '<' or '>' or '\\') sb.Append('\\');
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        sb.Append('>');
    }
}
