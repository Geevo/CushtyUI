using System.Buffers;
using CushtyUI.Text;

namespace CushtyUI;

// What it does with whole lines, those the caret or the selection is on: each command is one undo.
public sealed partial class CodeEditorState
{
    private enum LineChange : byte
    {
        Indent,
        Outdent,
        Comment,
        Uncomment,
    }

    private readonly ArrayBufferWriter<char> _written = new();

    private ReadOnlySpan<char> Written => _written.WrittenSpan;

    // What starts a line's comment in this language, or null where it has none: JSON, Markdown, HTML.
    private string? LineComment
    {
        get
        {
            if (CodeTokenizer.IsHashCommented(Language))
            {
                return "#";
            }

            return Language switch
            {
                "sql" or "lua" or "haskell" => "--",
                "" or "json" or "md" or "markdown" or "html" or "xml" or "css" or "text" or "txt" => null,
                _ => "//",
            };
        }
    }

    /// <summary>Indents the lines selected. False where there's nothing to do, as in the commands below.</summary>
    public bool IndentLines() => ChangeLines(LineChange.Indent, 0);

    /// <summary>Takes an indent off the lines selected.</summary>
    public bool OutdentLines() => ChangeLines(LineChange.Outdent, 0);

    /// <summary>
    /// Comments the lines selected out, or back in if they all are. False in a language with no comment for a line.
    /// </summary>
    public bool ToggleComment()
    {
        if (LineComment is not { } mark)
        {
            return false;
        }

        (int start, int end) = SelectedLines();
        bool commented = true;
        bool blank = true;
        int column = int.MaxValue;
        for (int line = start; line <= end; line = LineEnd(line) + 1)
        {
            int text = IndentEnd(line);
            if (text == LineEnd(line))
            {
                continue;
            }

            blank = false;
            commented &= Text[text..].StartsWith(mark);
            column = Math.Min(column, text - line);
        }

        if (blank)
        {
            int at = IndentEnd(start);
            int after = at + mark.Length + 1;
            return Editor.Replace(at, 0, $"{mark} ", after, after);
        }

        return ChangeLines(commented ? LineChange.Uncomment : LineChange.Comment, column);
    }

    /// <summary>Moves the lines selected up past the one before them.</summary>
    public bool MoveLinesUp()
    {
        (int start, int end) = SelectedLines();
        if (start == 0)
        {
            return false;
        }

        int before = LineStart(start - 1);
        Begin();
        Write(Text[start..end]);
        Write("\n");
        Write(Text[before..(start - 1)]);
        return CommitMoved(before, end - before, before - start);
    }

    /// <summary>Moves the lines selected down past the one after them.</summary>
    public bool MoveLinesDown()
    {
        (int start, int end) = SelectedLines();
        if (end == Text.Length)
        {
            return false;
        }

        int after = LineEnd(end + 1);
        Begin();
        Write(Text[(end + 1)..after]);
        Write("\n");
        Write(Text[start..end]);
        return CommitMoved(start, after - start, after - end);
    }

    /// <summary>Copies the lines selected, the caret staying in the upper ones.</summary>
    public bool CopyLinesUp() => CopyLines(down: false);

    /// <summary>Copies the lines selected, the caret going into the lower ones.</summary>
    public bool CopyLinesDown() => CopyLines(down: true);

    /// <summary>Deletes the lines selected.</summary>
    public bool DeleteLines()
    {
        if (Text.IsEmpty)
        {
            return false;
        }

        // With its line break, or the one before if it's the last.
        (int start, int end) = SelectedLines();
        int from = end == Text.Length && start > 0 ? start - 1 : start;
        int to = Math.Min(Text.Length, end + 1);
        int caret = from < start ? LineStart(from) : from;
        return Editor.Replace(from, to - from, default, caret, caret);
    }

    private bool CopyLines(bool down)
    {
        (int start, int end) = SelectedLines();
        Begin();
        Write("\n");
        Write(Text[start..end]);
        return CommitMoved(end, 0, down ? Written.Length : 0);
    }

    // Tab: the lines selected if there are several, else spaces to the next stop, or a tab.
    private bool Indent()
    {
        if (Editor.SelectedText.Contains('\n'))
        {
            IndentLines();
            return true;
        }

        int start = Editor.SelectionStart;
        int column = start - LineStart(start);
        ReadOnlySpan<char> indent = _indentWithTabs ? _indent : _indent.AsSpan(column % _indentSize);
        int after = start + indent.Length;
        Editor.Replace(start, Editor.SelectionEnd - start, indent, after, after);
        return true;
    }

    // Enter: a line with the indent of this one, a step further in after what opens a block, and what closes that block
    // on a line of its own if the caret is between the two.
    private bool BreakLine()
    {
        int start = Editor.SelectionStart;
        int end = Editor.SelectionEnd;
        int line = LineStart(start);
        ReadOnlySpan<char> before = Text[line..start].TrimEnd(" \t");
        ReadOnlySpan<char> indent = Text[line..Math.Min(start, IndentEnd(line))];
        _highlighter.Update(Editor, Language);
        char last = before.IsEmpty ? '\n' : before[^1];
        int opens = Openers.IndexOf(last);
        bool opensBlock = opens >= 0 || (last == ':' && Language is "py" or "python");
        bool block = opensBlock && IsCode(line + before.Length - 1);

        Begin();
        Write("\n");
        Write(indent);
        if (block)
        {
            Write(_indent);
        }

        int caret = start + Written.Length;
        if (block && opens >= 0 && end < Text.Length && Text[end] == Closers[opens])
        {
            Write("\n");
            Write(indent);
        }

        return Commit(start, end - start, caret, caret);
    }

    // The same small change to each line selected, at its start or at `column`, the selection staying on its text.
    private bool ChangeLines(LineChange change, int column)
    {
        (int start, int end) = SelectedLines();
        int anchor = Editor.Anchor;
        int caret = Editor.Caret;
        Begin();
        for (int line = start; line <= end; line = LineEnd(line) + 1)
        {
            int lineEnd = LineEnd(line);
            (int at, int removed, string added) = ChangeOf(line, lineEnd, change, column);
            anchor += ShiftOf(Editor.Anchor, at, removed, added.Length);
            caret += ShiftOf(Editor.Caret, at, removed, added.Length);
            Write(Text[line..at]);
            Write(added);
            Write(Text[(at + removed)..lineEnd]);
            if (lineEnd < end)
            {
                Write("\n");
            }
        }

        return !Written.SequenceEqual(Text[start..end]) && Commit(start, end - start, anchor, caret);
    }

    // Where a line changes, how much goes and what comes. A blank line is left as it is.
    private (int At, int Removed, string Added) ChangeOf(int line, int lineEnd, LineChange change, int column)
    {
        int text = IndentEnd(line);
        switch (change)
        {
            case LineChange.Indent:
                return (line, 0, lineEnd > line || !Editor.HasSelection ? _indent : "");
            case LineChange.Outdent:
                if (text > line && Text[line] == '\t')
                {
                    return (line, 1, "");
                }

                int spaces = Text[line..text].IndexOfAnyExcept(' ');
                spaces = spaces < 0 ? text - line : spaces;
                return (line, Math.Min(spaces, _indentSize), "");
            case LineChange.Comment:
                return text == lineEnd ? (line, 0, "") : (line + column, 0, LineComment + " ");
            default:
                if (text == lineEnd)
                {
                    return (line, 0, "");
                }

                int mark = LineComment!.Length;
                bool space = text + mark < lineEnd && Text[text + mark] == ' ';
                return (text, space ? mark + 1 : mark, "");
        }
    }

    // How far a change before a place moves it. One just where text comes in stays if it starts or ends a selection.
    private int ShiftOf(int place, int at, int removed, int added)
    {
        if (place < at || (place == at && Editor.HasSelection))
        {
            return 0;
        }

        return added - Math.Min(removed, place - at);
    }

    // The lines the caret or the selection is on, without the last one's break: one it only reaches the start of isn't.
    private (int Start, int End) SelectedLines()
    {
        int start = Editor.SelectionStart;
        int end = Editor.SelectionEnd;
        if (end > start && Text[end - 1] == '\n')
        {
            end--;
        }

        return (LineStart(start), LineEnd(end));
    }

    private int LineStart(int at) => Text[..at].LastIndexOf('\n') + 1;

    private int LineEnd(int at)
    {
        int length = Text[at..].IndexOf('\n');
        return length < 0 ? Text.Length : at + length;
    }

    // Where a line's text starts, past its indent.
    private int IndentEnd(int lineStart)
    {
        int length = Text[lineStart..].IndexOfAnyExcept(' ', '\t');
        return length < 0 ? Text.Length : lineStart + length;
    }

    private void Begin() => _written.ResetWrittenCount();

    private void Write(ReadOnlySpan<char> text) => _written.Write(text);

    private bool Commit(int start, int length, int anchor, int caret) =>
        Editor.Replace(start, length, Written, anchor, caret);

    private bool CommitMoved(int start, int length, int moved) =>
        Commit(start, length, Editor.Anchor + moved, Editor.Caret + moved);
}
