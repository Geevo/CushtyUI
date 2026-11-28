using System.Runtime.CompilerServices;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>The colours code is highlighted in, one for each <see cref="CodeToken"/>.</summary>
public record struct CodeColors(
    ColorF Plain,
    ColorF Keyword,
    ColorF String,
    ColorF Number,
    ColorF Comment,
    ColorF Function,
    ColorF Type,
    ColorF Punctuation)
{
    /// <summary>GitHub's colours, light and dark, with the theme's text for plain code.</summary>
    public static CodeColors For(Theme theme) => theme.IsDark
        ? new(theme.Text, Rgb(0xff7b72), Rgb(0xa5d6ff), Rgb(0x79c0ff), Rgb(0x8b949e), Rgb(0xd2a8ff), Rgb(0xffa657),
            theme.MutedText)
        : new(theme.Text, Rgb(0xcf222e), Rgb(0x0a3069), Rgb(0x0550ae), Rgb(0x6e7781), Rgb(0x8250df), Rgb(0x953800),
            theme.MutedText);

    /// <summary>Operators (<c>=&gt;</c>, <c>*</c>); unset, they take <see cref="Punctuation"/>'s colour.</summary>
    public ColorF Operator { get; init; }

    public readonly ColorF Of(CodeToken token) => token switch
    {
        CodeToken.Operator => Operator.A > 0 ? Operator : Punctuation,
        CodeToken.Keyword => Keyword,
        CodeToken.String => String,
        CodeToken.Number => Number,
        CodeToken.Comment => Comment,
        CodeToken.Function => Function,
        CodeToken.Type => Type,
        CodeToken.Punctuation => Punctuation,
        _ => Plain,
    };

    internal readonly bool IsSet => Plain.A > 0;

    private static ColorF Rgb(uint rgb) => ColorF.FromRgb(rgb);
}

// Markdown for showing, not editing: a RichTextState's blocks drawn as the editor draws them but read-only (the
// text selectable), and the parts an editor can't hold, code blocks highlighted by CodeTokenizer and tables.
public sealed partial class Ui<TMsg>
{
    /// <summary>A code block's line height against its text size.</summary>
    public const float CodeLineHeight = 1.375f;

    /// <summary>
    /// <paramref name="state"/>'s blocks, read-only: paragraphs, headings, lists, quotes and code as the rich text
    /// editor draws them, the text selectable and copied with Ctrl+C. Read the state once (from Markdown, say) and
    /// keep it; each render draws it again without reading anything.
    /// </summary>
    private Element<TMsg> RichTextCore(
        RichTextState state, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(state);
        Source(callerFile, callerLine, callerMember);
        return DrawRichText(state, style);
    }

    /// <summary>
    /// <paramref name="state"/>'s blocks, read-only, as <c>RichText</c>, its
    /// links Tab stops read as links: a click on one, or Enter, sets <see cref="RichTextState.LinkClicked"/> to its
    /// address and delivers <paramref name="link"/>. The app opens it (<c>ui.OpenUrl</c> for a web address) or
    /// follows a relative one itself.
    /// </summary>
    private Element<TMsg> RichTextCore(
        RichTextState state, TMsg link, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(state);
        Source(callerFile, callerLine, callerMember);
        (bool links, TMsg message) = (_richLinks, _richLinkMessage);
        (_richLinks, _richLinkMessage) = (true, link);
        Element<TMsg> root = DrawRichText(state, style);
        (_richLinks, _richLinkMessage) = (links, message);
        return root;
    }

    private Element<TMsg> DrawRichText(RichTextState state, RichTextStyle style)
    {
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : Theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : Theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : Theme.Accent;
        Element<TMsg> root = ColumnCore().Selectable().FillWidth();
        using (root.Begin())
        {
            // A screen reader goes by list and by quote: a list's items are in a list, a level deeper in a list of
            // its own inside the one round it, and a run of quoted blocks is a group.
            Span<int> lists = stackalloc int[RichTextState.MaxLevel + 1];
            int listsOpen = 0, quote = -1;
            var before = (RichBlockKind)255;
            for (int blockIndex = 0; blockIndex < state.BlockCount; blockIndex++)
            {
                RichBlock block = state.Block(blockIndex);
                int id = state.BlockId(blockIndex);
                int depth = block.IsList ? Math.Min(block.Level + 1, lists.Length) : 0;
                while (listsOpen > depth)
                {
                    Close(lists[--listsOpen]);
                }

                if (quote >= 0 && block.Kind != RichBlockKind.Quote)
                {
                    Close(quote);
                    quote = -1;
                }

                while (listsOpen < depth)
                {
                    // Keyed apart from the blocks' rows, by the first item's block and how deep.
                    Element<TMsg> list = ColumnCore().Key(-((id * 16) + listsOpen + 1)).FillWidth().Role(Role.List);
                    Push(list.Index);
                    lists[listsOpen++] = list.Index;
                }

                if (quote < 0 && block.Kind == RichBlockKind.Quote)
                {
                    Element<TMsg> group = ColumnCore().Key(-(id * 16)).FillWidth().Role(Role.BlockQuote);
                    Push(group.Index);
                    quote = group.Index;
                }

                RichBlockRow(state, blockIndex, block, before, in style, size, color, linkColor, null, editable: false);
                before = block.Kind;
            }

            while (listsOpen > 0)
            {
                Close(lists[--listsOpen]);
            }

            if (quote >= 0)
            {
                Close(quote);
            }
        }

        return root;
    }

    /// <summary>
    /// <paramref name="code"/> in the style's code font, coloured by <see cref="CodeTokenizer"/> for
    /// <paramref name="language"/> ("ts", "cs", "py"; "" for none), on the code fill; a long line scrolls sideways
    /// rather than wrapping, with a scrollbar that shows when one does. A page that wants a header over it (the
    /// language, a copy button) puts this in its own card with <c>fill</c> and <c>padding</c> set to none.
    /// </summary>
    private Element<TMsg> CodeBlockCore(
        string code, string language = "", RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(code);
        Source(callerFile, callerLine, callerMember);
        style = style.WithFaces();
        float size;
        if (style.CodeSize > 0)
        {
            size = style.CodeSize;
        }
        else if (style.Size > 0)
        {
            size = style.Size;
        }
        else
        {
            size = Theme.FontSize;
        }

        CodeColors colors = style.Syntax.IsSet ? style.Syntax : CodeColors.For(Theme);
        Element<TMsg> root = ColumnCore()
            .FillWidth()
            .Scroll(ScrollMode.Horizontal)
            .Scrollbars()
            .Fill(style.CodeFill.A > 0 ? style.CodeFill : Theme.Hover)
            .Radius(6)
            .Padding(12, 10)
            .Selectable();
        using (root.Begin())
        {
            Element<TMsg> lines = ParagraphCore()
                .Font(style.Code ?? style.Regular)
                .FontSize(size)
                .LineHeight(CodeLineHeight)
                .TextDirection(TextDirection.LeftToRight)
                .TextColor(colors.Plain);
            using (lines.Begin())
            {
                for (int at = 0; at < code.Length;)
                {
                    (CodeToken kind, int length) = CodeTokenizer.Next(code, at, language);
                    int start = CharCount;
                    AppendChars(code.AsSpan(at, length));
                    Element<TMsg> span = NewSpan(start);
                    if (kind != CodeToken.Plain)
                    {
                        span.TextColor(colors.Of(kind));
                    }

                    at += length;
                }
            }
        }

        return root;
    }

    /// <summary>
    /// A table read from Markdown: a header row in bold, a rule under it and between rows, each cell's inline
    /// marks kept. Columns share the width by how much each holds, as a browser's table does.
    /// </summary>
    private Element<TMsg> MarkdownTableCore(
        MarkdownTable table, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(table);
        Source(callerFile, callerLine, callerMember);
        return DrawMarkdownTable(table, style);
    }

    /// <summary>
    /// A table read from Markdown, as <c>MarkdownTable</c>, its links taking
    /// <paramref name="link"/> as <c>RichText</c>'s do.
    /// </summary>
    private Element<TMsg> MarkdownTableCore(
        MarkdownTable table, TMsg link, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(table);
        Source(callerFile, callerLine, callerMember);
        (bool links, TMsg message) = (_richLinks, _richLinkMessage);
        (_richLinks, _richLinkMessage) = (true, link);
        Element<TMsg> root = DrawMarkdownTable(table, style);
        (_richLinks, _richLinkMessage) = (links, message);
        return root;
    }

    private Element<TMsg> DrawMarkdownTable(MarkdownTable table, RichTextStyle style)
    {
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : Theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : Theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : Theme.Accent;
        ColorF rule = style.RuleColor.A > 0 ? style.RuleColor : Theme.Border;
        Span<Track> tracks = stackalloc Track[Math.Min(table.ColumnCount, 32)];
        for (int column = 0; column < tracks.Length; column++)
        {
            tracks[column] = Track.Fr(ColumnWeight(table, column));
        }

        Element<TMsg> root = ColumnCore().FillWidth().Selectable().Role(Role.Table);
        using (root.Begin())
        {
            TableLine(table.Header, -1, table, tracks, in style, size, color, linkColor, rule, header: true);
            for (int row = 0; row < table.Rows.Count; row++)
            {
                TableLine(table.Rows[row], row, table, tracks, in style, size, color, linkColor, rule, header: false);
            }
        }

        return root;
    }

    // A column's share: the most characters a cell in it holds, as a browser gives a column the width its widest
    // content wants and shares out the rest in the same proportion.
    private static float ColumnWeight(MarkdownTable table, int column)
    {
        int most = table.Header[column].Length;
        // A for loop: foreach over the IReadOnlyList would box its enumerator, a column at a time, every render.
        for (int row = 0; row < table.Rows.Count; row++)
        {
            most = Math.Max(most, table.Rows[row][column].Length);
        }

        return most + 4;
    }

    private void TableLine(IReadOnlyList<RichTextState> cells, int row, MarkdownTable table, ReadOnlySpan<Track> tracks,
        in RichTextStyle style, float size, ColorF color, ColorF linkColor, ColorF rule, bool header)
    {
        Element<TMsg> line = GridCore().Key(row + 1).FillWidth().Columns(tracks).Role(Role.TableRow)
            .Border(new Edges(0, 0, 0, 1), rule);
        using (line.Begin())
        {
            for (int column = 0; column < tracks.Length; column++)
            {
                RichTextState cell = cells[column];
                Element<TMsg> para = ParagraphCore()
                    .Key(column)
                    .Wrap()
                    .Padding(new Edges(0, 8, 12, 8))
                    .TextAlign(table.Alignments[column])
                    .Font(header ? style.Bold : style.Regular)
                    .FontSize(size)
                    .TextColor(color)
                    .Role(header ? Role.ColumnHeader : Role.TableCell);
                if (style.LineHeight > 0)
                {
                    para.LineHeight(style.LineHeight);
                }

                using (para.Begin())
                {
                    if (cell.BlockCount > 0)
                    {
                        RichSpans(
                            cell, 0, cell.Block(0), header ? style with { Regular = style.Bold } : style, linkColor);
                    }
                }
            }
        }
    }

    /// <summary>
    /// A Markdown document drawn whole: its rich parts as <see cref="RichText"/>, its code as
    /// <see cref="CodeBlock"/> and its tables as <see cref="MarkdownTable"/>, a paragraph's space apart. A page
    /// that draws its own code blocks or tables goes through <see cref="MarkdownDocument.Parts"/> itself.
    /// </summary>
    private Element<TMsg> MarkdownCore(
        MarkdownDocument document, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(document);
        Source(callerFile, callerLine, callerMember);
        return DrawMarkdown(document, style, callerFile, callerLine);
    }

    /// <summary>
    /// A Markdown document drawn whole, as <c>Markdown</c>, its links Tab
    /// stops read as links: a click on one, or Enter, sets <see cref="MarkdownDocument.LinkClicked"/> to its address
    /// as written and delivers <paramref name="link"/>. The app opens a web address with <c>ui.OpenUrl</c> and
    /// follows a relative one itself, as into an archive or a folder.
    /// </summary>
    private Element<TMsg> MarkdownCore(
        MarkdownDocument document, TMsg link, RichTextStyle style = default, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(document);
        Source(callerFile, callerLine, callerMember);
        (bool links, TMsg message) = (_richLinks, _richLinkMessage);
        (_richLinks, _richLinkMessage) = (true, link);
        Element<TMsg> root = DrawMarkdown(document, style, callerFile, callerLine);
        (_richLinks, _richLinkMessage) = (links, message);
        return root;
    }

    private Element<TMsg> DrawMarkdown(
        MarkdownDocument document, RichTextStyle style, string callerFile, int callerLine)
    {
        float size = style.Size > 0 ? style.Size : Theme.FontSize;
        Element<TMsg> root = ColumnCore().FillWidth().Gap(MathF.Round(size * 0.75f));
        using (root.Begin())
        {
            IReadOnlyList<MarkdownPart> parts = document.Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                MarkdownPart part = parts[i];
                Element<TMsg> drawn = part.Kind switch
                {
                    MarkdownPartKind.Code => CodeBlockCore(part.Code, part.Language, style, callerFile, callerLine),
                    MarkdownPartKind.Table => MarkdownTableCore(part.Table!, style, callerFile, callerLine),
                    _ => RichTextCore(part.Rich!, style, callerFile, callerLine),
                };
                drawn.Key(i);
            }
        }

        return root;
    }
}
