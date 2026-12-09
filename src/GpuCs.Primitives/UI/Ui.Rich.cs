using System.Runtime.CompilerServices;
using GpuCs.Imaging;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// A rich-text editor's look: the font family its text is set in (four faces), a font for code, and its size and
/// colours. Whole-document only: a part of the text can't have its own size or colour.
/// </summary>
public record struct RichTextStyle
{
    public RichTextStyle() { }

    public FontId Regular = FontId.Regular;
    public FontId Bold = FontId.Bold;
    public FontId Italic = FontId.Italic;
    public FontId BoldItalic = FontId.BoldItalic;
    /// <summary>A monospace font for code marks and code blocks; null sets code in <see cref="Regular"/>.</summary>
    public FontId? Code = null;
    /// <summary>Text size in logical px; 0 is the theme's.</summary>
    public float Size = 0;
    /// <summary>The text's colour; transparent is the theme's.</summary>
    public ColorF Color = default;
    /// <summary>Links' colour; transparent is the theme's accent.</summary>
    public ColorF LinkColor = default;
    /// <summary>A quote's text colour; transparent is the theme's muted text. With the next two, for an editor on
    /// a page of its own colour (a white page in a dark theme).</summary>
    public ColorF QuoteColor = default;
    /// <summary>The bar down a quote's side; transparent is the theme's border.</summary>
    public ColorF RuleColor = default;
    /// <summary>A code block's fill; transparent is the theme's hover fill.</summary>
    public ColorF CodeFill = default;
    /// <summary>Inline code's fill; transparent is the theme's hover fill.</summary>
    public ColorF InlineCodeFill = default;
    /// <summary>
    /// Inline code's padding inside its fill, in logical px, as CSS pads <c>code</c>: the sides move the text along,
    /// and set at all, the fill covers the code font's height and this rather than the line's.
    /// </summary>
    public Edges InlineCodePadding = default;
    /// <summary>Inline code's corner radius; 0 is 3.</summary>
    public float InlineCodeRadius = 0;
    /// <summary>Code's size in logical px; 0 is the text's.</summary>
    public float CodeSize = 0;
    /// <summary>The colours code blocks are highlighted in; unset, <see cref="CodeColors.For"/> the theme.</summary>
    public CodeColors Syntax = default;
    /// <summary>A line's height against the text size (1.625 for CSS's leading-relaxed); 0 is the font's own.</summary>
    public float LineHeight = 0;
    /// <summary>The space between blocks against the text size; 0 is 0.6.</summary>
    public float BlockSpace = 0;
    /// <summary>The space between a list's items in logical px; 0 is 2.</summary>
    public float ListSpace = 0;

    // A style made with `default` rather than `new()` has every face 0, the regular one: give it the four.
    internal readonly RichTextStyle WithFaces()
    {
        if (Regular != default || Bold != default || Italic != default)
        {
            return this;
        }

        return this with
        {
            Regular = FontId.Regular,
            Bold = FontId.Bold,
            Italic = FontId.Italic,
            BoldItalic = FontId.BoldItalic,
        };
    }

    internal readonly FontId Face(RichMark marks)
    {
        if ((marks & RichMark.Code) != 0 && Code is { } code)
        {
            return code;
        }

        bool bold = (marks & RichMark.Bold) != 0, italic = (marks & RichMark.Italic) != 0;
        return (bold, italic) switch
        {
            (true, true) => BoldItalic,
            (true, false) => Bold,
            (false, true) => Italic,
            (false, false) => Regular,
        };
    }
}

// The rich-text editor: one row per block (keyed by the block's id, so an edit reshapes only its block), a
// paragraph of spans in each, one span per run of equal marks. The tree runs its keys, pointer and caret.
public sealed partial class Ui<TMsg>
{
    /// <summary>How far each list level is indented (logical px).</summary>
    public const float RichIndent = 24;

    /// <summary>A heading's text size against the body's: level 1, 2 and 3.</summary>
    public static float RichHeadingScale(int level) => level switch
    {
        1 => 1.6f,
        2 => 1.3f,
        3 => 1.12f,
        4 => 1,
        5 => 0.92f,
        6 => 0.85f,
        _ => 1,
    };

    /// <summary>
    /// A rich-text editor for <paramref name="state"/> (app state: the same instance every render). It takes typing,
    /// IME composition, caret and selection keys, undo, rich copy and paste, Ctrl+B, I and U, Enter (a new block;
    /// in an empty list item, out of the list), Shift+Enter (a line break) and, in a list, Tab and Shift+Tab.
    /// <paramref name="changed"/> is delivered whenever the text, the caret or the selection changes (a toolbar
    /// reads <see cref="RichTextState.MarkState"/> and <see cref="RichTextState.BlockAt"/> then). Ctrl+K, and
    /// Ctrl+click on a link, set <see cref="RichTextState.LinkAction"/> and deliver <paramref name="link"/>.
    /// It scrolls; give it a height (or <c>Grow</c>). Without one it is four lines tall.
    /// </summary>
    private static readonly VectorPath CheckBoxTick =
        VectorPath.Parse("M1.6 6.7l3.2 3.2 5.8-7.6", 12).WithStroke(2.3f, LineCap.Round, LineJoin.Round);

    private Element<TMsg> RichTextEditorCore(
        RichTextState state, TMsg changed, TMsg link, RichTextStyle style = default, string? placeholder = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RichTextEditor(state, changed, link, hasLink: true, style, placeholder);
    }

    /// <inheritdoc cref="RichTextEditor(RichTextState, TMsg, TMsg, RichTextStyle, string?)"/>
    private Element<TMsg> RichTextEditorCore(
        RichTextState state, TMsg changed, RichTextStyle style = default, string? placeholder = null,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RichTextEditor(state, changed, default, hasLink: false, style, placeholder);
    }

    private Element<TMsg> RichTextEditor(
        RichTextState state, TMsg changed, TMsg link, bool hasLink, RichTextStyle style, string? placeholder)
    {
        ArgumentNullException.ThrowIfNull(state);
        style = style.WithFaces();
        float size = style.Size > 0 ? style.Size : Theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : Theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : Theme.Accent;

        Element<TMsg> root = ColumnCore().Scroll().Scrollbars().MinHeight((MathF.Ceiling(size * 1.35f) * 4) + 20)
            .Padding(12, 10).Fill(Theme.Field).Border(1, Theme.FieldBorder).Radius(Theme.Radius);
        ref ElementDesc<TMsg> desc = ref Items[root.Index];
        desc.Part = ControlPart.RichText;
        desc.Control = state;
        desc.Click = changed;
        desc.Role = Role.TextField;
        desc.Label = placeholder;
        desc.LabelIsFallback = true;
        desc.RichShape = state.ShapeVersion;
        desc.RichLink = link;
        desc.HasRichLink = hasLink;
        bool showPlaceholder = state.IsEmpty && state.Preedit.IsEmpty && !string.IsNullOrEmpty(placeholder);
        using (root.Begin())
        {
            var before = (RichBlockKind)255;
            string? shownPlaceholder = showPlaceholder ? placeholder : null;
            for (int blockIndex = 0; blockIndex < state.BlockCount; blockIndex++)
            {
                RichBlock block = state.Block(blockIndex);
                RichBlockRow(
                    state, blockIndex, block, before, in style, size, color, linkColor, shownPlaceholder,
                    editable: true);
                before = block.Kind;
            }
        }

        return root;
    }

    private void RichBlockRow(
        RichTextState state, int blockIndex, RichBlock block, RichBlockKind before, in RichTextStyle style,
        float size, ColorF color, ColorF linkColor, string? placeholder, bool editable)
    {
        // Space above: none at the top, a little between items of one list, more between other blocks.
        float listSpace = style.ListSpace > 0 ? style.ListSpace : 2;
        float blockSpace = size * (style.BlockSpace > 0 ? style.BlockSpace : 0.6f);
        float top;
        if (blockIndex == 0)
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
            top = size * (0.4f + (0.6f * RichHeadingScale(block.HeadingLevel)));
        }
        else
        {
            top = blockSpace;
        }

        float indent = block.IsList ? block.Level * RichIndent : 0;
        Element<TMsg> row = RowCore().Id(state.BlockId(blockIndex)).Padding(new Edges(indent, top, 0, 0))
            .AlignItems(Align.Start);
        if (block.IsList && !editable)
        {
            row.Role(Role.ListItem);
        }

        using (row.Begin())
        {
            if (block.Kind == RichBlockKind.Numbered)
            {
                Text($"{state.ListNumber(blockIndex)}.").Id(1).Width(RichIndent).Padding(new Edges(0, 0, 6, 0))
                    .TextAlign(TextAlign.End).Font(style.Regular).FontSize(size).TextColor(color).Role(Role.Decoration);
            }
            else if (block.Kind == RichBlockKind.Bullet)
            {
                // Drawn, not a glyph: a dot, a ring, a square by level, centred on the first line.
                float dot = MathF.Round(size * 0.36f);
                float lineHeight = style.LineHeight > 0 ? style.LineHeight : 1.36f;
                using (RowCore().Id(1).Width(RichIndent).Height(MathF.Round(size * lineHeight))
                    .AlignItems(Align.Center).Justify(Justify.End)
                    .Padding(new Edges(0, 0, 8, 0)).Role(Role.Decoration).Begin())
                {
                    Element<TMsg> bullet = BoxCore().Id(1).Size(dot, dot);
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
                RichTaskBox(block.Kind == RichBlockKind.TaskDone, size, in style);
            }
            else if (block.Kind == RichBlockKind.Quote)
            {
                BoxCore().Id(2).Width(3).FillHeight().Radius(1.5f)
                    .Fill(style.RuleColor.A > 0 ? style.RuleColor : Theme.Border).Role(Role.Decoration);
                BoxCore().Id(3).Width(10);
            }

            TextAlign align = editable ? TextAlign.Start : state.BlockAlign(blockIndex);
            if (!editable && state.Document?.LoadImage != null && ImagesOnly(state, blockIndex))
            {
                RichImages(state, blockIndex, in style, size, linkColor, align);
                return;
            }

            bool rule = block.Kind == RichBlockKind.Rule;
            Element<TMsg> para = ParagraphCore().Id(4).Wrap().Font(style.Regular).FontSize(size).TextColor(color);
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
                ref ElementDesc<TMsg> paraDesc = ref Items[para.Index];
                paraDesc.Part = ControlPart.RichBlock;
                paraDesc.OptionIndex = blockIndex;
            }

            if (block.Kind == RichBlockKind.Code)
            {
                para.Font(style.Code ?? style.Regular).Fill(style.CodeFill.A > 0 ? style.CodeFill : Theme.Hover)
                    .Radius(4).Padding(8, 6);
            }
            else if (block.Kind == RichBlockKind.Quote)
            {
                para.TextColor(style.QuoteColor.A > 0 ? style.QuoteColor : Theme.MutedText);
            }
            else if (block.IsHeading)
            {
                para.Font(style.Bold).FontSize(MathF.Round(size * RichHeadingScale(block.HeadingLevel)));
                if (!editable)
                {
                    para.Role(Role.Heading);
                    Items[para.Index].Level = (byte)block.HeadingLevel;
                }
            }

            using (para.Begin())
            {
                if (placeholder != null)
                {
                    Items[para.Index].ShowsPlaceholder = true;
                    // as a text field dims it
                    Span(placeholder).TextColor(color with { A = color.A * ElementTree<TMsg>.PlaceholderAlpha });
                }
                else
                {
                    RichSpans(state, blockIndex, block, in style, linkColor);
                }
            }

            if (rule)
            {
                // A line across, centred in a line's height; the empty paragraph before it holds the caret.
                float thickness = MathF.Max(1, MathF.Round(size * 0.15f));
                using (RowCore().Id(5).Grow().Height(size).AlignItems(Align.Center).Begin())
                {
                    BoxCore().Id(1).Grow().Height(thickness).Radius(thickness / 2)
                        .Fill(style.RuleColor.A > 0 ? style.RuleColor : Theme.Border).Role(Role.Separator);
                }
            }
        }
    }

    // Whether a block holds images and nothing else but spaces.
    private static bool ImagesOnly(RichTextState state, int blockIndex)
    {
        int start = state.BlockStart(blockIndex), end = state.BlockEnd(blockIndex);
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

    // A paragraph of images (a logo, a row of badges), wrapping: each its own size up to the text's width, or its
    // text where the loader has none. One in a link is a Tab stop that follows it, as a link's text is, and an image's
    // text one to its address.
    private void RichImages(
        RichTextState state, int blockIndex, in RichTextStyle style, float size, ColorF linkColor, TextAlign align)
    {
        int start = state.BlockStart(blockIndex), end = state.BlockEnd(blockIndex);
        ReadOnlySpan<char> text = state.RawText;
        Justify justify = align switch
        {
            TextAlign.Center => Justify.Center,
            TextAlign.End => Justify.End,
            _ => Justify.Start,
        };
        using (RowCore().Id(4).Grow().WrapItems().Gap(4).AlignItems(Align.Center).Justify(justify).Begin())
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

                // The image's text may change marks part way; it is one image while its address holds.
                while (runEnd < end
                    && RichTextState.IsImage(state.AttrAt(runEnd))
                    && RichTextState.LinkId(state.AttrAt(runEnd)) == link)
                {
                    runEnd++;
                }

                ReadOnlySpan<char> alt = text[runStart..runEnd];
                ImageSource? image = state.Document!.ImageAt(state.LinkAddress(link)!);
                // One that isn't drawn is a link to its address, as amid text.
                bool linked = _richLinks && (image == null || state.ImageTarget(link) != null);
                Element<TMsg> item = image != null
                    ? ImageCore(image).MaxWidthOfParent(1).Label(alt)
                    : TextCore(alt).Font(style.Regular).FontSize(size).TextColor(linkColor);
                (float width, float height) = state.ImageSize(link);
                // HTML's width or height; with one, the other follows the image's shape.
                if (image != null && width > 0)
                {
                    item.Width(width);
                }

                if (image != null && height > 0)
                {
                    item.Height(height);
                }

                item.Id(runStart - start + 1);
                if (linked)
                {
                    item.OnClick(_richLinkMessage).Role(Role.Link);
                    ref ElementDesc<TMsg> desc = ref Items[item.Index];
                    desc.Part = ControlPart.RichLink;
                    desc.Control = state;
                    desc.OptionIndex = runStart;
                }

                runStart = runEnd;
            }
        }
    }

    // A task item's box in place of its bullet: read-only (disabled), checked or not, named by the item's text.
    private void RichTaskBox(bool done, float size, in RichTextStyle style)
    {
        float lineHeight = style.LineHeight > 0 ? style.LineHeight : 1.36f;
        float box = MathF.Round(size * 1.05f);
        using (RowCore().Id(1).Width(RichIndent).Height(MathF.Round(size * lineHeight))
            .AlignItems(Align.Center).Justify(Justify.End).Padding(new Edges(0, 0, 8, 0)).Begin())
        {
            Element<TMsg> check = BoxCore().Id(1).Size(box, box).Radius(MathF.Round(box * 0.28f))
                .Fill(done ? Theme.Accent : Theme.Field)
                .Border(done ? 0 : 1.5f, done ? Theme.Accent : Theme.FieldBorder)
                .Justify(Justify.Center).AlignItems(Align.Center)
                .Role(Role.Checkbox, done).LabelledBy(4).Disabled(); // as a forge's <input disabled>
            using (check.Begin())
            {
                if (done)
                {
                    float tick = MathF.Round(box * 0.78f);
                    Icon(CheckBoxTick).Size(tick, tick).TextColor(Theme.OnAccent).Role(Role.Decoration);
                }
            }
        }
    }

    // One span per run of equal attributes; the composition, at the caret, gets one of its own.
    private void RichSpans(
        RichTextState state, int blockIndex, RichBlock block, in RichTextStyle style, ColorF linkColor)
    {
        int start = state.BlockStart(blockIndex), end = state.BlockEnd(blockIndex);
        ReadOnlySpan<char> text = state.RawText;
        ReadOnlySpan<char> preedit = state.Preedit;
        int composeAt = !preedit.IsEmpty && state.BlockOf(state.Caret) == blockIndex ? state.Caret : -1;
        bool code = block.Kind == RichBlockKind.Code;
        RichMark heading = block.IsHeading ? RichMark.Bold : RichMark.None; // a heading is set bold
        int runStart = start;
        while (runStart < end || runStart == composeAt)
        {
            if (runStart == composeAt)
            {
                RichSpan(
                    preedit, (state.TypingMarks & ~RichMark.Link) | heading, 0, in style, linkColor, code, state, -1);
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
                text[runStart..runEnd], RichTextState.Marks(attr) | heading, RichTextState.LinkId(attr), in style,
                linkColor, code, state, runStart);
            runStart = runEnd;
        }
    }

    private void RichSpan(
        ReadOnlySpan<char> chars, RichMark marks, int link, in RichTextStyle style, ColorF linkColor, bool codeBlock,
        RichTextState state, int at)
    {
        int start = CharCount;
        AppendChars(chars);
        Span<char> written = Chars.AsSpan(start, chars.Length);
        written.Replace(RichTextState.LineBreak, '\n'); // a line break inside the block
        Element<TMsg> span = NewSpan(start);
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
            span.Fill(style.InlineCodeFill.A > 0 ? style.InlineCodeFill : Theme.Hover)
                .Radius(style.InlineCodeRadius > 0 ? style.InlineCodeRadius : 3);
            if (style.InlineCodePadding != default)
            {
                span.Padding(style.InlineCodePadding);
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

        Items[span.Index].Decoration = deco;
        if (link != 0)
        {
            span.TextColor(linkColor);
            if (_richLinks && at >= 0)
            {
                // Read-only text given a link message: the link is a Tab stop, and a click or Enter on it says
                // which it was before the message.
                span.OnClick(_richLinkMessage);
                ref ElementDesc<TMsg> desc = ref Items[span.Index];
                desc.Part = ControlPart.RichLink;
                desc.Control = state;
                desc.OptionIndex = at;
            }
        }
    }

    // While read-only rich text given a link message is described: its links take it.
    private bool _richLinks;
    private TMsg _richLinkMessage;
}
