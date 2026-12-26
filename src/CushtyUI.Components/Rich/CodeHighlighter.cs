using System.Runtime.InteropServices;

namespace CushtyUI.Text;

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
    private const int OpenBacktickFence = OpenComment + 4;
    private const int OpenTildeFence = OpenComment + 5;

    private const int MostFreshKept = 4096;

    /// <summary>How many looks a run may have: the colours to give the field.</summary>
    public const int LookCount = OpenTildeFence + 1;

    private readonly StyledRunList _runs = [];
    private readonly List<StyledRun> _fresh = []; // the runs of the lines being read again
    private TextEditor? _editor; // whose text the runs are of, at this version
    private int _version;
    private string _language = "";
    private CodeTokenizer.Traits _traits;
    private bool _blockComments;
    private bool _templates;
    private bool _markdown;
    private bool _rawStrings; // a backslash in a string of several lines escapes nothing

    public StyledRunList Runs => _runs;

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
        if (_editor == editor && _version == editor.TextVersion && _language == language)
        {
            return;
        }

        TextChange? change = editor.ChangeSince(_version);
        if (_editor != editor || _language != language)
        {
            change = null;
        }

        _editor = editor;
        _version = editor.TextVersion;
        LinesRead = 0;
        if (change == null)
        {
            _language = language;
            _traits = CodeTokenizer.TraitsOf(language);
            _blockComments = !CodeTokenizer.IsHashCommented(language)
                && language is not ("json" or "md" or "markdown" or "html" or "xml" or "text" or "txt" or "lua");
            _markdown = language is "md" or "markdown";
            _rawStrings = language is "cs" or "csharp" or "c#" or "go" or "golang";
            _templates = CodeTokenizer.IsTypeScript(language)
                || language is "js" or "jsx" or "mjs" or "cjs" or "javascript" or "go" or "golang";
            _runs.Clear();
        }

        if (language.Length > 0)
        {
            ReadChange(editor.Text, change ?? new TextChange(0, editor.Text.Length, 0));
        }
    }

    /// <summary>What the character at <paramref name="at"/> is, plain where no run is.</summary>
    public CodeToken TokenAt(int at)
    {
        int after = _runs.FirstFrom(at + 1);
        if (after == 0)
        {
            return CodeToken.Plain;
        }

        StyledRun run = _runs[after - 1];
        return at < run.Start + run.Length ? TokenOf(run.Look) : CodeToken.Plain;
    }

    private void ReadChange(ReadOnlySpan<char> text, TextChange change)
    {
        int start = text[..change.Start].LastIndexOf('\n') + 1;
        int first = _runs.FirstFrom(start);
        int open = OpenBefore(first);
        int lineStart = start;
        int past = _runs.Count;
        bool whole = past == 0;
        _fresh.Clear();
        while (lineStart <= text.Length)
        {
            int length = text[lineStart..].IndexOf('\n');
            length = length < 0 ? text.Length - lineStart : length;
            ReadLine(text.Slice(lineStart, length), lineStart, ref open);
            LinesRead++;
            lineStart += length + 1;
            if (whole && _fresh.Count >= MostFreshKept)
            {
                // A whole file's runs go in as they're read, into room for as many more as there have been so far.
                double shareRead = Math.Min(1, lineStart / (double)text.Length);
                _runs.Reserve((int)((first + _fresh.Count) / shareRead));
                _runs.Replace(first, first, CollectionsMarshal.AsSpan(_fresh));
                first += _fresh.Count;
                past = first;
                _fresh.Clear();
            }

            if (lineStart > change.End && lineStart <= text.Length)
            {
                // From here the text is what it was: the runs are too, if they start in the same.
                past = _runs.FirstFrom(lineStart - change.Moved);
                if (OpenBefore(past) == open)
                {
                    break;
                }

                past = _runs.Count;
            }
        }

        _runs.Replace(first, past, CollectionsMarshal.AsSpan(_fresh), change.Moved);
        if (_fresh.Capacity > MostFreshKept)
        {
            _fresh.Clear();
            _fresh.Capacity = 0; // a whole file's, not needed for the lines edited
        }
    }

    private void ReadLine(ReadOnlySpan<char> line, int offset, ref int open)
    {
        if (_markdown)
        {
            ReadMarkdownLine(line, offset, ref open);
            return;
        }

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

            (CodeToken kind, int length) = CodeTokenizer.Next(line, at, _traits);
            if (kind != CodeToken.Plain)
            {
                _fresh.Add(new StyledRun(offset + at, length, (int)kind));
            }

            at += length;
        }
    }

    // A fenced block's lines are one colour, its fences included: what they hold is another language.
    private void ReadMarkdownLine(ReadOnlySpan<char> line, int offset, ref int open)
    {
        char fence = MarkdownHighlighter.FenceOf(line);
        if (open == 0 && fence == '\0')
        {
            MarkdownHighlighter.ReadLine(line, offset, _fresh);
            return;
        }

        bool closes = open != 0 && MarkdownHighlighter.ClosesFence(line, open == OpenTildeFence ? '~' : '`');
        if (open == 0)
        {
            open = fence == '~' ? OpenTildeFence : OpenBacktickFence;
        }

        int look = closes ? (int)CodeToken.String : open;
        open = closes ? 0 : open;
        if (line.Length > 0)
        {
            _fresh.Add(new StyledRun(offset, line.Length, look));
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
}
