using System.Runtime.CompilerServices;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI;

public static partial class UiComponents
{
    private readonly record struct LinkContext<TMsg>(bool Enabled, TMsg Message) where TMsg : struct;

    [InlineArray(RichTextState.MaxLevel + 1)]
    private struct ElementStack<TMsg> where TMsg : struct
    {
        private Element<TMsg> _first;
    }

    /// <summary>Read-only rich text blocks: paragraphs, headings, lists, quotes, and code.</summary>
    private static Element<TMsg> RichTextCore<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        RichTextStyle style = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        return DrawRichText(ui, state, style, default, callerFile, callerLine, callerMember);
    }

    /// <summary>Read-only rich text blocks whose links are interactive Tab stops.</summary>
    private static Element<TMsg> RichTextCore<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        TMsg link,
        RichTextStyle style = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        return DrawRichText(ui, state, style, new LinkContext<TMsg>(true, link), callerFile, callerLine, callerMember);
    }

    // No block before: the first block of a text has no space above it.
    private const RichBlockKind NoBlock = (RichBlockKind)255;

    // after: the kind of the block drawn just before, in a Markdown document's part before this one, spaced from it as
    // a text spaces its own blocks. selectable: false for a part of a document, which selects as one.
    private static Element<TMsg> DrawRichText<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        RichTextStyle style,
        LinkContext<TMsg> links,
        string callerFile,
        int callerLine,
        string callerMember,
        RichBlockKind after = NoBlock,
        bool selectable = true) where TMsg : struct
    {
        Theme theme = ui.Theme;
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : theme.Accent;
        Element<TMsg> root = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .Selectable(selectable)
            .FillWidth();
        using (Container<TMsg> open = ui.Open(root))
        {
            int first = 0;
            int end = state.BlockCount;
            if (end > DrawnWhole)
            {
                // Of a long text, what's near the view: the rest stands as space.
                VirtualWindow rows = open.RowsNearView(state.RowKeys);
                first = state.RowStart(rows.First);
                end = state.RowStart(rows.End);
            }

            var lists = new ElementStack<TMsg>();
            int listsOpen = 0;
            bool quoteOpen = false;
            Element<TMsg> quote = default;
            RichBlockKind before = first > 0 ? state.Block(first - 1).Kind : after;
            for (int blockIndex = first; blockIndex < end; blockIndex++)
            {
                RichBlock block = state.Block(blockIndex);
                int id = state.BlockId(blockIndex);
                int depth = block.IsList ? Math.Min(block.Level + 1, RichTextState.MaxLevel + 1) : 0;
                while (listsOpen > depth)
                {
                    ui.Close(lists[--listsOpen]);
                }

                if (quoteOpen && block.Kind != RichBlockKind.Quote)
                {
                    ui.Close(quote);
                    quoteOpen = false;
                }

                while (listsOpen < depth)
                {
                    Element<TMsg> list = ui.Box(id: -((id * 16) + listsOpen + 1), role: Role.List)
                        .Direction(Axis.Column)
                        .FillWidth();
                    ui.Open(list);
                    lists[listsOpen++] = list;
                }

                if (!quoteOpen && block.Kind == RichBlockKind.Quote)
                {
                    quote = ui.Box(id: -(id * 16), role: Role.BlockQuote).Direction(Axis.Column).FillWidth();
                    ui.Open(quote);
                    quoteOpen = true;
                }

                RichBlockRow(
                    ui, state, blockIndex, block, before, in style, size, color, linkColor, null,
                    editable: false, links);
                before = block.Kind;
            }

            while (listsOpen > 0)
            {
                ui.Close(lists[--listsOpen]);
            }

            if (quoteOpen)
            {
                ui.Close(quote);
            }
        }

        return root;
    }

    /// <summary>Syntax-highlighted code block that scrolls sideways when lines overflow.</summary>
    private static Element<TMsg> CodeBlockCore<TMsg>(
        Ui<TMsg> ui,
        string code,
        string language = "",
        RichTextStyle style = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        DrawCodeBlock(ui, code, language, null, style, selectable: true, callerFile, callerLine, callerMember);

    // text: the code already read, of a document that keeps it from render to render; null to read it here.
    private static Element<TMsg> DrawCodeBlock<TMsg>(
        Ui<TMsg> ui,
        string code,
        string language,
        CodeText? text,
        RichTextStyle style,
        bool selectable,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(code);
        Theme theme = ui.Theme;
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
            size = theme.FontSize;
        }

        CodeColors colors = style.Syntax.IsSet ? style.Syntax : CodeColors.For(theme);
        ScrollMode sideways = style.WrapCode ? ScrollMode.None : ScrollMode.Horizontal;
        Element<TMsg> root = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Scroll(sideways)
            .Scrollbars()
            .Fill(style.CodeFill.A > 0 ? style.CodeFill : theme.Hover)
            .Radius(6)
            .PadX(12).PadY(10)
            .Selectable(selectable);
        if (style.CodeBorder.A > 0)
        {
            root.Border(1, style.CodeBorder);
        }

        using (ui.Open(root))
        {
            if (text != null)
            {
                CodePieces(ui, text, in style, size, in colors);
                return root;
            }

            using (ui.Paragraph()
                .Wrap(style.WrapCode)
                .Font(style.Code ?? style.Regular)
                .FontSize(size)
                .LineHeight(style.CodeLineHeight > 0 ? style.CodeLineHeight : Ui<TMsg>.CodeLineHeight)
                .TextDirection(TextDirection.LeftToRight)
                .TextColor(colors.Plain))
            {
                for (int at = 0; at < code.Length;)
                {
                    (CodeToken kind, int length) = CodeTokenizer.Next(code, at, language);
                    Element<TMsg> span = ui.Span(code.AsSpan(at, length));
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

    // The code's pieces, a paragraph each that keeps its spans while its piece is the same one, and one text to select,
    // copy and read. A new one is there at once, as a line added to a piece is, rather than fading in.
    private static void CodePieces<TMsg>(
        Ui<TMsg> ui, CodeText text, in RichTextStyle style, float size, in CodeColors colors) where TMsg : struct
    {
        Span<SpanLook> looks = stackalloc SpanLook[(int)CodeToken.Constant + 1];
        for (int token = 0; token < looks.Length; token++)
        {
            looks[token] = new SpanLook(colors.Of((CodeToken)token));
        }

        IReadOnlyList<StyledText> pieces = text.Pieces;
        for (int piece = 0; piece < pieces.Count; piece++)
        {
            ui.Paragraph(pieces[piece], looks, id: piece)
                .ContinuesText()
                .Wrap(style.WrapCode)
                .Font(style.Code ?? style.Regular)
                .FontSize(size)
                .LineHeight(style.CodeLineHeight > 0 ? style.CodeLineHeight : Ui<TMsg>.CodeLineHeight)
                .TextDirection(TextDirection.LeftToRight)
                .TextColor(colors.Plain)
                .Transition(Transition.None);
        }
    }

    /// <summary>A table read from Markdown with header row and proportional column widths.</summary>
    private static Element<TMsg> MarkdownTableCore<TMsg>(
        Ui<TMsg> ui,
        MarkdownTable table,
        RichTextStyle style = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(table);
        return DrawMarkdownTable(ui, table, style, default, callerFile, callerLine, callerMember);
    }

    /// <summary>A table read from Markdown whose links are interactive.</summary>
    private static Element<TMsg> MarkdownTableCore<TMsg>(
        Ui<TMsg> ui,
        MarkdownTable table,
        TMsg link,
        RichTextStyle style = default,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(table);
        return DrawMarkdownTable(
            ui, table, style, new LinkContext<TMsg>(true, link), callerFile, callerLine, callerMember);
    }

    private static Element<TMsg> DrawMarkdownTable<TMsg>(
        Ui<TMsg> ui,
        MarkdownTable table,
        RichTextStyle style,
        LinkContext<TMsg> links,
        string callerFile,
        int callerLine,
        string callerMember,
        bool selectable = true) where TMsg : struct
    {
        Theme theme = ui.Theme;
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : theme.Accent;
        ColorF rule = style.RuleColor.A > 0 ? style.RuleColor : theme.Border;
        Span<Track> tracks = stackalloc Track[Math.Min(table.ColumnCount, 32)];
        for (int column = 0; column < tracks.Length; column++)
        {
            tracks[column] = Track.Fr(MarkdownColumnWeight(table, column));
        }

        Element<TMsg> root = ui.Box(
                role: Role.Table,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Selectable(selectable);
        using (ui.Open(root))
        {
            MarkdownTableLine(
                ui, table.Header, -1, table, tracks, in style, size, color, linkColor, rule, header: true, links);
            for (int row = 0; row < table.Rows.Count; row++)
            {
                MarkdownTableLine(
                    ui, table.Rows[row], row, table, tracks, in style, size, color, linkColor, rule,
                    header: false, links);
            }
        }

        return root;
    }

    private static float MarkdownColumnWeight(MarkdownTable table, int column)
    {
        int most = table.Header[column].Length;
        for (int row = 0; row < table.Rows.Count; row++)
        {
            most = Math.Max(most, table.Rows[row][column].Length);
        }

        return most + 4;
    }

    private static void MarkdownTableLine<TMsg>(
        Ui<TMsg> ui,
        IReadOnlyList<RichTextState> cells,
        int row,
        MarkdownTable table,
        ReadOnlySpan<Track> tracks,
        in RichTextStyle style,
        float size,
        ColorF color,
        ColorF linkColor,
        ColorF rule,
        bool header,
        LinkContext<TMsg> links) where TMsg : struct
    {
        using (ui.Grid(id: row + 1, role: Role.TableRow)
            .FillWidth()
            .Columns(tracks)
            .Border(new Edges(0, 0, 0, 1), rule))
        {
            for (int column = 0; column < tracks.Length; column++)
            {
                RichTextState cell = cells[column];
                Container<TMsg> para = ui.Paragraph(id: column, role: header ? Role.ColumnHeader : Role.TableCell)
                    .Wrap()
                    .PadEnd(12).PadY(8)
                    .TextAlign(table.Alignments[column])
                    .Font(header ? style.Bold : style.Regular)
                    .FontSize(size)
                    .TextColor(color);
                if (style.LineHeight > 0)
                {
                    para.LineHeight(style.LineHeight);
                }

                using (para)
                {
                    if (cell.BlockCount > 0)
                    {
                        RichSpans(
                            ui, cell, 0, cell.Block(0), header ? style with { Regular = style.Bold } : style,
                            linkColor, links);
                    }
                }
            }
        }
    }

    /// <summary>
    /// A Markdown document rendered whole: rich blocks, code blocks, and tables. Given <paramref name="codeBlocks"/>,
    /// each fenced code block goes to it first (its <see cref="MarkdownPart.Language"/> and
    /// <see cref="MarkdownPart.Code"/>), to draw in its place with the usual calls, a diagram for a <c>mermaid</c>
    /// block, say: it returns true if it drew the block, or false, having drawn nothing, to show it as code.
    /// </summary>
    private static Element<TMsg> MarkdownCore<TMsg>(
        Ui<TMsg> ui,
        MarkdownDocument document,
        RichTextStyle style = default,
        Func<MarkdownPart, bool>? codeBlocks = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(document);
        return DrawMarkdown(ui, document, style, default, codeBlocks, callerFile, callerLine, callerMember);
    }

    /// <summary>
    /// A Markdown document rendered whole whose links are interactive, its fenced code blocks given to
    /// <paramref name="codeBlocks"/> first as the other overload does.
    /// </summary>
    private static Element<TMsg> MarkdownCore<TMsg>(
        Ui<TMsg> ui,
        MarkdownDocument document,
        TMsg link,
        RichTextStyle style = default,
        Func<MarkdownPart, bool>? codeBlocks = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(document);
        return DrawMarkdown(
            ui, document, style, new LinkContext<TMsg>(true, link), codeBlocks, callerFile, callerLine, callerMember);
    }

    private static Element<TMsg> DrawMarkdown<TMsg>(
        Ui<TMsg> ui,
        MarkdownDocument document,
        RichTextStyle style,
        LinkContext<TMsg> links,
        Func<MarkdownPart, bool>? codeBlocks,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        float size = style.Size > 0 ? style.Size : ui.Theme.FontSize;
        float gap = MathF.Round(size * 0.75f);
        // The document selects as one text: prose is a part a block, and a selection runs across them as it did when
        // a run of prose was one part.
        Element<TMsg> root = ui.Box(callerFile: callerFile, callerLine: callerLine, callerMember: callerMember)
            .Direction(Axis.Column)
            .FillWidth()
            .Selectable();
        using (Container<TMsg> open = ui.Open(root))
        {
            IReadOnlyList<MarkdownPart> parts = document.Parts;
            VirtualWindow rows = new(0, parts.Count);
            if (parts.Count > DrawnWhole || document.IsLongerThan(RowsDrawnWhole))
            {
                // A long document is drawn near what its scroller shows, the parts above and below standing as space.
                rows = open.RowsNearView(document.PartKeys);
            }

            for (int i = rows.First; i < rows.End; i++)
            {
                MarkdownPart part = parts[i];
                // Prose after prose is spaced as one text spaces its blocks; anything else by the document's gap.
                MarkdownPart? previous = i > 0 ? parts[i - 1] : null;
                bool prose = part.Kind == MarkdownPartKind.Rich && previous?.Kind == MarkdownPartKind.Rich;
                RichBlockKind after = prose ? LastBlockKind(previous!.Rich!) : NoBlock;
                float top = i == 0 || prose ? 0 : gap;
                using (ui.Open(ui.Box(id: i).Direction(Axis.Column).FillWidth().PadTop(top)))
                {
                    switch (part.Kind)
                    {
                        case MarkdownPartKind.Code when codeBlocks?.Invoke(part) == true:
                            break;
                        case MarkdownPartKind.Code:
                            DrawCodeBlock(
                                ui, part.Code, part.Language, part.CodeText, style, selectable: false, callerFile,
                                callerLine, callerMember);
                            break;
                        case MarkdownPartKind.Table:
                            DrawMarkdownTable(
                                ui, part.Table!, style, links, callerFile, callerLine, callerMember, selectable: false);
                            break;
                        default:
                            DrawRichText(
                                ui, part.Rich!, style, links, callerFile, callerLine, callerMember, after,
                                selectable: false);
                            break;
                    }
                }
            }
        }

        return root;
    }

    // A document of up to so many parts is drawn whole: one of more, near the view (Ui.RowsNearView).
    private const int DrawnWhole = 48;

    // One of few parts is drawn whole too, up to so many blocks, table rows and lines of code. That is about the four
    // screens drawn near the view, so a shorter one would be drawn again as it's scrolled and leave nothing out.
    private const int RowsDrawnWhole = 160;

    private static RichBlockKind LastBlockKind(RichTextState state) =>
        state.BlockCount > 0 ? state.Block(state.BlockCount - 1).Kind : NoBlock;

    /// <summary>A rich-text editor with link support.</summary>
    private static Element<TMsg> RichTextEditorCore<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        TMsg changed,
        TMsg link,
        RichTextStyle style = default,
        string? placeholder = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildRichTextEditor(
            ui, state, changed, link, hasLink: true, style, placeholder, callerFile, callerLine, callerMember);

    /// <summary>A rich-text editor.</summary>
    private static Element<TMsg> RichTextEditorCore<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        TMsg changed,
        RichTextStyle style = default,
        string? placeholder = null,
        [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "") where TMsg : struct =>
        BuildRichTextEditor(
            ui, state, changed, default, hasLink: false, style, placeholder, callerFile, callerLine, callerMember);

    private static Element<TMsg> BuildRichTextEditor<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        TMsg changed,
        TMsg link,
        bool hasLink,
        RichTextStyle style,
        string? placeholder,
        string callerFile,
        int callerLine,
        string callerMember) where TMsg : struct
    {
        ArgumentNullException.ThrowIfNull(state);
        Theme theme = ui.Theme;
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : theme.Accent;

        Element<TMsg> root = ui.Box(
                role: Role.TextField,
                callerFile: callerFile,
                callerLine: callerLine,
                callerMember: callerMember)
            .Direction(Axis.Column)
            .Scroll()
            .Scrollbars()
            .MinHeight((MathF.Ceiling(size * 1.35f) * 4) + 20)
            .PadX(12).PadY(10)
            .Fill(theme.Field)
            .Border(1, theme.FieldBorder)
            .Radius(theme.Radius)
            .FallbackLabel(placeholder)
            .Edits(state, changed);
        if (hasLink)
        {
            root.OnLink(link);
        }

        bool showPlaceholder = state.IsEmpty && state.Preedit.IsEmpty && !string.IsNullOrEmpty(placeholder);
        using (Container<TMsg> open = ui.Open(root))
        {
            VirtualWindow blocks = new(0, state.BlockCount);
            if (state.BlockCount > DrawnWhole)
            {
                // Of a long text, the blocks near the view: the rest stand as space.
                blocks = open.RowsNearView(state.BlockKeys);
            }

            RichBlockKind before = blocks.First > 0 ? state.Block(blocks.First - 1).Kind : NoBlock;
            string? shownPlaceholder = showPlaceholder ? placeholder : null;
            for (int blockIndex = blocks.First; blockIndex < blocks.End; blockIndex++)
            {
                RichBlock block = state.Block(blockIndex);
                RichBlockRow(
                    ui, state, blockIndex, block, before, in style, size, color, linkColor, shownPlaceholder,
                    editable: true, default);
                before = block.Kind;
            }
        }

        return root;
    }

    private static void RichBlockRow<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        int blockIndex,
        RichBlock block,
        RichBlockKind before,
        in RichTextStyle style,
        float size,
        ColorF color,
        ColorF linkColor,
        string? placeholder,
        bool editable,
        LinkContext<TMsg> links) where TMsg : struct
    {
        Theme theme = ui.Theme;
        float listSpace = style.ListSpace > 0 ? style.ListSpace : 2;
        float blockSpace = size * (style.BlockSpace > 0 ? style.BlockSpace : 0.6f);
        float top;
        if (before == NoBlock)
        {
            top = 0;
        }
        else if (block.IsList && RichBlock.IsListKind(before))
        {
            top = listSpace;
        }
        else if (block.Kind == RichBlockKind.Quote && before == RichBlockKind.Quote)
        {
            top = 4;
        }
        else if (block.IsHeading)
        {
            top = size * (0.4f + (0.6f * Ui<TMsg>.RichHeadingScale(block.HeadingLevel)));
        }
        else
        {
            top = blockSpace;
        }

        float indent = block.IsList ? block.Level * Ui<TMsg>.RichIndent : 0;
        Element<TMsg> row = ui.Box(id: state.BlockId(blockIndex))
            .Direction(Axis.Row)
            .PadStart(indent).PadTop(top)
            .AlignItems(Align.Start);
        if (block.IsList && !editable)
        {
            row.Role(Role.ListItem);
        }

        using (ui.Open(row))
        {
            if (block.Kind == RichBlockKind.Numbered)
            {
                Element<TMsg> number = ui.Text($"{state.ListNumber(blockIndex)}.", id: 1, role: Role.Decoration)
                    .Width(Ui<TMsg>.RichIndent)
                    .PadEnd(6)
                    .TextAlign(TextAlign.End)
                    .Font(style.Regular)
                    .FontSize(size)
                    .TextColor(color);
                if (style.LineHeight > 0)
                {
                    number.LineHeight(style.LineHeight); // on one line with the text beside it
                }
            }
            else if (block.Kind == RichBlockKind.Bullet)
            {
                float dot = MathF.Round(size * 0.36f);
                float lineHeight = style.LineHeight > 0 ? style.LineHeight : 1.36f;
                using (ui.Row(id: 1, role: Role.Decoration)
                    .Width(Ui<TMsg>.RichIndent)
                    .Height(MathF.Round(size * lineHeight))
                    .AlignItems(Align.Center)
                    .Justify(Justify.End)
                    .PadEnd(8))
                {
                    Element<TMsg> bullet = ui.Box(id: 1).Size(dot, dot);
                    switch (block.Level % 3)
                    {
                        case 0:
                            bullet.Radius(dot / 2).Fill(color);
                            break;
                        case 1:
                            bullet.Radius(dot / 2).Border(1, color);
                            break;
                        default:
                            bullet.Fill(color);
                            break;
                    }
                }
            }
            else if (block.IsTask)
            {
                RichTaskBox(ui, block.Kind == RichBlockKind.TaskDone, size, in style);
            }
            else if (block.Kind == RichBlockKind.Quote)
            {
                ui.Box(id: 2, role: Role.Decoration)
                    .Width(3)
                    .FillHeight()
                    .Radius(1.5f)
                    .Fill(style.RuleColor.A > 0 ? style.RuleColor : theme.Border);
                ui.Box(id: 3).Width(10);
            }

            TextAlign align = editable ? TextAlign.Start : state.BlockAlign(blockIndex);
            if (!editable && state.Document?.LoadImage != null && ImagesOnly(state, blockIndex))
            {
                RichImages(ui, state, blockIndex, in style, size, linkColor, align, links);
                return;
            }

            bool rule = block.Kind == RichBlockKind.Rule;
            Container<TMsg> para = ui.Paragraph(id: 4).Wrap().Font(style.Regular).FontSize(size).TextColor(color);
            if (!rule)
            {
                para.Grow();
            }

            if (style.LineHeight > 0 && !block.IsHeading)
            {
                para.LineHeight(style.LineHeight);
            }

            if (align != TextAlign.Start)
            {
                para.TextAlign(align);
            }

            if (editable)
            {
                para.ShowsBlock(blockIndex);
            }

            if (block.Kind == RichBlockKind.Code)
            {
                para.Font(style.Code ?? style.Regular)
                    .Fill(style.CodeFill.A > 0 ? style.CodeFill : theme.Hover)
                    .Radius(4)
                    .PadX(8).PadY(6);
            }
            else if (block.Kind == RichBlockKind.Quote)
            {
                para.TextColor(style.QuoteColor.A > 0 ? style.QuoteColor : theme.MutedText);
            }
            else if (block.IsHeading)
            {
                para.Font(style.Bold).FontSize(MathF.Round(size * Ui<TMsg>.RichHeadingScale(block.HeadingLevel)));
                if (!editable)
                {
                    para.Role(Role.Heading).HeadingLevel((byte)block.HeadingLevel);
                }
            }

            using (para)
            {
                if (placeholder != null)
                {
                    para.Placeholder();
                    ui.Span(placeholder).TextColor(color with { A = color.A * Ui<TMsg>.PlaceholderAlpha });
                }
                else
                {
                    RichSpans(ui, state, blockIndex, block, in style, linkColor, links);
                }
            }

            if (rule)
            {
                float thickness = MathF.Max(1, MathF.Round(size * 0.15f));
                using (ui.Row(id: 5).Grow().Height(size).AlignItems(Align.Center))
                {
                    ui.Box(id: 1, role: Role.Separator)
                        .Grow()
                        .Height(thickness)
                        .Radius(thickness / 2)
                        .Fill(style.RuleColor.A > 0 ? style.RuleColor : theme.Border);
                }
            }
        }
    }

    private static bool ImagesOnly(RichTextState state, int blockIndex)
    {
        int start = state.BlockStart(blockIndex);
        int end = state.BlockEnd(blockIndex);
        ReadOnlySpan<char> text = state.RawText;
        bool any = false;
        for (int i = start; i < end; i++)
        {
            if (RichTextState.IsImage(state.AttrAt(i)))
            {
                any = true;
            }
            else if (!char.IsWhiteSpace(text[i]) && text[i] != RichTextState.LineBreak)
            {
                return false;
            }
        }

        return any;
    }

    private static void RichImages<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        int blockIndex,
        in RichTextStyle style,
        float size,
        ColorF linkColor,
        TextAlign align,
        LinkContext<TMsg> links) where TMsg : struct
    {
        int start = state.BlockStart(blockIndex);
        int end = state.BlockEnd(blockIndex);
        ReadOnlySpan<char> text = state.RawText;
        Justify justify = align switch
        {
            TextAlign.Center => Justify.Center,
            TextAlign.End => Justify.End,
            _ => Justify.Start,
        };
        using (ui.Row(id: 4).Grow().WrapItems().Gap(4).AlignItems(Align.Center).Justify(justify))
        {
            int runStart = start;
            while (runStart < end)
            {
                uint attr = state.AttrAt(runStart);
                int link = RichTextState.LinkId(attr);
                int runEnd = runStart + 1;
                if (!RichTextState.IsImage(attr))
                {
                    runStart = runEnd;
                    continue;
                }

                while (runEnd < end
                    && RichTextState.IsImage(state.AttrAt(runEnd))
                    && RichTextState.LinkId(state.AttrAt(runEnd)) == link)
                {
                    runEnd++;
                }

                ReadOnlySpan<char> alt = text[runStart..runEnd];
                ImageSource? image = state.Document!.ImageAt(state.LinkAddress(link)!);
                bool linked = links.Enabled && (image == null || state.ImageTarget(link) != null);
                Element<TMsg> item = image != null
                    ? ui.Image(image, id: runStart - start + 1).MaxWidthOfParent(1).Label(alt)
                    : ui.Text(alt, id: runStart - start + 1).Font(style.Regular).FontSize(size).TextColor(linkColor);
                (float width, float height) = state.ImageSize(link);
                if (image != null && width > 0)
                {
                    item.Width(width);
                }

                if (image != null && height > 0)
                {
                    item.Height(height);
                }

                if (linked)
                {
                    item.OnClick(links.Message).Role(Role.Link).FocusOnPress(false).TellsClick(state, runStart);
                }

                runStart = runEnd;
            }
        }
    }

    private static void RichTaskBox<TMsg>(Ui<TMsg> ui, bool done, float size, in RichTextStyle style)
        where TMsg : struct
    {
        Theme theme = ui.Theme;
        float lineHeight = style.LineHeight > 0 ? style.LineHeight : 1.36f;
        float box = MathF.Round(size * 1.05f);
        using (ui.Row(id: 1)
            .Width(Ui<TMsg>.RichIndent)
            .Height(MathF.Round(size * lineHeight))
            .AlignItems(Align.Center)
            .Justify(Justify.End)
            .PadEnd(8))
        {
            Element<TMsg> check = ui.Box(id: 1)
                .Size(box, box)
                .Radius(MathF.Round(box * 0.28f))
                .Fill(done ? theme.Accent : theme.Field)
                .Border(done ? 0 : 1.5f, done ? theme.Accent : theme.FieldBorder)
                .Justify(Justify.Center)
                .AlignItems(Align.Center)
                .Role(Role.Checkbox, done)
                .LabelledBy(4)
                .Disabled();
            using (ui.Open(check))
            {
                if (done)
                {
                    float tick = MathF.Round(box * 0.78f);
                    ui.Icon(CheckBoxTick).Size(tick, tick).TextColor(theme.OnAccent).Role(Role.Decoration);
                }
            }
        }
    }

    private static void RichSpans<TMsg>(
        Ui<TMsg> ui,
        RichTextState state,
        int blockIndex,
        RichBlock block,
        in RichTextStyle style,
        ColorF linkColor,
        LinkContext<TMsg> links) where TMsg : struct
    {
        int start = state.BlockStart(blockIndex);
        int end = state.BlockEnd(blockIndex);
        ReadOnlySpan<char> text = state.RawText;
        ReadOnlySpan<char> preedit = state.Preedit;
        int composeAt = !preedit.IsEmpty && state.BlockOf(state.Caret) == blockIndex ? state.Caret : -1;
        bool code = block.Kind == RichBlockKind.Code;
        RichMark heading = block.IsHeading ? RichMark.Bold : RichMark.None;
        int runStart = start;
        while (runStart < end || runStart == composeAt)
        {
            if (runStart == composeAt)
            {
                RichSpan(
                    ui, preedit, (state.TypingMarks & ~RichMark.Link) | heading, 0, in style, linkColor, code,
                    state, -1, links);
                composeAt = -1;
                if (runStart == end)
                {
                    break;
                }
            }

            uint attr = state.AttrAt(runStart);
            int runEnd = runStart + 1;
            while (runEnd < end && state.AttrAt(runEnd) == attr && runEnd != composeAt)
            {
                runEnd++;
            }

            RichSpan(
                ui, text[runStart..runEnd], RichTextState.Marks(attr) | heading, RichTextState.LinkId(attr),
                in style, linkColor, code, state, runStart, links);
            runStart = runEnd;
        }
    }

    private static void RichSpan<TMsg>(
        Ui<TMsg> ui,
        ReadOnlySpan<char> chars,
        RichMark marks,
        int link,
        in RichTextStyle style,
        ColorF linkColor,
        bool codeBlock,
        RichTextState state,
        int at,
        LinkContext<TMsg> links) where TMsg : struct
    {
        Element<TMsg> span = ui.Span(chars);
        ui.ReplaceTextChars(span, RichTextState.LineBreak, '\n');
        if (codeBlock && style.Code is { } mono)
        {
            span.Font(mono);
        }
        else
        {
            span.Font(style.Face(marks));
        }

        if ((marks & RichMark.Code) != 0 && !codeBlock)
        {
            span.Fill(style.InlineCodeFill.A > 0 ? style.InlineCodeFill : ui.Theme.Hover)
                .Radius(style.InlineCodeRadius > 0 ? style.InlineCodeRadius : 3);
            if (style.InlineCodePadding != default)
            {
                span.Pad(style.InlineCodePadding);
            }

            if (style.CodeSize > 0)
            {
                span.FontSize(style.CodeSize);
            }
        }

        TextDecoration deco = TextDecoration.None;
        if ((marks & RichMark.Underline) != 0 || link != 0)
        {
            deco |= TextDecoration.Underline;
        }

        if ((marks & RichMark.Strikethrough) != 0)
        {
            deco |= TextDecoration.Strikethrough;
        }

        span.Decoration(deco);
        if (link != 0)
        {
            span.TextColor(linkColor);
            if (links.Enabled && at >= 0)
            {
                span.OnClick(links.Message).FocusOnPress(false).TellsClick(state, at);
            }
        }
    }
}
