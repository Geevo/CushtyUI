using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// Reads a line of Markdown into coloured runs: headings, list and quote marks, code, emphasis and links. Words stay
/// words, where a tokenizer for code would colour an "if" or an "as" in the middle of a sentence.
/// </summary>
internal static class MarkdownHighlighter
{
    private const int DeepestHeading = 6;
    private const int MostIndented = 3; // further in, a mark is only text

    /// <summary>The mark of the fence this line opens or closes, a backtick or a tilde; '\0' for none.</summary>
    public static char FenceOf(ReadOnlySpan<char> line)
    {
        ReadOnlySpan<char> rest = Unindented(line);
        if (rest.StartsWith("~~~"))
        {
            return '~';
        }

        // With another backtick after it, it's code in a line: ```like this```.
        return rest.StartsWith("```") && !rest.TrimStart('`').Contains('`') ? '`' : '\0';
    }

    /// <summary>Whether this line closes a fence of <paramref name="mark"/>: nothing but its mark on it.</summary>
    public static bool ClosesFence(ReadOnlySpan<char> line, char mark) =>
        FenceOf(line) == mark && line.Trim().TrimEnd(mark).IsEmpty;

    /// <summary>Adds the runs of a line outside any fence, which starts at <paramref name="offset"/>.</summary>
    public static void ReadLine(ReadOnlySpan<char> line, int offset, List<StyledRun> runs)
    {
        int indent = line.Length - line.TrimStart().Length;
        ReadOnlySpan<char> rest = line[indent..];
        if (IsHeading(rest) && indent <= MostIndented)
        {
            Add(runs, offset + indent, rest.Length, CodeToken.Constant);
            return;
        }

        int mark = MarkLength(rest);
        if (mark > 0)
        {
            Add(runs, offset + indent, mark, CodeToken.Operator);
        }

        ReadInline(line, indent + mark, offset, runs);
    }

    private static bool IsHeading(ReadOnlySpan<char> rest)
    {
        int level = rest.IndexOfAnyExcept('#');
        level = level < 0 ? rest.Length : level;
        return level is >= 1 and <= DeepestHeading && (level == rest.Length || rest[level] == ' ');
    }

    // The bullet, number or quote mark a line starts with, and a task's box after it; 0 for none.
    private static int MarkLength(ReadOnlySpan<char> rest)
    {
        if (rest.StartsWith(">"))
        {
            return 1;
        }

        int digits = rest.IndexOfAnyExceptInRange('0', '9');
        int mark = digits > 0 && rest[digits] is '.' or ')' ? digits + 1 : 0;
        if (rest.Length > 0 && rest[0] is '-' or '*' or '+')
        {
            mark = 1;
        }

        if (mark == 0 || mark == rest.Length || rest[mark] != ' ')
        {
            return 0;
        }

        ReadOnlySpan<char> after = rest[mark..];
        bool task = after.StartsWith(" [ ] ") || after.StartsWith(" [x] ") || after.StartsWith(" [X] ");
        return task ? mark + " [x]".Length : mark;
    }

    private static void ReadInline(ReadOnlySpan<char> line, int at, int offset, List<StyledRun> runs)
    {
        while (at < line.Length)
        {
            ReadOnlySpan<char> rest = line[at..];
            int length = rest[0] switch
            {
                '\\' => Math.Min(2, rest.Length), // what it escapes marks nothing
                '`' => ReadBetween(rest, MarkRun(rest), offset + at, CodeToken.String, runs),
                '*' or '_' when OpensEmphasis(line, at) =>
                    ReadBetween(rest, MarkRun(rest), offset + at, CodeToken.Type, runs),
                '*' or '_' => MarkRun(rest),
                '[' => ReadLink(rest, offset + at, runs),
                '<' when rest.StartsWith("<!--") => ReadComment(rest, offset + at, runs),
                _ => 1,
            };
            at += length;
        }
    }

    private static int MarkRun(ReadOnlySpan<char> rest)
    {
        int length = rest.IndexOfAnyExcept(rest[0]);
        return length < 0 ? rest.Length : length;
    }

    // A mark with a space after it opens nothing, nor does an underscore inside a word, as in a file's name.
    private static bool OpensEmphasis(ReadOnlySpan<char> line, int at)
    {
        int after = at + MarkRun(line[at..]);
        bool insideWord = line[at] == '_' && at > 0 && char.IsLetterOrDigit(line[at - 1]);
        return after < line.Length && !char.IsWhiteSpace(line[after]) && !insideWord;
    }

    // From a mark to the same one again, as long; just past the mark where the line has no other.
    private static int ReadBetween(
        ReadOnlySpan<char> rest, int mark, int start, CodeToken kind, List<StyledRun> runs)
    {
        int at = mark;
        while (at < rest.Length)
        {
            int next = rest[at..].IndexOf(rest[0]);
            if (next < 0)
            {
                break;
            }

            at += next;
            int closing = MarkRun(rest[at..]);
            if (closing == mark)
            {
                Add(runs, start, at + mark, kind);
                return at + mark;
            }

            at += closing;
        }

        return mark;
    }

    private static int ReadLink(ReadOnlySpan<char> rest, int start, List<StyledRun> runs)
    {
        int label = rest.IndexOf(']') + 1;
        if (label == 0 || label == rest.Length || rest[label] != '(')
        {
            return 1;
        }

        int target = rest[label..].IndexOf(')') + 1;
        if (target == 0)
        {
            return 1;
        }

        Add(runs, start, label, CodeToken.Function);
        Add(runs, start + label, target, CodeToken.String);
        return label + target;
    }

    private static int ReadComment(ReadOnlySpan<char> rest, int start, List<StyledRun> runs)
    {
        int close = rest.IndexOf("-->");
        int length = close < 0 ? rest.Length : close + "-->".Length;
        Add(runs, start, length, CodeToken.Comment);
        return length;
    }

    private static ReadOnlySpan<char> Unindented(ReadOnlySpan<char> line)
    {
        int indent = line.Length - line.TrimStart(' ').Length;
        return indent <= MostIndented ? line[indent..] : [];
    }

    private static void Add(List<StyledRun> runs, int start, int length, CodeToken kind) =>
        runs.Add(new StyledRun(start, length, (int)kind));
}
