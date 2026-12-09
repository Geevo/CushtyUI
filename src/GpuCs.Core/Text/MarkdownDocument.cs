using System.Text;
using GpuCs.Imaging;

namespace GpuCs.Text;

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
    private MarkdownPart(MarkdownPartKind kind) => Kind = kind;

    public MarkdownPartKind Kind { get; }

    /// <summary>The blocks of a <see cref="MarkdownPartKind.Rich"/> part.</summary>
    public RichTextState? Rich { get; private init; }

    /// <summary>A code block's text, its lines joined by '\n', without the fences.</summary>
    public string Code { get; private init; } = "";

    /// <summary>A code block's language, the first word of its info string ("ts"), or "".</summary>
    public string Language { get; private init; } = "";

    /// <summary>The table of a <see cref="MarkdownPartKind.Table"/> part.</summary>
    public MarkdownTable? Table { get; private init; }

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
/// for a page that draws its own code block or table.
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

    public IReadOnlyList<MarkdownPart> Parts => _parts;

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

    /// <summary>Reads <paramref name="markdown"/>.</summary>
    public static MarkdownDocument Parse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var document = new MarkdownDocument(markdown);
        document.Read(markdown);
        return document;
    }

    private void Read(string markdown)
    {
        // A definition reaches uses on either side of a fence or a table, which split the text into parts.
        _references = RichTextState.FindReferences(markdown);
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var rich = new StringBuilder();
        int lineIndex = 0;
        while (lineIndex < lines.Length)
        {
            string line = lines[lineIndex];
            if (FenceOpening(line, out char fence, out int fenceLength, out int indent, out string language))
            {
                lineIndex = ReadFence(lines, lineIndex + 1, fence, fenceLength, indent, out string code);
                FlushRich(rich);
                _parts.Add(MarkdownPart.OfCode(code, language));
                continue;
            }

            if (lineIndex + 1 < lines.Length && !InParagraph(lines, lineIndex)
                && TableStart(line, lines[lineIndex + 1], out TextAlign[]? aligns) && Fits(Cells(line), aligns!.Length))
            {
                FlushRich(rich);
                lineIndex = ReadTable(lines, lineIndex, aligns!);
                continue;
            }

            rich.Append(line).Append('\n');
            lineIndex++;
        }

        FlushRich(rich);
    }

    private Dictionary<string, string>? _references;

    private void FlushRich(StringBuilder rich)
    {
        if (string.IsNullOrWhiteSpace(rich.ToString()))
        {
            rich.Clear();
            return;
        }

        RichTextState part = RichTextState.FromMarkdown(rich.ToString().TrimEnd('\n'), _references);
        rich.Clear();
        if (part.IsEmpty)
        {
            // Only definitions, or HTML that goes: nothing to draw.
            return;
        }

        part.Document = this;
        _parts.Add(MarkdownPart.OfRich(part));
    }

    // A table may not start in the middle of a paragraph's lines, as GitHub reads it.
    private static bool InParagraph(string[] lines, int lineIndex) =>
        lineIndex > 0
            && !string.IsNullOrWhiteSpace(lines[lineIndex - 1])
            && !lines[lineIndex - 1].TrimStart().StartsWith('#');

    // ---- Fenced code ----

    private static bool FenceOpening(string line, out char fence, out int length, out int indent, out string language)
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

        string info = line[at..].Trim();
        if (fence == '`' && info.Contains('`'))
        {
            return false;
        }

        int space = info.IndexOfAny([' ', '\t', '{']);
        language = space < 0 ? info : info[..space];
        return true;
    }

    private static int ReadFence(string[] lines, int lineIndex, char fence, int fenceLength, int indent,
        out string code)
    {
        var text = new StringBuilder();
        bool first = true;
        for (; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex];
            string trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length <= 3 && trimmed.Length >= fenceLength
                && trimmed.AsSpan().TrimEnd().IndexOfAnyExcept(fence) < 0 && trimmed.TrimEnd().Length >= fenceLength)
            {
                lineIndex++;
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
                text.Append('\n');
            }

            first = false;
            text.Append(line, drop, line.Length - drop);
        }

        code = text.ToString();
        return lineIndex;
    }

    // ---- Tables ----

    private static bool TableStart(string header, string delimiter, out TextAlign[]? aligns)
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

    private int ReadTable(string[] lines, int lineIndex, TextAlign[] aligns)
    {
        RichTextState[] header = Row(Cells(lines[lineIndex]), aligns.Length);
        var rows = new List<RichTextState[]>();
        lineIndex += 2;
        while (lineIndex < lines.Length
            && !string.IsNullOrWhiteSpace(lines[lineIndex])
            && lines[lineIndex].Contains('|'))
        {
            List<string> cells = Cells(lines[lineIndex]);
            if (!Fits(cells, aligns.Length))
            {
                break;
            }

            rows.Add(Row(cells, aligns.Length));
            lineIndex++;
        }

        _parts.Add(MarkdownPart.OfTable(new MarkdownTable(aligns, header, rows)));
        return lineIndex;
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

    private static List<string> Cells(string line)
    {
        var cells = new List<string>();
        string row = line.Trim();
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
