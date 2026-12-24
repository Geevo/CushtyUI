using System.Text;

namespace CushtyUI.Text;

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
        if (_length == 0 || _text[_length - 1] != BlockSeparator)
        {
            AppendRaw(BlockSeparator, NewTerminator(RichBlockKind.Paragraph, 0));
        }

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

    /// <inheritdoc/>
    protected override bool OnPasteHtml(string html)
    {
        PasteHtml(html);
        return true;
    }

    /// <summary>Pastes plain text over the selection as one step ('\n' starts a block like the caret's).</summary>
    public override void Paste(ReadOnlySpan<char> text)
    {
        _coalesce = Coalesce.None;
        Insert(text);
        _coalesce = Coalesce.None;
        _group++;
    }

    // Inserts [fromStart, fromEnd) of another document over the selection: one group of steps.
    private void PasteFrom(RichTextState from, int fromStart, int fromEnd)
    {
        int length = fromEnd - fromStart;
        EnsureScratch(length);
        for (int i = 0; i < length; i++)
        {
            char character = from._text[fromStart + i];
            uint attr = from._attr[fromStart + i];
            if (character == BlockSeparator)
            {
                attr = NewTerminator(KindOf(attr), LevelOf(attr));
            }
            else if (LinkOf(attr) is var link and not 0)
            {
                attr = (attr & MarkBits) | (uint)InternLink(from._links[link - 1]!) << LinkShift;
            }

            _scratchChars[i] = character;
            _scratchAttrs[i] = attr;
        }

        _scratchLength = length;
        int group = NextGroup();
        int target = BlockOf(SelectionStart);
        bool emptyTarget = !HasSelection && BlockStart(target) == _blockEnd[target];
        RichBlock last = from.Block(from.BlockOf(fromEnd));
        int selectionStart = SelectionStart, selectionEnd = SelectionEnd;
        if (selectionEnd > selectionStart)
        {
            CopyScratchAside();
            DeleteRange(selectionStart, selectionEnd, group);
            RestoreScratch();
        }

        Replace(selectionStart, 0, group, Coalesce.None, caretAfter: selectionStart + length);
        int into = BlockOf(Caret);
        if (emptyTarget && Block(into) != last)
        {
            int terminator = _blockEnd[into], caret = Caret;
            EnsureScratch(1);
            _scratchChars[0] = BlockSeparator;
            _scratchAttrs[0] = WithBlock(_attr[terminator], last.Kind, last.Level);
            _scratchLength = 1;
            Replace(terminator, 1, group, Coalesce.None, caretAfter: caret);
        }

        _group++;
    }

    private void AppendRaw(char character, uint attr)
    {
        EnsureCapacity(_length + 1);
        _text[_length] = character;
        _attr[_length++] = attr;
    }

    // Writing ------------------------------------------------------------------------------------------

    /// <summary>The document as HTML (p, br, ul/ol/li, blockquote, pre, b, i, u, s, code, a href).</summary>
    public string ToHtml() => WriteHtml(0, Length);

    /// <summary>The selection as HTML, or "" when nothing is selected.</summary>
    public override string SelectedHtml() => HasSelection ? WriteHtml(SelectionStart, SelectionEnd) : "";

    /// <summary>
    /// The document as plain text: blocks on their own lines, list items with "- " or "1. ", quotes with "> ".
    /// </summary>
    public string ToPlainText() => WritePlain(0, Length);

    /// <summary>The selection as plain text (as <see cref="ToPlainText"/>).</summary>
    public override string SelectedText() => HasSelection ? WritePlain(SelectionStart, SelectionEnd) : "";

    /// <summary>
    /// The selection as plain text into <paramref name="buffer"/> (grown if needed), its length: as
    /// <see cref="SelectedText()"/>, with nothing allocated once the buffer and this editor's own are big enough.
    /// </summary>
    public override int SelectedText(ref char[] buffer)
    {
        if (!HasSelection)
        {
            return 0;
        }

        StringBuilder plain = WritePlainInto(SelectionStart, SelectionEnd);
        if (buffer.Length < plain.Length)
        {
            buffer = new char[Math.Max(buffer.Length * 2, plain.Length)];
        }

        plain.CopyTo(0, buffer, plain.Length);
        return plain.Length;
    }

    private StringBuilder? _plain;

    private string WritePlain(int rangeStart, int rangeEnd) => WritePlainInto(rangeStart, rangeEnd).ToString();

    // The range as plain text, in a builder this editor keeps: lists' markers and quotes' "> " written out.
    private StringBuilder WritePlainInto(int rangeStart, int rangeEnd)
    {
        StringBuilder plain = _plain ??= new StringBuilder(rangeEnd - rangeStart + 16);
        plain.Clear();
        int firstBlock = BlockOf(rangeStart), lastBlock = BlockOf(rangeEnd);
        for (int blockIndex = firstBlock; blockIndex <= lastBlock; blockIndex++)
        {
            int start = Math.Max(rangeStart, BlockStart(blockIndex)), end = Math.Min(rangeEnd, _blockEnd[blockIndex]);
            if (blockIndex > firstBlock)
            {
                plain.Append('\n');
            }

            RichBlock block = Block(blockIndex);
            int prefixStart = plain.Length;
            AppendPlainPrefix(plain, blockIndex, block);
            int prefixLength = plain.Length - prefixStart;
            for (int i = start; i < end; i++)
            {
                char character = _text[i];
                if (character == LineBreak)
                {
                    plain.Append('\n');
                    if (block.Kind == RichBlockKind.Quote)
                    {
                        plain.Append("> ");
                    }
                    else if (block.IsList)
                    {
                        plain.Append(' ', prefixLength);
                    }
                }
                else
                {
                    plain.Append(character == '\u00A0' ? ' ' : character);
                }
            }
        }

        return plain;
    }

    private void AppendPlainPrefix(StringBuilder plain, int blockIndex, RichBlock block)
    {
        switch (block.Kind)
        {
            case RichBlockKind.Bullet:
                plain.Append(' ', block.Level * 2).Append("- ");
                break;
            case RichBlockKind.Numbered:
                plain.Append(' ', block.Level * 3);
                plain.Append(CultureInfo, $"{ListNumber(blockIndex)}");
                plain.Append(". ");
                break;
            case RichBlockKind.Task or RichBlockKind.TaskDone:
                plain.Append(' ', block.Level * 2).Append(block.Kind == RichBlockKind.TaskDone ? "- [x] " : "- [ ] ");
                break;
            case RichBlockKind.Quote:
                plain.Append("> ");
                break;
            case RichBlockKind.Rule:
                plain.Append("---");
                break;
        }
    }

    // The list a kind of item goes in: a numbered one, or a bulleted one (tasks too).
    private static RichBlockKind ListTag(RichBlockKind kind) =>
        kind == RichBlockKind.Numbered ? RichBlockKind.Numbered : RichBlockKind.Bullet;

    private static readonly System.Globalization.CultureInfo CultureInfo =
        System.Globalization.CultureInfo.InvariantCulture;

    private string WriteHtml(int rangeStart, int rangeEnd)
    {
        var html = new StringBuilder((rangeEnd - rangeStart) * 2 + 32);
        int firstBlock = BlockOf(rangeStart), lastBlock = BlockOf(rangeEnd);
        Span<RichBlockKind> lists = stackalloc RichBlockKind[MaxLevel + 1];
        int depth = 0;
        bool quote = false;
        for (int blockIndex = firstBlock; blockIndex <= lastBlock; blockIndex++)
        {
            int start = Math.Max(rangeStart, BlockStart(blockIndex)), end = Math.Min(rangeEnd, _blockEnd[blockIndex]);
            RichBlock block = Block(blockIndex);
            if (block.IsList)
            {
                if (quote)
                {
                    html.Append("</blockquote>");
                    quote = false;
                }

                WriteListItem(html, block, start, end, lists, ref depth);
                continue;
            }

            CloseLists(html, lists, ref depth, 0);
            if (block.Kind == RichBlockKind.Quote && !quote)
            {
                html.Append("<blockquote>");
                quote = true;
            }
            else if (block.Kind != RichBlockKind.Quote && quote)
            {
                html.Append("</blockquote>");
                quote = false;
            }

            WriteBlockHtml(html, block, start, end);
        }

        CloseLists(html, lists, ref depth, 0);
        if (quote)
        {
            html.Append("</blockquote>");
        }

        return html.ToString();
    }

    // Closes the lists open deeper than depth `to`, each with its item.
    private static void CloseLists(StringBuilder html, Span<RichBlockKind> lists, ref int depth, int to)
    {
        while (depth > to)
        {
            html.Append("</li>").Append(lists[depth - 1] == RichBlockKind.Numbered ? "</ol>" : "</ul>");
            depth--;
        }
    }

    // An item, in lists opened or closed to its level: the one before it at its level ends, a list of another kind
    // there ends too, and a deeper item opens the lists it needs.
    private void WriteListItem(
        StringBuilder html, RichBlock block, int start, int end, Span<RichBlockKind> lists, ref int depth)
    {
        int want = block.Level + 1;
        CloseLists(html, lists, ref depth, want);
        if (depth == want && lists[depth - 1] != ListTag(block.Kind))
        {
            CloseLists(html, lists, ref depth, want - 1);
        }

        if (depth == want)
        {
            html.Append("</li>");
        }

        while (depth < want)
        {
            lists[depth] = depth == want - 1 ? ListTag(block.Kind) : RichBlockKind.Bullet;
            html.Append(lists[depth] == RichBlockKind.Numbered ? "<ol>" : "<ul>");
            depth++;
            if (depth < want)
            {
                html.Append("<li>");
            }
        }

        html.Append("<li>");
        if (block.IsTask)
        {
            html.Append(block.Kind == RichBlockKind.TaskDone
                ? "<input type=\"checkbox\" disabled checked> "
                : "<input type=\"checkbox\" disabled> ");
        }

        WriteInline(html, start, end, emptyBreak: false);
        if (start < end && _text[end - 1] == LineBreak)
        {
            html.Append("<br>");
        }
    }

    // A block that isn't a list item: a rule, code, a heading or a paragraph.
    private void WriteBlockHtml(StringBuilder html, RichBlock block, int start, int end)
    {
        if (block.Kind == RichBlockKind.Rule)
        {
            html.Append("<hr>");
        }
        else if (block.Kind == RichBlockKind.Code)
        {
            html.Append("<pre>");
            if (start < end && _text[start] == LineBreak)
            {
                html.Append('\n'); // a reader skips the first newline
            }

            WriteInline(html, start, end, emptyBreak: false, pre: true);
            html.Append("</pre>");
        }
        else if (block.IsHeading)
        {
            char levelDigit = (char)('0' + block.HeadingLevel);
            html.Append("<h").Append(levelDigit).Append('>');
            WriteInline(html, start, end, emptyBreak: true);
            if (start < end && _text[end - 1] == LineBreak)
            {
                html.Append("<br>");
            }

            html.Append("</h").Append(levelDigit).Append('>');
        }
        else
        {
            html.Append("<p>");
            WriteInline(html, start, end, emptyBreak: true);
            if (start < end && _text[end - 1] == LineBreak)
            {
                html.Append("<br>"); // a last <br> shows nothing
            }

            html.Append("</p>");
        }
    }

    // Tags in nesting order, outermost first: a link, then b, i, u, s, code.
    private static readonly string[] OpenTags = ["<b>", "<i>", "<u>", "<s>", "<code>"];
    private static readonly string[] CloseTags = ["</b>", "</i>", "</u>", "</s>", "</code>"];

    private void WriteInline(StringBuilder html, int rangeStart, int rangeEnd, bool emptyBreak, bool pre = false)
    {
        if (rangeStart >= rangeEnd)
        {
            if (emptyBreak)
            {
                html.Append("<br>");
            }

            return;
        }
        // The open tags, outermost first: 0 = link, 1.. = marks in OpenTags order.
        Span<int> open = stackalloc int[6];
        int count = 0, link = 0;
        uint marks = 0;
        for (int i = rangeStart; i <= rangeEnd; i++)
        {
            uint attr = i < rangeEnd ? _attr[i] : 0;
            int wantLink = i < rangeEnd ? LinkOf(attr) : 0;
            uint wantMarks = i < rangeEnd ? attr & MarkBits : 0;
            if (pre)
            {
                wantMarks &= ~(uint)RichMark.Code; // a code block is code already
            }

            if (wantLink != link || wantMarks != marks)
            {
                // Close from the innermost down to the first tag that no longer holds.
                int keep = 0;
                for (; keep < count; keep++)
                {
                    int tag = open[keep];
                    bool holds = tag == 0 ? wantLink == link && link != 0 : (wantMarks & 1u << (tag - 1)) != 0;
                    if (!holds)
                    {
                        break;
                    }
                }

                for (int j = count - 1; j >= keep; j--)
                {
                    int tag = open[j];
                    html.Append(tag == 0 ? "</a>" : CloseTags[tag - 1]);
                    if (tag == 0)
                    {
                        link = 0;
                    }
                    else
                    {
                        marks &= ~(1u << (tag - 1));
                    }
                }

                count = keep;
                if (i == rangeEnd)
                {
                    break;
                }

                if (wantLink != 0 && link != wantLink)
                {
                    html.Append("<a href=\"");
                    Escape(html, _links[wantLink - 1], attribute: true);
                    html.Append("\">");
                    open[count++] = 0;
                    link = wantLink;
                }

                for (int mark = 0; mark < 5; mark++)
                {
                    uint bit = 1u << mark;
                    if ((wantMarks & bit) == 0 || (marks & bit) != 0)
                    {
                        continue;
                    }

                    html.Append(OpenTags[mark]);
                    open[count++] = mark + 1;
                    marks |= bit;
                }
            }

            if (i == rangeEnd)
            {
                break;
            }

            char character = _text[i];
            if (character == LineBreak)
            {
                html.Append(pre ? "\n" : "<br>");
            }
            else if (character == ' '
                && !pre
                && (i == rangeStart
                    || i == rangeEnd - 1
                    || _text[i - 1] is ' ' or LineBreak
                    || _text[i + 1] == LineBreak))
            {
                html.Append("&nbsp;"); // a space HTML would collapse
            }
            else
            {
                Escape(html, character);
            }
        }
    }

    private static void Escape(StringBuilder html, string? text, bool attribute)
    {
        if (text == null)
        {
            return;
        }

        foreach (char character in text)
        {
            if (attribute && character == '"')
            {
                html.Append("&quot;");
            }
            else
            {
                Escape(html, character);
            }
        }
    }

    private static void Escape(StringBuilder html, char character)
    {
        switch (character)
        {
            case '&':
                html.Append("&amp;");
                break;
            case '<':
                html.Append("&lt;");
                break;
            case '>':
                html.Append("&gt;");
                break;
            case ' ':
                html.Append("&nbsp;");
                break;
            default:
                html.Append(character);
                break;
        }
    }

    // Numbers --------------------------------------------------------------------------------------------

    private int[] _numbers = new int[16];
    private int _numbersVersion = -1;

    /// <summary>
    /// The number a numbered item shows: items count up at their level; a block outside a list, or a bullet at
    /// the same level, starts the count again, and so does going back out to a shallower level for the deeper ones.
    /// </summary>
    public int ListNumber(int block)
    {
        if (_numbersVersion != TextVersion || _numbers.Length < _blockCount)
        {
            Number();
        }

        return _numbers[block];
    }

    private void Number()
    {
        if (_numbers.Length < _blockCount)
        {
            Array.Resize(ref _numbers, Math.Max(_blockCount, _numbers.Length * 2));
        }

        Span<int> count = stackalloc int[MaxLevel + 1];
        count.Clear();
        for (int blockIndex = 0; blockIndex < _blockCount; blockIndex++)
        {
            RichBlock block = Block(blockIndex);
            if (!block.IsList)
            {
                count.Clear();
                _numbers[blockIndex] = 0;
                continue;
            }

            for (int deeper = block.Level + 1; deeper <= MaxLevel; deeper++)
            {
                count[deeper] = 0;
            }

            if (block.Kind == RichBlockKind.Numbered)
            {
                _numbers[blockIndex] = ++count[block.Level];
            }
            else
            {
                count[block.Level] = 0;
                _numbers[blockIndex] = 0;
            }
        }

        _numbersVersion = TextVersion;
    }
}
