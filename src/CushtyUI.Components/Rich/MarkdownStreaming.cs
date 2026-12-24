namespace CushtyUI.Text;

// What the end of Markdown still being written leaves half made, made as it will be: the last block's open code
// span, emphasis and link closed where the text stops, and what may yet become something else held back (a lone
// "**" or "`" at the very end, a line of only "#"). It reads the block roughly as the inline reader does (CommonMark's
// flanking rules, a code span closed by a run as long) and only adds closers or cuts the end: the lines before the
// last one read as they will.
internal static class MarkdownStreaming
{
    public static string Closed(string markdown, bool lineOpen)
    {
        int block = LastBlock(markdown, out int content);
        if (lineOpen)
        {
            // A heading's marks with no text yet.
            int lineStart = markdown.LastIndexOfAny(['\n', '\r']) + 1;
            ReadOnlySpan<char> line = markdown.AsSpan(lineStart).Trim();
            if (!line.IsEmpty && line.IndexOfAnyExcept('#') < 0)
            {
                return markdown[..lineStart].TrimEnd();
            }
        }

        ReadOnlySpan<char> text = markdown.AsSpan(content);
        var openers = new List<(char Mark, int Length)>();
        int codeRun = 0, codeAt = -1;
        bool inAddress = false;
        int cutAt = -1; // a run at the very end that neither closes nor opens anything: held
        for (int at = 0; at < text.Length;)
        {
            char character = text[at];
            if (character == '\\')
            {
                at += 2;
                continue;
            }

            if (character == '`')
            {
                int run = Run(text, at);
                int close = CloseOfTicks(text, at + run, run);
                if (close >= 0)
                {
                    at = close + run;
                    continue;
                }

                codeRun = run;
                codeAt = at;
                break;
            }

            if (character is '*' or '_' or '~')
            {
                at = EmphasisRun(text, at, openers, ref cutAt);
                continue;
            }

            if (character == ']' && at + 1 < text.Length && text[at + 1] == '(')
            {
                int close = CloseOfAddress(text, at + 2);
                if (close < 0)
                {
                    inAddress = true;
                    break;
                }

                at = close + 1;
                continue;
            }

            at++;
        }

        string closers = "";
        if (codeRun > 0 && codeAt + codeRun == text.Length)
        {
            cutAt = codeAt; // ticks with nothing after them yet: maybe a longer run coming
        }
        else if (codeRun > 0)
        {
            closers = new string('`', codeRun);
        }
        else if (inAddress)
        {
            closers = ")";
        }

        for (int index = openers.Count - 1; index >= 0; index--)
        {
            closers += new string(openers[index].Mark, openers[index].Length);
        }

        string kept = cutAt >= 0 ? markdown[..(content + cutAt)] : markdown;
        if (closers.Length == 0)
        {
            return kept;
        }

        // A closer goes against the text it closes: after a space it would close nothing.
        string trimmed = kept.TrimEnd();
        return trimmed.Length <= block ? kept : trimmed + closers;
    }

    // A run of '*', '_' or '~' by CommonMark's flanking rules: what it closes of the openers, what it opens, and a run
    // at the very end that does neither held back. Returns where reading goes on.
    private static int EmphasisRun(
        ReadOnlySpan<char> text, int at, List<(char Mark, int Length)> openers, ref int cutAt)
    {
        char character = text[at];
        int run = Run(text, at);
        char before = at > 0 ? text[at - 1] : ' ';
        char after = at + run < text.Length ? text[at + run] : ' ';
        bool left = !char.IsWhiteSpace(after)
            && (!IsPunct(after) || char.IsWhiteSpace(before) || IsPunct(before));
        bool right = !char.IsWhiteSpace(before)
            && (!IsPunct(before) || char.IsWhiteSpace(after) || IsPunct(after));
        bool canOpen = character == '_' ? left && (!right || IsPunct(before)) : left;
        bool canClose = character == '_' ? right && (!left || IsPunct(after)) : right;
        int remaining = run;
        while (canClose && remaining > 0)
        {
            int match = openers.FindLastIndex(opener => opener.Mark == character);
            if (match < 0)
            {
                break;
            }

            openers.RemoveRange(match + 1, openers.Count - match - 1);
            int used = Math.Min(openers[match].Length, remaining);
            remaining -= used;
            if (openers[match].Length == used)
            {
                openers.RemoveAt(match);
            }
            else
            {
                openers[match] = (character, openers[match].Length - used);
            }
        }

        if (remaining > 0 && canOpen)
        {
            openers.Add((character, remaining));
        }
        else if (remaining > 0 && at + run == text.Length)
        {
            cutAt = at;
        }

        return at + run;
    }

    // Where the last block starts, and its text past any list, heading or quote mark: after the last blank line, or
    // at the last line that starts an item, a heading or a quote.
    private static int LastBlock(string markdown, out int content)
    {
        int start = 0;
        content = 0;
        bool blankBefore = false;
        for (int at = 0; at <= markdown.Length;)
        {
            int newline = markdown.AsSpan(at).IndexOfAny('\n', '\r');
            int end = newline < 0 ? markdown.Length : at + newline;
            ReadOnlySpan<char> line = markdown.AsSpan(at, end - at);
            ReadOnlySpan<char> trimmed = line.TrimStart();
            int mark = Mark(trimmed);
            if (!trimmed.IsEmpty && (blankBefore || mark > 0 || at == 0))
            {
                start = at;
                content = at + (line.Length - trimmed.Length) + mark;
            }

            blankBefore = trimmed.IsEmpty;
            if (newline < 0)
            {
                break;
            }

            at = end + (markdown[end] == '\r' && end + 1 < markdown.Length && markdown[end + 1] == '\n' ? 2 : 1);
        }

        return start;
    }

    // How long the mark that starts a block is ("- ", "12. ", "## ", "> "), 0 for none.
    private static int Mark(ReadOnlySpan<char> line)
    {
        if (line.Length >= 2 && line[0] is '-' or '*' or '+' && line[1] == ' ')
        {
            return 2;
        }

        if (line.Length >= 1 && line[0] == '>')
        {
            return line.Length >= 2 && line[1] == ' ' ? 2 : 1;
        }

        int digits = line.IndexOfAnyExceptInRange('0', '9');
        if (digits is > 0 and <= 9 && digits + 1 < line.Length && line[digits] is '.' or ')' && line[digits + 1] == ' ')
        {
            return digits + 2;
        }

        int hashes = line.IndexOfAnyExcept('#');
        return hashes is > 0 and <= 6 && line[hashes] == ' ' ? hashes + 1 : 0;
    }

    private static int Run(ReadOnlySpan<char> text, int at)
    {
        int end = at;
        while (end < text.Length && text[end] == text[at])
        {
            end++;
        }

        return end - at;
    }

    // Where the next run of exactly so many backticks starts, or -1.
    private static int CloseOfTicks(ReadOnlySpan<char> text, int from, int run)
    {
        for (int at = from; at < text.Length;)
        {
            if (text[at] != '`')
            {
                at++;
                continue;
            }

            int length = Run(text, at);
            if (length == run)
            {
                return at;
            }

            at += length;
        }

        return -1;
    }

    // The ")" closing a link's address that starts at from, its own brackets balanced, or -1.
    private static int CloseOfAddress(ReadOnlySpan<char> text, int from)
    {
        int depth = 0;
        for (int at = from; at < text.Length; at++)
        {
            switch (text[at])
            {
                case '\\':
                    at++;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when depth == 0:
                    return at;
                case ')':
                    depth--;
                    break;
            }
        }

        return -1;
    }

    private static bool IsPunct(char character) => char.IsPunctuation(character) || char.IsSymbol(character);
}
