using System.Runtime.InteropServices;
using GpuCs.UI;

namespace GpuCs.Text;

/// <summary>
/// The colour runs of an editor's code, kept as it's edited: an edit reads again the lines it touched, and those after
/// them only while what they start in, a block comment or a string of several lines, isn't what it was. What a line
/// leaves open is in the look of its last run, so nothing is kept a line.
/// </summary>
internal sealed class CodeHighlighter
{
    // Looks past the tokens' own: a run its line leaves open, which goes on into the next.
    private const int OpenComment = (int)CodeToken.Constant + 1;
    private const int OpenTemplate = OpenComment + 1;
    private const int OpenTripleDouble = OpenComment + 2;
    private const int OpenTripleSingle = OpenComment + 3;

    /// <summary>How many looks a run may have: the colours to give the field.</summary>
    public const int LookCount = OpenTripleSingle + 1;

    private readonly List<StyledRun> _runs = [];
    private readonly List<StyledRun> _fresh = []; // the runs of the lines being read again
    private char[] _seen = [];                    // the text the runs are of
    private int _seenLength;
    private int _version = -1;
    private string _language = "";
    private bool _blockComments;
    private bool _templates;
    private bool _rawStrings; // a backslash in a string of several lines escapes nothing

    public List<StyledRun> Runs => _runs;

    /// <summary>How many lines the last change had read again.</summary>
    internal int LinesRead { get; private set; }

    /// <summary>The token a look is of, for its colour.</summary>
    public static CodeToken TokenOf(int look) => look switch
    {
        OpenComment => CodeToken.Comment,
        >= OpenTemplate => CodeToken.String,
        _ => (CodeToken)look,
    };

    /// <summary>Reads what changed in <paramref name="editor"/>'s text since the last time.</summary>
    public void Update(TextEditor editor, string language)
    {
        if (_version == editor.TextVersion && _language == language)
        {
            return;
        }

        bool whole = _version < 0 || _language != language;
        _version = editor.TextVersion;
        LinesRead = 0;
        if (whole)
        {
            _language = language;
            _blockComments = !CodeTokenizer.IsHashCommented(language)
                && language is not ("json" or "md" or "markdown" or "html" or "xml" or "text" or "txt" or "lua");
            _rawStrings = language is "cs" or "csharp" or "c#" or "go" or "golang";
            _templates = CodeTokenizer.IsTypeScript(language)
                || language is "js" or "jsx" or "mjs" or "cjs" or "javascript" or "go" or "golang";
            _seenLength = 0;
            _runs.Clear();
        }

        if (language.Length > 0)
        {
            ReadChange(editor.Text);
        }
    }

    /// <summary>What the character at <paramref name="at"/> is, plain where no run is.</summary>
    public CodeToken TokenAt(int at)
    {
        int after = FirstRunFrom(at + 1);
        if (after == 0)
        {
            return CodeToken.Plain;
        }

        StyledRun run = _runs[after - 1];
        return at < run.Start + run.Length ? TokenOf(run.Look) : CodeToken.Plain;
    }

    // What changed is between the longest start and the longest end the text shares with what the runs are of.
    private void ReadChange(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> before = _seen.AsSpan(0, _seenLength);
        int added = text.Length - before.Length;
        int same = text.CommonPrefixLength(before);
        int changedEnd = text.Length - SharedEnd(text[same..], before[same..]);
        int start = text[..same].LastIndexOf('\n') + 1;
        int first = FirstRunFrom(start);
        int open = OpenBefore(first);
        int lineStart = start;
        int past = _runs.Count;
        _fresh.Clear();
        while (lineStart <= text.Length)
        {
            int length = text[lineStart..].IndexOf('\n');
            length = length < 0 ? text.Length - lineStart : length;
            ReadLine(text.Slice(lineStart, length), lineStart, ref open);
            LinesRead++;
            lineStart += length + 1;
            if (lineStart > changedEnd && lineStart <= text.Length)
            {
                // From here the text is what it was: the runs are too, if they start in the same.
                past = FirstRunFrom(lineStart - added);
                if (OpenBefore(past) == open)
                {
                    break;
                }

                past = _runs.Count;
            }
        }

        ReplaceRuns(first, past, added);
        Remember(text, same, changedEnd);
    }

    // How much two texts share at their end, a block at a time and then by the character.
    private static int SharedEnd(ReadOnlySpan<char> text, ReadOnlySpan<char> before)
    {
        const int Block = 256;
        int most = Math.Min(text.Length, before.Length);
        int shared = 0;
        while (shared + Block <= most
            && text[^(shared + Block)..^shared].SequenceEqual(before[^(shared + Block)..^shared]))
        {
            shared += Block;
        }

        while (shared < most && text[^(shared + 1)] == before[^(shared + 1)])
        {
            shared++;
        }

        return shared;
    }

    // The fresh runs in place of those from first up to past; the ones after move with their text.
    private void ReplaceRuns(int first, int past, int added)
    {
        int after = _runs.Count - past;
        int count = first + _fresh.Count + after;
        if (count > _runs.Count)
        {
            CollectionsMarshal.SetCount(_runs, count);
        }

        Span<StyledRun> runs = CollectionsMarshal.AsSpan(_runs);
        Span<StyledRun> moved = runs.Slice(first + _fresh.Count, after);
        runs.Slice(past, after).CopyTo(moved);
        CollectionsMarshal.AsSpan(_fresh).CopyTo(runs[first..]);
        CollectionsMarshal.SetCount(_runs, count);
        if (added == 0)
        {
            return;
        }

        foreach (ref StyledRun run in moved)
        {
            run = run with { Start = run.Start + added };
        }
    }

    private void Remember(ReadOnlySpan<char> text, int same, int changedEnd)
    {
        if (_seen.Length < text.Length)
        {
            _seen = new char[text.Length + (text.Length / 16) + 256];
            same = 0;
            changedEnd = text.Length;
        }

        // What follows an edit moves; with no change in length it's there already.
        int end = text.Length == _seenLength ? changedEnd : text.Length;
        text[same..end].CopyTo(_seen.AsSpan(same));
        _seenLength = text.Length;
    }

    private void ReadLine(ReadOnlySpan<char> line, int offset, ref int open)
    {
        int at = 0;
        if (open != 0)
        {
            at = ReadOpen(line, 0, 0, offset, ref open);
        }

        while (at < line.Length)
        {
            int opens = OpenerAt(line[at..]);
            if (opens != 0)
            {
                open = opens;
                at = ReadOpen(line, at, MarkOf(opens).Length, offset, ref open);
                continue;
            }

            (CodeToken kind, int length) = CodeTokenizer.Next(line, at, _language);
            if (kind != CodeToken.Plain)
            {
                _fresh.Add(new StyledRun(offset + at, length, (int)kind));
            }

            at += length;
        }
    }

    // A run open at `at`, its opening mark `inside` characters long: to its closing mark, or the line's end.
    private int ReadOpen(ReadOnlySpan<char> line, int at, int inside, int offset, ref int open)
    {
        int end = CloseOf(line, at + inside, open);
        int look = end < 0 ? open : (int)TokenOf(open);
        open = end < 0 ? open : 0;
        end = end < 0 ? line.Length : end;
        if (end > at)
        {
            _fresh.Add(new StyledRun(offset + at, end - at, look));
        }

        return end;
    }

    // What opens here that may go on past its line; 0 for nothing.
    private int OpenerAt(ReadOnlySpan<char> rest)
    {
        if (_blockComments && rest.StartsWith("/*"))
        {
            return OpenComment;
        }

        if (_templates && rest[0] == '`')
        {
            return OpenTemplate;
        }

        if (rest.StartsWith("\"\"\"") && _language is not "json")
        {
            return OpenTripleDouble;
        }

        return rest.StartsWith("'''") && _language is "py" or "python" or "toml" ? OpenTripleSingle : 0;
    }

    // The mark that closes it, as long as the one that opens it.
    private static string MarkOf(int open) => open switch
    {
        OpenComment => "*/",
        OpenTemplate => "`",
        OpenTripleDouble => "\"\"\"",
        _ => "'''",
    };

    // Just past what closes it, looking from `from`; -1 for nothing on this line.
    private int CloseOf(ReadOnlySpan<char> line, int from, int open)
    {
        if (from > line.Length)
        {
            return -1;
        }

        string mark = MarkOf(open);
        bool escapes = open != OpenComment && !_rawStrings;
        for (int at = from; at < line.Length; at++)
        {
            if (escapes && line[at] == '\\')
            {
                at++; // what it escapes closes nothing
            }
            else if (line[at..].StartsWith(mark))
            {
                return at + mark.Length;
            }
        }

        return -1;
    }

    // What the text is in where run `index` starts: what the run before left open.
    private int OpenBefore(int index)
    {
        int look = index > 0 ? _runs[index - 1].Look : 0;
        return look >= OpenComment ? look : 0;
    }

    // The first run starting at or after a place in the text: a run never crosses a line break.
    private int FirstRunFrom(int at)
    {
        int low = 0;
        int high = _runs.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (_runs[middle].Start < at)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
