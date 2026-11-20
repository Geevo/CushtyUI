using System.Runtime.CompilerServices;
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

    internal readonly FontId Face(RichMark marks)
    {
        if ((marks & RichMark.Code) != 0 && Code is { } code) return code;
        bool bold = (marks & RichMark.Bold) != 0, italic = (marks & RichMark.Italic) != 0;
        return bold ? italic ? BoldItalic : Bold : italic ? Italic : Regular;
    }
}

// The rich-text editor: one row per block (keyed by the block's id, so an edit reshapes only its block), a
// paragraph of spans in each, one span per run of equal marks. The tree runs its keys, pointer and caret.
public sealed partial class Ui<TMsg>
{
    /// <summary>How far each list level is indented (logical px).</summary>
    public const float RichIndent = 24;

    /// <summary>A heading's text size against the body's: level 1, 2 and 3.</summary>
    public static float RichHeadingScale(int level) => level switch { 1 => 1.6f, 2 => 1.3f, 3 => 1.12f, _ => 1 };

    /// <summary>
    /// A rich-text editor for <paramref name="state"/> (app state: the same instance every render). It takes typing,
    /// IME composition, caret and selection keys, undo, rich copy and paste, Ctrl+B, I and U, Enter (a new block;
    /// in an empty list item, out of the list), Shift+Enter (a line break) and, in a list, Tab and Shift+Tab.
    /// <paramref name="changed"/> is delivered whenever the text, the caret or the selection changes (a toolbar
    /// reads <see cref="RichTextState.MarkState"/> and <see cref="RichTextState.BlockAt"/> then). Ctrl+K, and
    /// Ctrl+click on a link, set <see cref="RichTextState.LinkAction"/> and deliver <paramref name="link"/>.
    /// It scrolls; give it a height (or <c>Grow</c>). Without one it is four lines tall.
    /// </summary>
    private Element<TMsg> RichTextEditorCore(RichTextState state, TMsg changed, TMsg link, RichTextStyle style = default, string? placeholder = null, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RichTextEditor(state, changed, link, hasLink: true, style, placeholder);
    }

    /// <inheritdoc cref="RichTextEditor(RichTextState, TMsg, TMsg, RichTextStyle, string?)"/>
    private Element<TMsg> RichTextEditorCore(RichTextState state, TMsg changed, RichTextStyle style = default, string? placeholder = null, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return RichTextEditor(state, changed, default, hasLink: false, style, placeholder);
    }

    private Element<TMsg> RichTextEditor(RichTextState state, TMsg changed, TMsg link, bool hasLink, RichTextStyle style, string? placeholder)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (style.Regular == default && style.Bold == default && style.Italic == default) style = new RichTextStyle { Code = style.Code, Size = style.Size, Color = style.Color, LinkColor = style.LinkColor };
        float size = style.Size > 0 ? style.Size : Theme.FontSize;
        ColorF color = style.Color.A > 0 ? style.Color : Theme.Text;
        ColorF linkColor = style.LinkColor.A > 0 ? style.LinkColor : Theme.Accent;

        Element<TMsg> root = ColumnCore().Scroll().Scrollbars().MinHeight(MathF.Ceiling(size * 1.35f) * 4 + 20).Padding(12, 10).Fill(Theme.Field).Border(1, Theme.FieldBorder).Radius(Theme.Radius);
        ref ElementDesc<TMsg> d = ref Items[root.Index];
        d.Part = ControlPart.RichText;
        d.Control = state;
        d.Click = changed;
        d.Role = UI.Role.TextField;
        d.Label = placeholder;
        d.LabelIsFallback = true;
        d.RichShape = state.ShapeVersion;
        d.RichLink = link;
        d.HasRichLink = hasLink;
        bool showPlaceholder = state.IsEmpty && state.Preedit.IsEmpty && !string.IsNullOrEmpty(placeholder);
        using (root.Begin())
        {
            RichBlockKind before = (RichBlockKind)255;
            for (int b = 0; b < state.BlockCount; b++)
            {
                RichBlock block = state.Block(b);
                RichBlockRow(state, b, block, before, in style, size, color, linkColor, showPlaceholder ? placeholder : null);
                before = block.Kind;
            }
        }
        return root;
    }

    private void RichBlockRow(RichTextState state, int b, RichBlock block, RichBlockKind before, in RichTextStyle style,
        float size, ColorF color, ColorF linkColor, string? placeholder)
    {
        // Space above: none at the top, a little between items of one list, more between other blocks.
        float top = b == 0 ? 0 : block.IsList && (before is RichBlockKind.Bullet or RichBlockKind.Numbered) ? 2
            : block.Kind == RichBlockKind.Quote && before == RichBlockKind.Quote ? 4
            : block.IsHeading ? size * (0.4f + 0.6f * RichHeadingScale(block.HeadingLevel)) : size * 0.6f;
        float indent = block.IsList ? block.Level * RichIndent : 0;
        Element<TMsg> row = RowCore().Key(state.BlockId(b)).Padding(new Edges(indent, top, 0, 0)).AlignItems(Align.Start);
        using (row.Begin())
        {
            if (block.Kind == RichBlockKind.Numbered)
                Text($"{state.ListNumber(b)}.").Key(1).Width(RichIndent).Padding(new Edges(0, 0, 6, 0)).TextAlign(TextAlign.End)
                    .Font(style.Regular).FontSize(size).TextColor(color).Role(UI.Role.Decoration);
            else if (block.Kind == RichBlockKind.Bullet)
            {
                // Drawn, not a glyph: a dot, a ring, a square by level, centred on the first line.
                float dot = MathF.Round(size * 0.36f);
                using (RowCore().Key(1).Width(RichIndent).Height(MathF.Round(size * 1.36f)).AlignItems(Align.Center).Justify(Justify.End)
                    .Padding(new Edges(0, 0, 8, 0)).Role(UI.Role.Decoration).Begin())
                {
                    Element<TMsg> bullet = BoxCore().Key(1).Size(dot, dot);
                    switch (block.Level % 3)
                    {
                        case 0: bullet.Radius(dot / 2).Fill(color); break;
                        case 1: bullet.Radius(dot / 2).Border(1, color); break;
                        default: bullet.Fill(color); break;
                    }
                }
            }
            else if (block.Kind == RichBlockKind.Quote)
            {
                BoxCore().Key(2).Width(3).FillHeight().Radius(1.5f).Fill(style.RuleColor.A > 0 ? style.RuleColor : Theme.Border).Role(UI.Role.Decoration);
                BoxCore().Key(3).Width(10);
            }
            Element<TMsg> para = ParagraphCore().Key(4).Wrap().Grow().Font(style.Regular).FontSize(size).TextColor(color);
            ref ElementDesc<TMsg> p = ref Items[para.Index];
            p.Part = ControlPart.RichBlock;
            p.OptionIndex = b;
            if (block.Kind == RichBlockKind.Code)
            {
                para.Font(style.Code ?? style.Regular).Fill(style.CodeFill.A > 0 ? style.CodeFill : Theme.Hover).Radius(4).Padding(8, 6);
            }
            else if (block.Kind == RichBlockKind.Quote) para.TextColor(style.QuoteColor.A > 0 ? style.QuoteColor : Theme.MutedText);
            else if (block.IsHeading) para.Font(style.Bold).FontSize(MathF.Round(size * RichHeadingScale(block.HeadingLevel)));
            using (para.Begin())
            {
                if (placeholder != null)
                {
                    Items[para.Index].ShowsPlaceholder = true;
                    Span(placeholder).TextColor(color with { A = color.A * ElementTree<TMsg>.PlaceholderAlpha }); // as a text field dims it
                }
                else RichSpans(state, b, block, in style, linkColor);
            }
        }
    }

    // One span per run of equal attributes; the composition, at the caret, gets one of its own.
    private void RichSpans(RichTextState state, int b, RichBlock block, in RichTextStyle style, ColorF linkColor)
    {
        int start = state.BlockStart(b), end = state.BlockEnd(b);
        ReadOnlySpan<char> text = state.RawText;
        ReadOnlySpan<char> preedit = state.Preedit;
        int composeAt = !preedit.IsEmpty && state.BlockOf(state.Caret) == b ? state.Caret : -1;
        bool code = block.Kind == RichBlockKind.Code;
        RichMark heading = block.IsHeading ? RichMark.Bold : RichMark.None; // a heading is set bold
        int i = start;
        while (i < end || i == composeAt)
        {
            if (i == composeAt)
            {
                RichSpan(preedit, (state.TypingMarks & ~RichMark.Link) | heading, 0, in style, linkColor, code, state);
                composeAt = -1;
                if (i == end) break;
            }
            uint attr = state.AttrAt(i);
            int j = i + 1;
            while (j < end && state.AttrAt(j) == attr && j != composeAt) j++;
            RichSpan(text[i..j], RichTextState.Marks(attr) | heading, RichTextState.LinkId(attr), in style, linkColor, code, state);
            i = j;
        }
    }

    private void RichSpan(ReadOnlySpan<char> chars, RichMark marks, int link, in RichTextStyle style, ColorF linkColor, bool codeBlock, RichTextState state)
    {
        int start = CharCount;
        AppendChars(chars);
        Span<char> written = Chars.AsSpan(start, chars.Length);
        written.Replace(RichTextState.LineBreak, '\n'); // a line break inside the block
        Element<TMsg> span = NewSpan(start);
        if (codeBlock && style.Code is { } mono) span.Font(mono);
        else span.Font(style.Face(marks));
        if ((marks & RichMark.Code) != 0 && !codeBlock) span.Fill(Theme.Hover).Radius(3);
        TextDecoration deco = TextDecoration.None;
        if ((marks & RichMark.Underline) != 0 || link != 0) deco |= TextDecoration.Underline;
        if ((marks & RichMark.Strikethrough) != 0) deco |= TextDecoration.Strikethrough;
        Items[span.Index].Decoration = deco;
        if (link != 0) span.TextColor(linkColor);
    }
}
