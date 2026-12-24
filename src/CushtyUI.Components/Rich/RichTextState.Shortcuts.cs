namespace CushtyUI.Text;

// Markdown typed into the editor, formatted as it is typed. Each change is its own undo step after the typing,
// so Undo puts back the Markdown as it was typed.
public sealed partial class RichTextState
{
    /// <summary>
    /// Whether Markdown formats as it is typed. At a paragraph's start "- ", "* " or "+ " makes a list item,
    /// "1. " a numbered one, "> " a quote, "# ", "## " and "### " a heading and "```" a code block. Typing the closing
    /// <c>**</c>, <c>*</c>,
    /// <c>_</c>, <c>~~</c> or <c>`</c> of a span bolds, slants, strikes or codes it. Undo puts the Markdown back.
    /// </summary>
    public bool MarkdownShortcuts { get; set; }

    // After one character was typed at the caret.
    private void Shortcut(char typed)
    {
        if (HasSelection)
        {
            return;
        }

        int caret = Caret, block = BlockOf(caret), start = BlockStart(block);
        RichBlockKind kind = KindOf(_attr[_blockEnd[block]]);
        if (kind == RichBlockKind.Code)
        {
            return;
        }

        if (typed == ' ' && kind == RichBlockKind.Paragraph)
        {
            BlockShortcut(block, start, caret);
            return;
        }

        if (typed == '`' && kind == RichBlockKind.Paragraph && caret - start == 3 && _text.AsSpan(start, 3) is "```")
        {
            ToBlock(block, start, caret, RichBlockKind.Code);
            return;
        }

        if (typed is '*' or '_' or '~' or '`')
        {
            MarkShortcut(typed, start, caret);
        }
    }

    private void BlockShortcut(int block, int start, int caret)
    {
        ReadOnlySpan<char> prefix = _text.AsSpan(start, caret - 1 - start);
        RichBlockKind to;
        if (prefix is "-" or "*" or "+")
        {
            to = RichBlockKind.Bullet;
        }
        else if (prefix is ">")
        {
            to = RichBlockKind.Quote;
        }
        else if (prefix is "#" or "##" or "###")
        {
            to = RichBlock.Heading(prefix.Length);
        }
        else if (prefix.Length is >= 2 and <= 10
            && prefix[^1] is '.' or ')'
            && !prefix[..^1].ContainsAnyExceptInRange('0', '9'))
        {
            to = RichBlockKind.Numbered;
        }
        else
        {
            return;
        }

        ToBlock(block, start, caret, to);
    }

    // The typed marker goes and the block becomes kind, as one step.
    private void ToBlock(int block, int start, int caret, RichBlockKind kind)
    {
        int group = NextGroup();
        _scratchLength = 0;
        Replace(start, caret - start, group, Coalesce.None, caretAfter: start);
        SetBlocksGrouped(block, kind, 0, group);
        _group++;
    }

    // The closing delimiter just typed (the run of d ending at the caret) and the run of d before it as long:
    // the text between takes the mark, and the delimiters go.
    private void MarkShortcut(char delimiter, int start, int caret)
    {
        int closeStart = caret - 1;
        while (closeStart > start && _text[closeStart - 1] == delimiter)
        {
            closeStart--;
        }

        int length = caret - closeStart;
        RichMark mark;
        if (delimiter == '`')
        {
            if (length != 1)
            {
                return;
            }

            mark = RichMark.Code;
        }
        else if (delimiter == '~')
        {
            if (length != 2)
            {
                return;
            }

            mark = RichMark.Strikethrough;
        }
        else if (length == 1)
        {
            mark = RichMark.Italic;
        }
        else if (length == 2)
        {
            mark = RichMark.Bold;
        }
        else
        {
            return;
        }

        int last = closeStart - 1; // the text's last character
        if (last < start || char.IsWhiteSpace(_text[last]) || _text[last] == LineBreak)
        {
            return;
        }

        if (delimiter != '`' && (_attr[last] & (uint)RichMark.Code) != 0)
        {
            return; // stars in code are code
        }

        int open = last;
        while (open >= start && _text[open] != delimiter)
        {
            if (_text[open] == LineBreak)
            {
                return;
            }

            open--;
        }

        if (open < start)
        {
            return;
        }

        int openEnd = open + 1, openStart = open;
        while (openStart > start && _text[openStart - 1] == delimiter)
        {
            openStart--;
        }

        if (openEnd - openStart != length || openEnd > last || char.IsWhiteSpace(_text[openEnd]))
        {
            return;
        }

        if (delimiter != '`' && openStart > start && char.IsLetterOrDigit(_text[openStart - 1]))
        {
            return; // 2*3*4, snake_case_name
        }

        if ((_attr[openStart] & (uint)RichMark.Code) != 0)
        {
            return;
        }

        int markedLength = last + 1 - openEnd;
        EnsureScratch(markedLength);
        for (int i = 0; i < markedLength; i++)
        {
            _scratchChars[i] = _text[openEnd + i];
            _scratchAttrs[i] = _attr[openEnd + i] | (uint)mark;
        }

        _scratchLength = markedLength;
        Replace(openStart, caret - openStart, NextGroup(), Coalesce.None, caretAfter: openStart + markedLength);
        _pending = TypingAttr() & ~(uint)mark; // what is typed next isn't marked
        _hasPending = true;
        _group++;
    }
}
