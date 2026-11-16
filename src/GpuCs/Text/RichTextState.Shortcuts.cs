namespace GpuCs.Text;

// Markdown typed into the editor, formatted as it is typed. Each change is its own undo step after the typing,
// so Undo puts back the Markdown as it was typed.
public sealed partial class RichTextState
{
    /// <summary>
    /// Whether Markdown formats as it is typed. At a paragraph's start "- ", "* " or "+ " makes a list item,
    /// "1. " a numbered one, "> " a quote, "# ", "## " and "### " a heading and "```" a code block. Typing the closing <c>**</c>, <c>*</c>,
    /// <c>_</c>, <c>~~</c> or <c>`</c> of a span bolds, slants, strikes or codes it. Undo puts the Markdown back.
    /// </summary>
    public bool MarkdownShortcuts { get; set; }

    // After one character was typed at the caret.
    private void Shortcut(char c)
    {
        if (HasSelection) return;
        int caret = Caret, b = BlockOf(caret), start = BlockStart(b);
        RichBlockKind kind = KindOf(_attr[_blockEnd[b]]);
        if (kind == RichBlockKind.Code) return;
        if (c == ' ' && kind == RichBlockKind.Paragraph)
        {
            BlockShortcut(b, start, caret);
            return;
        }
        if (c == '`' && kind == RichBlockKind.Paragraph && caret - start == 3 && _text.AsSpan(start, 3) is "```")
        {
            ToBlock(b, start, caret, RichBlockKind.Code);
            return;
        }
        if (c is '*' or '_' or '~' or '`') MarkShortcut(c, start, caret);
    }

    private void BlockShortcut(int b, int start, int caret)
    {
        ReadOnlySpan<char> p = _text.AsSpan(start, caret - 1 - start);
        RichBlockKind to;
        if (p is "-" or "*" or "+") to = RichBlockKind.Bullet;
        else if (p is ">") to = RichBlockKind.Quote;
        else if (p is "#" or "##" or "###") to = RichBlock.Heading(p.Length);
        else if (p.Length is >= 2 and <= 10 && p[^1] is '.' or ')' && !p[..^1].ContainsAnyExceptInRange('0', '9')) to = RichBlockKind.Numbered;
        else return;
        ToBlock(b, start, caret, to);
    }

    // The typed marker goes and the block becomes kind, as one step.
    private void ToBlock(int b, int start, int caret, RichBlockKind kind)
    {
        int group = NextGroup();
        _scratchLength = 0;
        Replace(start, caret - start, group, Coalesce.None, caretAfter: start);
        SetBlocksGrouped(b, kind, 0, group);
        _group++;
    }

    // The closing delimiter just typed (the run of d ending at the caret) and the run of d before it as long:
    // the text between takes the mark, and the delimiters go.
    private void MarkShortcut(char d, int start, int caret)
    {
        int closeStart = caret - 1;
        while (closeStart > start && _text[closeStart - 1] == d) closeStart--;
        int length = caret - closeStart;
        RichMark mark;
        if (d == '`') { if (length != 1) return; mark = RichMark.Code; }
        else if (d == '~') { if (length != 2) return; mark = RichMark.Strikethrough; }
        else if (length == 1) mark = RichMark.Italic;
        else if (length == 2) mark = RichMark.Bold;
        else return;
        int last = closeStart - 1; // the text's last character
        if (last < start || char.IsWhiteSpace(_text[last]) || _text[last] == LineBreak) return;
        if (d != '`' && (_attr[last] & (uint)RichMark.Code) != 0) return; // stars in code are code
        int o = last;
        while (o >= start && _text[o] != d)
        {
            if (_text[o] == LineBreak) return;
            o--;
        }
        if (o < start) return;
        int openEnd = o + 1, openStart = o;
        while (openStart > start && _text[openStart - 1] == d) openStart--;
        if (openEnd - openStart != length || openEnd > last || char.IsWhiteSpace(_text[openEnd])) return;
        if (d != '`' && openStart > start && char.IsLetterOrDigit(_text[openStart - 1])) return; // 2*3*4, snake_case_name
        if ((_attr[openStart] & (uint)RichMark.Code) != 0) return;
        int n = last + 1 - openEnd;
        EnsureScratch(n);
        for (int i = 0; i < n; i++)
        {
            _scratchChars[i] = _text[openEnd + i];
            _scratchAttrs[i] = _attr[openEnd + i] | (uint)mark;
        }
        _scratchLength = n;
        Replace(openStart, caret - openStart, NextGroup(), Coalesce.None, caretAfter: openStart + n);
        _pending = TypingAttr() & ~(uint)mark; // what is typed next isn't marked
        _hasPending = true;
        _group++;
    }
}
