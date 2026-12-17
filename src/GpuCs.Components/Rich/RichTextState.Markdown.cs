using System.Runtime.CompilerServices;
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

    // A part of a larger document, read with the definitions found across all of it.
    internal static RichTextState FromMarkdown(string markdown, Dictionary<string, string>? references)
    {
        var state = new RichTextState(markdown.Length + 16);
        state.SetMarkdown(markdown, references);
        return state;
    }

    // Where a part of a larger document's prose may be cut, each piece read on its own reading as the whole does.
    internal static void FindChunkStarts(ReadOnlySpan<char> markdown, List<int> starts) =>
        MarkdownReader.FindChunkStarts(markdown, starts);

    // The reference definitions in a whole document, label (normalised) to address, or null for none.
    internal static Dictionary<string, string>? FindReferences(string markdown)
    {
        if (!markdown.Contains("]:", StringComparison.Ordinal))
        {
            return null;
        }

        var reader = new MarkdownReader(new RichTextState(16));
        return reader.FindDefinitions(markdown);
    }

    /// <summary>Replaces the document with one read from Markdown.</summary>
    public void SetMarkdown(ReadOnlySpan<char> markdown) => SetMarkdown(markdown, null);

    private void SetMarkdown(ReadOnlySpan<char> markdown, Dictionary<string, string>? references)
    {
        _length = 0;
        _linkCount = 0;
        _linkIds?.Clear();
        new MarkdownReader(this, references).Read(markdown);
        if (_length == 0 || _text[_length - 1] != BlockSeparator)
        {
            AppendRaw(BlockSeparator, NewTerminator(RichBlockKind.Paragraph, 0));
        }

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

    private string WriteMarkdown(int rangeStart, int rangeEnd)
    {
        var markdown = new StringBuilder((rangeEnd - rangeStart) * 5 / 4 + 32);
        int firstBlock = BlockOf(rangeStart), lastBlock = BlockOf(rangeEnd);
        Span<int> column = stackalloc int[MaxLevel + 2]; // where the content of an item at each level starts
        column[0] = 0;
        int depth = 0; // how many of column's levels hold
        int previous = -1; // the kind written last, -1 for none (or an empty paragraph between)
        for (int blockIndex = firstBlock; blockIndex <= lastBlock; blockIndex++)
        {
            int start = Math.Max(rangeStart, BlockStart(blockIndex)), end = Math.Min(rangeEnd, _blockEnd[blockIndex]);
            RichBlock block = Block(blockIndex);
            if (block.Kind == RichBlockKind.Paragraph && start == end)
            {
                // Markdown has no empty paragraph; it still ends a list or a quote.
                if (previous >= 0)
                {
                    previous = -2;
                }

                continue;
            }

            if (previous != -1)
            {
                bool list = block.IsList && previous >= 0 && RichBlock.IsListKind((RichBlockKind)previous);
                if (list)
                {
                    markdown.Append('\n');
                }
                else if (block.Kind == RichBlockKind.Quote && previous == (int)RichBlockKind.Quote)
                {
                    markdown.Append("\n>\n");
                }
                else
                {
                    markdown.Append("\n\n");
                }
            }

            if (!block.IsList || previous < 0 || !RichBlock.IsListKind((RichBlockKind)previous))
            {
                depth = 0;
            }

            previous = (int)block.Kind;
            switch (block.Kind)
            {
                case RichBlockKind.Code:
                    WriteFence(markdown, start, end);
                    break;
                case RichBlockKind.Heading1 or RichBlockKind.Heading2 or RichBlockKind.Heading3
                    or RichBlockKind.Heading4 or RichBlockKind.Heading5 or RichBlockKind.Heading6:
                    {
                        markdown.Append('#', block.HeadingLevel).Append(' ');
                        int from = markdown.Length;
                        WriteMarkdownInline(markdown, start, end, null, 0);
                        // A heading's last #s would read as its closing marks.
                        int run = markdown.Length;
                        while (run > from && markdown[run - 1] == '#')
                        {
                            run--;
                        }

                        if (run < markdown.Length && (run == from || markdown[run - 1] != '\\'))
                        {
                            markdown.Insert(run, '\\');
                        }

                        break;
                    }
                case RichBlockKind.Quote:
                    markdown.Append("> ");
                    WriteMarkdownInline(markdown, start, end, "> ", 0);
                    break;
                case RichBlockKind.Rule:
                    markdown.Append("---");
                    break;
                case RichBlockKind.Bullet or RichBlockKind.Numbered or RichBlockKind.Task or RichBlockKind.TaskDone:
                    {
                        int level = block.Level;
                        while (depth < level)
                        {
                            // a level with no item above it
                            column[depth + 1] = column[depth] + 2;
                            depth++;
                        }

                        int indent = column[level];
                        markdown.Append(' ', indent);
                        int marker;
                        if (block.Kind == RichBlockKind.Bullet)
                        {
                            markdown.Append("- ");
                            marker = 2;
                        }
                        else if (block.IsTask)
                        {
                            markdown.Append(block.Kind == RichBlockKind.TaskDone ? "- [x] " : "- [ ] ");
                            marker = 2; // the item's lines go on under its box
                        }
                        else
                        {
                            int before = markdown.Length;
                            markdown.Append(ListNumber(blockIndex)).Append(". ");
                            marker = markdown.Length - before;
                        }

                        column[level + 1] = indent + marker;
                        depth = level + 1;
                        WriteMarkdownInline(markdown, start, end, null, indent + marker);
                        break;
                    }
                default:
                    WriteMarkdownInline(markdown, start, end, null, 0);
                    break;
            }
        }

        return markdown.ToString();
    }

    // A code block: a fence longer than any run of backticks in it.
    private void WriteFence(StringBuilder markdown, int start, int end)
    {
        int longest = 0, run = 0;
        for (int i = start; i < end; i++)
        {
            run = _text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        int fence = Math.Max(3, longest + 1);
        markdown.Append('`', fence).Append('\n');
        for (int i = start; i < end; i++)
        {
            markdown.Append(_text[i] == LineBreak ? '\n' : _text[i]);
        }

        markdown.Append('\n').Append('`', fence);
    }

    // The order marks open in, outermost first (a link goes outside them all, code inside).
    private static readonly RichMark[] MarkdownOrder =
        [RichMark.Bold, RichMark.Italic, RichMark.Strikethrough, RichMark.Underline, RichMark.Code];

    // One block's text, a line at a time: a line break is "\" at the end of a line, and the next line starts
    // with the quote's "> " or the item's indent.
    private void WriteMarkdownInline(StringBuilder markdown, int rangeStart, int rangeEnd, string? quote, int indent)
    {
        int line = rangeStart;
        for (int i = rangeStart; i <= rangeEnd; i++)
        {
            if (i < rangeEnd && _text[i] != LineBreak)
            {
                continue;
            }

            WriteMarkdownLine(markdown, line, i);
            if (i == rangeEnd)
            {
                break;
            }

            if (i == rangeEnd - 1)
            {
                markdown.Append("<br>"); // a "\" at the block's end would be text
                break;
            }

            markdown.Append("\\\n");
            if (quote != null)
            {
                markdown.Append(quote);
            }
            else
            {
                markdown.Append(' ', indent);
            }

            line = i + 1;
        }
    }

    // What a character is written with: a space keeps only the marks (and link) of the nearest characters on
    // both sides of it, so marks open and close next to their text, where Markdown reads them.
    private uint MarkdownAttr(int index, int lineStart, int lineEnd)
    {
        uint attr = _attr[index] & (MarkBits | ~0u << LinkShift);
        if (_text[index] != ' ')
        {
            return attr;
        }

        int before = index - 1, after = index + 1;
        while (before >= lineStart && _text[before] == ' ')
        {
            before--;
        }

        while (after < lineEnd && _text[after] == ' ')
        {
            after++;
        }

        uint left = before >= lineStart ? _attr[before] : 0, right = after < lineEnd ? _attr[after] : 0;
        uint marks = attr & left & right & MarkBits;
        int link = LinkOf(attr);
        if (link != LinkOf(left) || link != LinkOf(right))
        {
            link = 0;
        }

        return marks | (uint)link << LinkShift;
    }

    // The marks open as a line is written, outermost first: 0 is the link, 1.. a mark in MarkdownOrder; negative when
    // written as HTML. A code span's run of backticks, and whether a space pads it inside.
    private ref struct OpenMarks
    {
        public Span<int> Open;
        public int Count;
        public int Link;
        public uint Marks;
        public int CodeTicks;
        public bool CodePad;
    }

    private void WriteMarkdownLine(StringBuilder markdown, int lineStart, int lineEnd)
    {
        var state = new OpenMarks { Open = stackalloc int[6] };
        for (int i = lineStart; i <= lineEnd; i++)
        {
            uint attr = i < lineEnd ? MarkdownAttr(i, lineStart, lineEnd) : 0;
            int wantLink = LinkOf(attr);
            uint wantMarks = attr & MarkBits;
            if (wantLink != state.Link || wantMarks != state.Marks)
            {
                CloseMarks(markdown, ref state, wantLink, wantMarks);
                if (i == lineEnd)
                {
                    break;
                }

                OpenMarksAt(markdown, ref state, i, lineStart, lineEnd, wantLink, wantMarks);
            }

            if (i == lineEnd)
            {
                break;
            }

            WriteCharacter(markdown, i, lineStart, lineEnd, inCode: (state.Marks & (uint)RichMark.Code) != 0);
        }
    }

    // Closes, innermost first, the marks open that don't hold on, and every one inside them.
    private void CloseMarks(StringBuilder markdown, ref OpenMarks state, int wantLink, uint wantMarks)
    {
        int keep = 0;
        for (; keep < state.Count; keep++)
        {
            int tag = Math.Abs(state.Open[keep]);
            bool holds = tag == 0
                ? wantLink == state.Link && state.Link != 0
                : (wantMarks & (uint)MarkdownOrder[tag - 1]) != 0;
            if (!holds)
            {
                break;
            }
        }

        for (int j = state.Count - 1; j >= keep; j--)
        {
            int tag = Math.Abs(state.Open[j]);
            if (tag == 0)
            {
                markdown.Append("](");
                WriteDestination(markdown, _links[state.Link - 1]!);
                markdown.Append(')');
                state.Link = 0;
                continue;
            }

            RichMark mark = MarkdownOrder[tag - 1];
            if (mark == RichMark.Code)
            {
                if (state.CodePad)
                {
                    markdown.Append(' ');
                }

                markdown.Append('`', state.CodeTicks);
            }
            else
            {
                markdown.Append(state.Open[j] < 0 || mark == RichMark.Underline ? CloseTag(mark) : Delimiter(mark));
            }

            state.Marks &= ~(uint)mark;
        }

        state.Count = keep;
    }

    // Opens at i the link and marks wanted that aren't open: a code span in enough backticks, a mark that can't be
    // written as a delimiter there as its HTML tag.
    private void OpenMarksAt(
        StringBuilder markdown, ref OpenMarks state, int i, int lineStart, int lineEnd, int wantLink, uint wantMarks)
    {
        if (wantLink != 0 && state.Link != wantLink)
        {
            markdown.Append('[');
            state.Open[state.Count++] = 0;
            state.Link = wantLink;
        }

        for (int tag = 0; tag < MarkdownOrder.Length; tag++)
        {
            uint bit = (uint)MarkdownOrder[tag];
            if ((wantMarks & bit) == 0 || (state.Marks & bit) != 0)
            {
                continue;
            }

            RichMark mark = MarkdownOrder[tag];
            int end = MarkRunEnd(i, lineEnd, lineStart, bit);
            if (mark == RichMark.Code)
            {
                state.CodeTicks = LongestTicks(i, end) + 1;
                markdown.Append('`', state.CodeTicks);
                state.CodePad = _text[i] == '`'
                    || _text[end - 1] == '`'
                    || (_text[i] == ' ' && _text[end - 1] == ' ');
                if (state.CodePad)
                {
                    markdown.Append(' ');
                }

                state.Open[state.Count++] = tag + 1;
            }
            else if (mark == RichMark.Underline
                || !Flanks(i, end, lineStart, lineEnd)
                || (markdown.Length > 0 && markdown[^1] == Delimiter(mark)[0]))
            {
                markdown.Append(OpenTag(mark));
                state.Open[state.Count++] = -(tag + 1);
            }
            else
            {
                markdown.Append(Delimiter(mark));
                state.Open[state.Count++] = tag + 1;
            }

            state.Marks |= bit;
        }
    }

    // A character as Markdown: as itself in code, a line's edge space as an entity, else escaped where it would
    // read as syntax.
    // Inlined: a call a character made writing Markdown 7% slower in a NativeAOT build.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteCharacter(StringBuilder markdown, int i, int lineStart, int lineEnd, bool inCode)
    {
        char character = _text[i];
        if (inCode)
        {
            markdown.Append(character);
            return;
        }

        if (character == ' ' && (i == lineStart || i == lineEnd - 1))
        {
            // Markdown drops a line's edge spaces
            markdown.Append("&#32;");
            return;
        }

        if (i == lineStart && LineStartEscape(lineStart))
        {
            markdown.Append('\\');
        }

        EscapeMarkdown(markdown, character, i, lineStart, lineEnd);
    }

    private static string Delimiter(RichMark mark) => mark switch
    {
        RichMark.Bold => "**",
        RichMark.Italic => "*",
        RichMark.Strikethrough => "~~",
        _ => "",
    };

    private static string OpenTag(RichMark mark) => mark switch
    {
        RichMark.Bold => "<b>",
        RichMark.Italic => "<i>",
        RichMark.Strikethrough => "<s>",
        _ => "<u>",
    };

    private static string CloseTag(RichMark mark) => mark switch
    {
        RichMark.Bold => "</b>",
        RichMark.Italic => "</i>",
        RichMark.Strikethrough => "</s>",
        _ => "</u>",
    };

    // Where the run of characters from i holding the mark bit ends, before e.
    private int MarkRunEnd(int index, int lineEnd, int lineStart, uint bit)
    {
        int runEnd = index;
        while (runEnd < lineEnd && (MarkdownAttr(runEnd, lineStart, lineEnd) & bit) != 0)
        {
            runEnd++;
        }

        return runEnd;
    }

    private int LongestTicks(int start, int end)
    {
        int longest = 0, run = 0;
        for (int i = start; i < end; i++)
        {
            run = _text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // Whether "*" or "~~" around [i, end) would read as a mark: the opener must be left-flanking and the closer
    // right-flanking. Text that starts or ends with punctuation next to a letter isn't; it gets an HTML tag.
    private bool Flanks(int index, int end, int lineStart, int lineEnd)
    {
        char before = index > lineStart ? _text[index - 1] : ' ';
        char first = _text[index];
        char last = _text[end - 1];
        char after = end < lineEnd ? _text[end] : ' ';
        if (char.IsWhiteSpace(first) || char.IsWhiteSpace(last))
        {
            return false;
        }

        if (IsPunctuation(first) && !char.IsWhiteSpace(before) && !IsPunctuation(before))
        {
            return false;
        }

        if (IsPunctuation(last) && !char.IsWhiteSpace(after) && !IsPunctuation(after))
        {
            return false;
        }

        return true;
    }

    private static bool IsPunctuation(char character) => char.IsPunctuation(character) || char.IsSymbol(character);

    // A line that would read as a block's start: a heading, quote, list item, rule or fence.
    private bool LineStartEscape(int lineStart)
    {
        // A number's "." or ")" is escaped where it is written.
        return _text[lineStart] is '#' or '>' or '-' or '+' or '=' or '|';
    }

    private void EscapeMarkdown(StringBuilder markdown, char character, int index, int lineStart, int lineEnd)
    {
        switch (character)
        {
            case '\\' or '`' or '*' or '[' or ']' or '<' or '~':
                markdown.Append('\\').Append(character);
                return;
            case '_':
                {
                    bool inWord = index > lineStart
                        && index + 1 < lineEnd
                        && char.IsLetterOrDigit(_text[index - 1])
                        && char.IsLetterOrDigit(_text[index + 1]);
                    if (!inWord)
                    {
                        markdown.Append('\\');
                    }

                    markdown.Append(character);
                    return;
                }
            case '&':
                if (index + 1 < lineEnd && (char.IsAsciiLetter(_text[index + 1]) || _text[index + 1] == '#'))
                {
                    markdown.Append('\\');
                }

                markdown.Append(character);
                return;
            case ':' when index + 2 < lineEnd
                && _text[index + 1] == '/'
                && _text[index + 2] == '/'
                && (EndsWith(index, lineStart, "http") || EndsWith(index, lineStart, "https")):
                // An address in plain text would read as a link.
                markdown.Append('\\').Append(character);
                return;
            case '.' or ')':
                {
                    if (character == '.' && EndsWith(index, lineStart, "www"))
                    {
                        // "www." would read as a link
                        markdown.Append("\\.");
                        return;
                    }
                    // "1." or "1)" at a line's start would start a numbered item.
                    int digit = index - 1;
                    while (digit >= lineStart && char.IsAsciiDigit(_text[digit]))
                    {
                        digit--;
                    }

                    if (digit == lineStart - 1 && index > lineStart && index - lineStart <= 9)
                    {
                        markdown.Append('\\');
                    }

                    markdown.Append(character);
                    return;
                }
            case '!':
                if (index + 1 < lineEnd && _text[index + 1] == '[')
                {
                    markdown.Append('\\');
                }

                markdown.Append(character);
                return;
            default:
                markdown.Append(character);
                return;
        }
    }

    // Whether the text just before i is word, as a word of its own (case aside).
    private bool EndsWith(int index, int lineStart, string word)
    {
        int at = index - word.Length;
        if (at < lineStart || (at > lineStart && char.IsLetterOrDigit(_text[at - 1])))
        {
            return false;
        }

        return _text.AsSpan(at, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteDestination(StringBuilder markdown, string address)
    {
        bool plain = address.Length > 0;
        foreach (char character in address)
        {
            if (character is ' ' or '(' or ')' or '<' or '>' or '\\' || char.IsControl(character))
            {
                plain = false;
                break;
            }
        }

        if (!plain)
        {
            markdown.Append('<');
        }

        for (int i = 0; i < address.Length; i++)
        {
            // An "&" that starts an entity, as in "R&amp;D", is escaped: read back, it would be the character it names.
            char character = address[i];
            bool entity = character == '&' && HtmlReader.Entity(address.AsSpan(i), out _) != null;
            if (character is '<' or '>' or '\\' || entity)
            {
                markdown.Append('\\');
            }

            markdown.Append(char.IsControl(character) ? ' ' : character);
        }

        if (!plain)
        {
            markdown.Append('>');
        }
    }
}
