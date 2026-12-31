using System.Text;
using CushtyUI.Imaging;

namespace CushtyUI.Text;

/// <summary>What a part of a <see cref="MarkdownDocument"/> is.</summary>
public enum MarkdownPartKind : byte
{
    /// <summary>Paragraphs, headings, lists and quotes, in <see cref="MarkdownPart.Rich"/>.</summary>
    Rich,

    /// <summary>
    /// A fenced code block: <see cref="MarkdownPart.Code"/> and its <see cref="MarkdownPart.Language"/>.
    /// </summary>
    Code,

    /// <summary>A GitHub table: <see cref="MarkdownPart.Table"/>.</summary>
    Table,
}

/// <summary>A table read from Markdown: its header, rows and how each column is aligned.</summary>
public sealed class MarkdownTable
{
    internal MarkdownTable(TextAlign[] alignments, RichTextState[] header, List<RichTextState[]> rows)
    {
        Alignments = alignments;
        Header = header;
        Rows = rows;
    }

    /// <summary>How many columns the table has, which every row is padded or cut to.</summary>
    public int ColumnCount => Alignments.Count;

    /// <summary>Each column's alignment, from the colons in the delimiter row.</summary>
    public IReadOnlyList<TextAlign> Alignments { get; }

    /// <summary>The header's cells, each one paragraph with its inline marks.</summary>
    public IReadOnlyList<RichTextState> Header { get; }

    /// <summary>The body's rows, each <see cref="ColumnCount"/> cells. Cells are for showing: the empty ones are
    /// one state, shared.</summary>
    public IReadOnlyList<RichTextState[]> Rows { get; }
}

/// <summary>One part of a <see cref="MarkdownDocument"/>, in the order they're read.</summary>
public sealed class MarkdownPart
{
    private static int s_nextKey;

    private MarkdownPart(MarkdownPartKind kind) => Kind = kind;

    // Tells this part from every other, and stays with it when Parse keeps it or reads it again in its place: what
    // ui.Markdown keys its row by, and the height laid out for it by.
    internal int Key { get; set; } = Interlocked.Increment(ref s_nextKey);

    /// <summary>What this part is, and so which of its members is set.</summary>
    public MarkdownPartKind Kind { get; }

    /// <summary>The blocks of a <see cref="MarkdownPartKind.Rich"/> part.</summary>
    public RichTextState? Rich { get; private init; }

    /// <summary>A code block's text, its lines joined by '\n', without the fences.</summary>
    public string Code { get; private init; } = "";

    /// <summary>A code block's language, the first word of its info string ("ts"), or "".</summary>
    public string Language { get; private init; } = "";

    // The code as it's drawn: read as it first is, from what the block read before it in its place had.
    internal CodeText CodeText
    {
        get
        {
            _codeText ??= CodeText.Read(Code, Language, _codeBefore);
            _codeBefore = null;
            return _codeText;
        }
    }

    private CodeText? _codeText;
    private CodeText? _codeBefore;

    // This part stands where before stood: the same element, its code's lines kept.
    internal void TakePlaceOf(MarkdownPart before)
    {
        Key = before.Key;
        if (Kind == MarkdownPartKind.Code && before.Kind == Kind && before.Language == Language && before != this)
        {
            _codeBefore = before._codeText ?? before._codeBefore;
        }
    }

    /// <summary>The table of a <see cref="MarkdownPartKind.Table"/> part.</summary>
    public MarkdownTable? Table { get; private init; }

    // How many blocks, table rows or lines of code drawing it takes.
    internal int Rows
    {
        get
        {
            if (_rows == 0)
            {
                _rows = Kind switch
                {
                    MarkdownPartKind.Code => Code.AsSpan().Count('\n') + 1,
                    MarkdownPartKind.Table => Table!.Rows.Count + 1,
                    _ => Rich!.BlockCount,
                };
            }

            return _rows;
        }
    }

    private int _rows;

    // Where in the source the part's reading began, and how far into it the text decides the part: with the source
    // the same up to there, the part reads the same (int.MaxValue while the text after could still change it).
    internal int Start { get; set; }

    internal int Settled { get; set; }

    // Where the text after it starts, at a line's start: what reading goes on from when every part is kept.
    internal int End { get; set; }

    // The table budget spent once the part is read: MarkdownDocument.MaxCells and MaxSlots.
    internal int CellsAfter { get; set; }

    internal int SlotsAfter { get; set; }

    internal static MarkdownPart OfRich(RichTextState rich) => new(MarkdownPartKind.Rich) { Rich = rich };

    internal static MarkdownPart OfCode(string code, string language) =>
        new(MarkdownPartKind.Code) { Code = code, Language = language };

    internal static MarkdownPart OfTable(MarkdownTable table) => new(MarkdownPartKind.Table) { Table = table };
}

/// <summary>
/// Markdown read for showing, as a chat or a document shows it: the blocks a <see cref="RichTextState"/> holds
/// (paragraphs, headings, lists, quotes, with their inline marks and links), and between them what an editor
/// can't hold, fenced code with its language and GitHub's tables. Read once, when the text changes; drawn each
/// render by <c>ui.Markdown</c>, or part by part (<c>ui.RichText</c>, <c>ui.CodeBlock</c>, <c>ui.MarkdownTable</c>)
/// for a page that draws its own code block or table. Prose is a part a block: a paragraph, a heading, a whole list
/// or quote, so a reply read again as it streams in keeps the parts it had (<see cref="Parse"/> with
/// <c>previous</c>).
/// </summary>
public sealed class MarkdownDocument
{
    // Cells read into the document's tables: a state each for those with text, an empty one shared by the rest.
    // Past MaxCells with text, or MaxSlots in all (a reference each), a table ends and its lines are read as text:
    // 6 KB of Markdown, a header of 1,000 columns and 1,000 rows of "|", made a million states and ran the process
    // out of memory.
    private const int MaxCells = 50_000;
    private const int MaxSlots = 2_000_000;
    private readonly List<MarkdownPart> _parts = [];
    private int _cells;
    private int _slots;
    private RichTextState? _emptyCell;

    private MarkdownDocument(string source) => Source = source;

    /// <summary>The Markdown the document was read from.</summary>
    public string Source { get; }

    /// <summary>The document's parts, top to bottom.</summary>
    public IReadOnlyList<MarkdownPart> Parts => _parts;

    // Each part's key, in order: made once, as the parts don't change.
    internal ReadOnlySpan<long> PartKeys
    {
        get
        {
            if (_partKeys == null)
            {
                _partKeys = new long[_parts.Count];
                for (int index = 0; index < _parts.Count; index++)
                {
                    _partKeys[index] = _parts[index].Key;
                }
            }

            return _partKeys;
        }
    }

    private long[]? _partKeys;

    // Whether drawing it takes more than so many blocks, table rows and lines of code.
    internal bool IsLongerThan(int rows)
    {
        foreach (MarkdownPart part in _parts)
        {
            rows -= part.Rows;
            if (rows < 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The address of the link last clicked, or pressed with Enter, in the document as <c>ui.Markdown</c> drew it
    /// with a link message: read it when that message comes. It is the address as written, a relative one too.
    /// </summary>
    public string? LinkClicked { get; internal set; }

    /// <summary>
    /// Loads an image, <c>![text](address)</c>, by its address as written (a relative one too): the image, or null to
    /// show its text. A paragraph of nothing but images (a logo, a row of badges) is drawn as those images, each its
    /// own size up to the text's width; an image amid text is its text, as a link to it. Each address is asked for
    /// once, and the document keeps what came back: the app owns it, to dispose of with the document. Set it before
    /// the document is first drawn.
    /// </summary>
    public Func<string, ImageSource?>? LoadImage { get; set; }

    private Dictionary<string, ImageSource?>? _images;

    // The image at an address, loaded once; null with no loader or none there.
    internal ImageSource? ImageAt(string address)
    {
        if (LoadImage == null)
        {
            return null;
        }

        _images ??= new Dictionary<string, ImageSource?>(StringComparer.Ordinal);
        if (!_images.TryGetValue(address, out ImageSource? image))
        {
            image = LoadImage(address);
            _images[address] = image;
        }

        return image;
    }

    /// <summary>
    /// Reads <paramref name="markdown"/>. Given the document read from it before, <paramref name="previous"/>, the
    /// parts the text before the change still decides are kept, the same objects with their layout and any selection
    /// in them, and only what follows is read again: a reply growing as it streams in costs what its last blocks
    /// cost. <paramref name="previous"/> is given up to the new document (its parts and loaded images are the new
    /// one's), so keep only what this returns.
    /// <para>
    /// <paramref name="streaming"/>: the text is still coming, and what its end leaves half made shows as it will be
    /// once made: an open code span, bold or link closed where the text stops, a fence's or a table's first line held
    /// until the line is whole, a lone <c>*</c> or <c>`</c> at the end held. Read the finished text once without it.
    /// </para>
    /// </summary>
    public static MarkdownDocument Parse(string markdown, MarkdownDocument? previous = null, bool streaming = false)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var document = new MarkdownDocument(markdown) { _streaming = streaming };
        int from = previous == null ? 0 : document.Keep(previous);
        if (from == 0)
        {
            // A definition reaches uses on either side of a fence or a table, which split the text into parts.
            document._references = RichTextState.FindReferences(markdown);
        }

        document.Read(markdown, from);
        if (previous != null)
        {
            // A part read again stands where the one it replaces stood, as the same element: a new key would draw it
            // as one coming in, fading in under the old one fading out, a ghost of its text each piece of a stream.
            // A part that wasn't there before comes in as new.
            int same = Math.Min(document._parts.Count, previous._parts.Count);
            for (int index = 0; index < same; index++)
            {
                document._parts[index].TakePlaceOf(previous._parts[index]);
            }
        }

        return document;
    }

    private bool _streaming;
    private Dictionary<string, string>? _references;
    private readonly List<int> _chunkStarts = [];

    // Takes the parts of previous that markdown still decides; returns where reading goes on, 0 to read it all.
    private int Keep(MarkdownDocument previous)
    {
        string before = previous.Source;
        int same = Source.AsSpan().CommonPrefixLength(before);
        int kept = 0;
        while (kept < previous._parts.Count && previous._parts[kept].Settled <= same)
        {
            kept++;
        }

        if (kept == 0)
        {
            return 0;
        }

        int from = NextStart(previous, kept);
        // A definition added or taken away past here changes links anywhere: all of it is read again.
        if (from == 0
            || Source.AsSpan(from).Contains("]:", StringComparison.Ordinal)
            || before.AsSpan(from).Contains("]:", StringComparison.Ordinal))
        {
            return 0;
        }

        _references = previous._references;
        LoadImage = previous.LoadImage;
        _images = previous._images;
        for (int index = 0; index < kept; index++)
        {
            MarkdownPart part = previous._parts[index];
            Adopt(part);
            _parts.Add(part);
        }

        _cells = previous._parts[kept - 1].CellsAfter;
        _slots = previous._parts[kept - 1].SlotsAfter;
        return from;
    }

    // Where the part after the kept ones began, or the text after the last: the reading goes on from there.
    private static int NextStart(MarkdownDocument previous, int kept) =>
        kept < previous._parts.Count ? previous._parts[kept].Start : previous._parts[kept - 1].End;

    private void Adopt(MarkdownPart part)
    {
        if (part.Rich != null)
        {
            part.Rich.Document = this;
        }

        if (part.Table != null)
        {
            foreach (RichTextState cell in part.Table.Header)
            {
                if (cell.Document != null)
                {
                    cell.Document = this;
                }
            }

            foreach (RichTextState[] row in part.Table.Rows)
            {
                foreach (RichTextState cell in row)
                {
                    if (cell.Document != null)
                    {
                        cell.Document = this;
                    }
                }
            }
        }
    }


    private void Read(string text, int position)
    {
        int prose = -1; // where the prose being gathered starts
        while (true)
        {
            int end = LineEnd(text, position);
            int next = NextLine(text, end);
            ReadOnlySpan<char> line = text.AsSpan(position, end - position);
            if (_streaming && Unfinished(text, next, line))
            {
                // Held until whole: everything from here waits.
                FlushProse(text, prose, position, ended: false);
                return;
            }

            if (FenceOpening(line, out char fence, out int fenceLength, out int indent, out string language))
            {
                FlushProse(text, prose, position, ended: true);
                prose = -1;
                int after = ReadFence(text, next, fence, fenceLength, indent, out string code, out bool closed);
                // A closing line whole ends the fence whatever comes after it.
                int settled = closed && after >= 0 ? after : int.MaxValue;
                AddPart(MarkdownPart.OfCode(code, language), position, after < 0 ? text.Length : after, settled);
                if (after < 0)
                {
                    break;
                }

                position = after;
                continue;
            }

            if (next >= 0 && !InParagraph(text, position)
                && TableStart(line, LineAt(text, next), out TextAlign[]? aligns)
                && Fits(Cells(line), aligns!.Length))
            {
                FlushProse(text, prose, position, ended: true);
                prose = -1;
                int after = ReadTable(text, position, next, aligns!);
                // The line that ended it, whole: a row can't be added to it.
                int tableSettled = after < 0 ? int.MaxValue : Decided(text, after, 1);
                AddPart(_tablePart!, position, after < 0 ? text.Length : after, tableSettled);
                if (after < 0)
                {
                    break;
                }

                position = after;
                continue;
            }

            if (prose < 0)
            {
                prose = position;
            }

            if (next < 0)
            {
                break;
            }

            position = next;
        }

        FlushProse(text, prose, text.Length, ended: false);
    }

    private void AddPart(MarkdownPart part, int start, int end, int settled)
    {
        part.Start = start;
        part.End = end;
        part.Settled = settled;
        part.CellsAfter = _cells;
        part.SlotsAfter = _slots;
        _parts.Add(part);
    }

    // The prose from start to end, a part a chunk the block reader reads on its own as it reads the whole; ended: a
    // fence or a table follows at end, so the last chunk is decided by the lines from there.
    private void FlushProse(string text, int start, int end, bool ended)
    {
        if (start < 0 || start >= end)
        {
            return;
        }

        ReadOnlySpan<char> prose = text.AsSpan(start, end - start);
        if (prose.IsWhiteSpace())
        {
            return;
        }

        _chunkStarts.Clear();
        RichTextState.FindChunkStarts(prose, _chunkStarts);
        for (int chunk = 0; chunk <= _chunkStarts.Count; chunk++)
        {
            int from = start + (chunk == 0 ? 0 : _chunkStarts[chunk - 1]);
            bool last = chunk == _chunkStarts.Count;
            int to = last ? end : start + _chunkStarts[chunk];
            string markdown = text.AsSpan(from, to - from).TrimEnd("\r\n").ToString();
            if (_streaming && last && !ended)
            {
                bool lineOpen = to == text.Length && (text.Length == 0 || text[^1] is not ('\n' or '\r'));
                markdown = MarkdownStreaming.Closed(markdown, lineOpen);
            }

            if (string.IsNullOrWhiteSpace(markdown))
            {
                continue;
            }

            RichTextState rich = RichTextState.FromMarkdown(markdown, _references);
            if (rich.IsEmpty && rich.Block(0).Kind == RichBlockKind.Paragraph)
            {
                // Only definitions, or HTML that goes: nothing to draw (a rule alone is a part, with no text).
                continue;
            }

            rich.Document = this;
            int settled = (last, ended) switch
            {
                (false, _) => StartDecided(text, to),
                (true, true) => Decided(text, to, 2),
                _ => int.MaxValue,
            };
            AddPart(MarkdownPart.OfRich(rich), from, to, settled);
        }
    }

    // How far the text decides what came before next: so many lines from there, whole (a table's start is known from
    // two); int.MaxValue while they may still change.
    private static int Decided(string text, int next, int lines)
    {
        int at = next;
        for (int line = 0; line < lines; line++)
        {
            int end = LineEnd(text, at);
            int after = NextLine(text, end);
            if (after < 0)
            {
                return int.MaxValue;
            }

            at = after;
        }

        return at;
    }

    // How far the text decides that a chunk of prose ends where the next starts: whatever the line there goes on to
    // be, the chunk before it ends there unless it opens a list item, which its first characters rule in or out ("-",
    // "*" or "+" and what follows; up to nine digits, "." or ")" and what follows; any other first character).
    private static int StartDecided(string text, int start)
    {
        int end = LineEnd(text, start);
        ReadOnlySpan<char> line = text.AsSpan(start, end - start);
        int digits = line.IndexOfAnyExceptInRange('0', '9');
        int needed = line[0] switch
        {
            '-' or '*' or '+' => 2,
            >= '0' and <= '9' when digits < 0 => int.MaxValue,
            >= '0' and <= '9' => Math.Min(digits, 10) + 2,
            _ => 1,
        };
        if (line.Length >= needed)
        {
            return start + needed;
        }

        int next = NextLine(text, end);
        return next < 0 ? int.MaxValue : next;
    }

    // While streaming, a line that may still turn into something else: the last, not yet ended, when it's a fence's
    // opening line or the start of one ("``"), or a table's line (its delimiter row not yet come); a table's header
    // too, while the line after it is all there is.
    private static bool Unfinished(string text, int next, ReadOnlySpan<char> line)
    {
        ReadOnlySpan<char> trimmed = line.TrimStart(' ');
        bool lastLine = next < 0;
        if (lastLine && line.Length - trimmed.Length <= 3 && !trimmed.IsEmpty && trimmed[0] is '`' or '~')
        {
            char fence = trimmed[0];
            int run = trimmed.IndexOfAnyExcept(fence);
            ReadOnlySpan<char> info = run < 0 ? default : trimmed[run..];
            bool opening = run < 0 || (run >= 3 && (fence == '~' || !info.Contains('`')));
            if (opening)
            {
                return true;
            }
        }

        if (!trimmed.StartsWith('|'))
        {
            return false;
        }

        if (lastLine)
        {
            return true;
        }

        // The header: what follows is the line being written, whole or not, the table's or nothing yet.
        int afterEnd = LineEnd(text, next);
        ReadOnlySpan<char> following = text.AsSpan(next, afterEnd - next).TrimStart(' ');
        return NextLine(text, afterEnd) < 0
            && (following.IsEmpty || following[0] is '|' or '-' or ':')
            && !TableStart(line, following, out _);
    }

    private static int LineEnd(string text, int start)
    {
        int newline = text.AsSpan(start).IndexOfAny('\n', '\r');
        return newline < 0 ? text.Length : start + newline;
    }

    // Where the line after the one ending at end starts, or -1 when that line is the last. A "\r" last in the text may
    // be the first half of "\r\n": the line isn't known to have ended.
    private static int NextLine(string text, int end)
    {
        if (end >= text.Length || (end == text.Length - 1 && text[end] == '\r'))
        {
            return -1;
        }

        return end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
    }

    private static ReadOnlySpan<char> LineAt(string text, int start) =>
        text.AsSpan(start, LineEnd(text, start) - start);

    // A table may not start in the middle of a paragraph's lines, as GitHub reads it.
    private static bool InParagraph(string text, int start)
    {
        if (start == 0)
        {
            return false;
        }

        int end = start - 1;
        if (text[end] == '\n' && end > 0 && text[end - 1] == '\r')
        {
            end--;
        }

        int lineStart = end;
        while (lineStart > 0 && text[lineStart - 1] is not ('\n' or '\r'))
        {
            lineStart--;
        }

        ReadOnlySpan<char> before = text.AsSpan(lineStart, end - lineStart);
        return !before.IsWhiteSpace() && !before.TrimStart().StartsWith('#');
    }

    // ---- Fenced code ----

    private static bool FenceOpening(
        ReadOnlySpan<char> line, out char fence, out int length, out int indent, out string language)
    {
        fence = '\0';
        length = 0;
        language = "";
        indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        if (indent > 3 || indent >= line.Length || line[indent] is not ('`' or '~'))
        {
            return false;
        }

        fence = line[indent];
        int at = indent;
        while (at < line.Length && line[at] == fence)
        {
            at++;
        }

        length = at - indent;
        if (length < 3)
        {
            return false;
        }

        ReadOnlySpan<char> info = line[at..].Trim();
        if (fence == '`' && info.Contains('`'))
        {
            return false;
        }

        int space = info.IndexOfAny(' ', '\t', '{');
        language = (space < 0 ? info : info[..space]).ToString();
        return true;
    }

    // The fence's lines from start (-1: none) to its closing line; returns where the line after that starts, or -1
    // when the text ends first. While streaming, an open fence's last line is left out while it's blank or only fence
    // characters (it may be the closing line coming), so the block doesn't grow a line and lose it.
    private int ReadFence(string text, int start, char fence, int fenceLength, int indent, out string code,
        out bool closed)
    {
        var builder = new StringBuilder();
        bool first = true;
        closed = false;
        int position = start;
        while (position >= 0)
        {
            int end = LineEnd(text, position);
            int next = NextLine(text, end);
            ReadOnlySpan<char> line = text.AsSpan(position, end - position);
            ReadOnlySpan<char> trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length <= 3 && trimmed.TrimEnd().Length >= fenceLength
                && trimmed.TrimEnd().IndexOfAnyExcept(fence) < 0)
            {
                closed = next >= 0 || !_streaming;
                if (closed)
                {
                    position = next;
                    break;
                }
            }

            if (_streaming && next < 0 && (trimmed.IsEmpty || trimmed.IndexOfAnyExcept(fence) < 0))
            {
                position = -1;
                break;
            }

            int drop = 0;
            while (drop < indent && drop < line.Length && line[drop] == ' ')
            {
                drop++;
            }

            // Lines join with a line break, blank ones at the start too.
            if (!first)
            {
                builder.Append('\n');
            }

            first = false;
            builder.Append(line[drop..]);
            position = next;
        }

        code = builder.ToString();
        return position;
    }

    // ---- Tables ----

    private static bool TableStart(ReadOnlySpan<char> header, ReadOnlySpan<char> delimiter, out TextAlign[]? aligns)
    {
        aligns = null;
        if (!header.Contains('|'))
        {
            return false;
        }

        List<string> marks = Cells(delimiter);
        if (marks.Count == 0 || marks.Count != Cells(header).Count)
        {
            return false;
        }

        aligns = new TextAlign[marks.Count];
        for (int column = 0; column < marks.Count; column++)
        {
            string mark = marks[column];
            string dashes = mark.Trim(':');
            if (dashes.Length == 0 || dashes.AsSpan().IndexOfAnyExcept('-') >= 0)
            {
                return false;
            }

            bool left = mark.StartsWith(':');
            bool right = mark.EndsWith(':');
            aligns[column] = (left, right) switch
            {
                (true, true) => TextAlign.Center,
                (false, true) => TextAlign.End,
                _ => TextAlign.Start,
            };
        }

        return true;
    }

    private MarkdownPart? _tablePart;

    // The table whose header starts at start and delimiter row at delimiter, into _tablePart; returns where the line
    // after it starts, or -1 when the text ends in it.
    private int ReadTable(string text, int start, int delimiter, TextAlign[] aligns)
    {
        RichTextState[] header = Row(Cells(LineAt(text, start)), aligns.Length);
        var rows = new List<RichTextState[]>();
        int position = NextLine(text, LineEnd(text, delimiter));
        while (position >= 0)
        {
            ReadOnlySpan<char> line = LineAt(text, position);
            if (line.IsWhiteSpace() || !line.Contains('|'))
            {
                break;
            }

            List<string> cells = Cells(line);
            if (!Fits(cells, aligns.Length))
            {
                break;
            }

            rows.Add(Row(cells, aligns.Length));
            position = NextLine(text, LineEnd(text, position));
        }

        _tablePart = MarkdownPart.OfTable(new MarkdownTable(aligns, header, rows));
        return position;
    }

    // Whether a row's cells fit the budget, padded or cut to so many columns.
    private bool Fits(List<string> cells, int columns)
    {
        if (_slots + columns > MaxSlots)
        {
            return false;
        }

        int written = 0;
        for (int column = 0; column < columns && column < cells.Count; column++)
        {
            if (cells[column].Length > 0)
            {
                written++;
            }
        }

        return _cells + written <= MaxCells;
    }

    private RichTextState[] Row(List<string> cells, int columns)
    {
        var row = new RichTextState[columns];
        for (int column = 0; column < columns; column++)
        {
            if (column < cells.Count && cells[column].Length > 0)
            {
                row[column] = RichTextState.FromMarkdown(cells[column], _references);
                row[column].Document = this;
                _cells++;
            }
            else
            {
                row[column] = _emptyCell ??= RichTextState.FromMarkdown("");
            }
        }

        _slots += columns;
        return row;
    }

    private static List<string> Cells(ReadOnlySpan<char> line)
    {
        var cells = new List<string>();
        string row = line.Trim().ToString();
        if (row.StartsWith('|'))
        {
            row = row[1..];
        }

        if (row.EndsWith('|') && !row.EndsWith("\\|"))
        {
            row = row[..^1];
        }

        var cell = new StringBuilder();
        for (int at = 0; at < row.Length; at++)
        {
            char character = row[at];
            if (character == '\\' && at + 1 < row.Length && row[at + 1] == '|')
            {
                cell.Append('|');
                at++;
                continue;
            }

            // An escaped backtick is the cell's text, opening no code span; the escape stays for the cell's reader.
            if (character == '\\' && at + 1 < row.Length && row[at + 1] == '`')
            {
                cell.Append(row, at, 2);
                at++;
                continue;
            }

            // A code span, opened by a run of backticks and closed by a run as long, is kept whole, its pipes too; a
            // run with none as long after it is backticks.
            if (character == '`')
            {
                int run = TickRun(row, at);
                int close = CloseOfTicks(row, at + run, run);
                int end = close >= 0 ? close + run : at + run;
                cell.Append(row, at, end - at);
                at = end - 1;
                continue;
            }

            if (character == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                continue;
            }

            cell.Append(character);
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    private static int TickRun(string row, int at)
    {
        int end = at;
        while (end < row.Length && row[end] == '`')
        {
            end++;
        }

        return end - at;
    }

    // Where the next run of exactly this many backticks starts from here, or -1.
    private static int CloseOfTicks(string row, int from, int run)
    {
        for (int at = from; at < row.Length;)
        {
            if (row[at] != '`')
            {
                at++;
                continue;
            }

            int length = TickRun(row, at);
            if (length == run)
            {
                return at;
            }

            at += length;
        }

        return -1;
    }
}
