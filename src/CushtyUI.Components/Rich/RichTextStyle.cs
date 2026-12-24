using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// A rich-text editor's look: the font family its text is set in (four faces), a font for code, and its size and
/// colours. Whole-document only: a part of the text can't have its own size or colour.
/// </summary>
public record struct RichTextStyle
{
    /// <summary>The app's text font, in the theme's size and colours.</summary>
    public RichTextStyle() { }

    /// <summary>The font for ordinary text.</summary>
    public FontId Regular = FontId.Regular;
    /// <summary>The font for bold text and headings.</summary>
    public FontId Bold = FontId.Bold;
    /// <summary>The font for italic text.</summary>
    public FontId Italic = FontId.Italic;
    /// <summary>The font for text both bold and italic.</summary>
    public FontId BoldItalic = FontId.BoldItalic;
    /// <summary>A monospace font for code marks and code blocks; null sets code in <see cref="Regular"/>.</summary>
    public FontId? Code = null;
    /// <summary>Text size in logical px; 0 is the theme's.</summary>
    public float Size = 0;
    /// <summary>The text's colour; transparent is the theme's.</summary>
    public ColorF Color = default;
    /// <summary>Links' colour; transparent is the theme's accent.</summary>
    public ColorF LinkColor = default;
    /// <summary>A quote's text colour; transparent is the theme's muted text.</summary>
    public ColorF QuoteColor = default;
    /// <summary>The bar down a quote's side; transparent is the theme's border.</summary>
    public ColorF RuleColor = default;
    /// <summary>A code block's fill; transparent is the theme's hover fill.</summary>
    public ColorF CodeFill = default;
    /// <summary>A 1 px line round a code block, for a fill close to the page's; transparent is none.</summary>
    public ColorF CodeBorder = default;
    /// <summary>Whether a code block's long lines wrap, rather than the block scrolling sideways.</summary>
    public bool WrapCode = false;
    /// <summary>Inline code's fill; transparent is the theme's hover fill.</summary>
    public ColorF InlineCodeFill = default;
    /// <summary>Inline code's padding inside its fill, in logical px.</summary>
    public Edges InlineCodePadding = default;
    /// <summary>Inline code's corner radius; 0 is 3.</summary>
    public float InlineCodeRadius = 0;
    /// <summary>Code's size in logical px; 0 is the text's.</summary>
    public float CodeSize = 0;
    /// <summary>A code block's line height against its size (20 / 13: 13 px code on 20 px lines); 0 is 1.375.</summary>
    public float CodeLineHeight = 0;
    /// <summary>The colours code blocks are highlighted in; unset, <see cref="CodeColors.For"/> the theme.</summary>
    public CodeColors Syntax = default;
    /// <summary>A line's height against the text size (1.625 for CSS's leading-relaxed); 0 is the font's own.</summary>
    public float LineHeight = 0;
    /// <summary>The space between blocks against the text size; 0 is 0.6.</summary>
    public float BlockSpace = 0;
    /// <summary>The space between a list's items in logical px; 0 is 2.</summary>
    public float ListSpace = 0;

    /// <summary>Returns this style with default font faces filled in when constructed via <c>default</c>.</summary>
    public readonly RichTextStyle WithFaces()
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

    /// <summary>Selects the font face for a run with <paramref name="marks"/>.</summary>
    public readonly FontId Face(RichMark marks)
    {
        if ((marks & RichMark.Code) != 0 && Code is { } code)
        {
            return code;
        }

        bool bold = (marks & RichMark.Bold) != 0;
        bool italic = (marks & RichMark.Italic) != 0;
        return (bold, italic) switch
        {
            (true, true) => BoldItalic,
            (true, false) => Bold,
            (false, true) => Italic,
            (false, false) => Regular,
        };
    }
}

public static partial class UiComponents
{
    extension<TMsg>(Ui<TMsg>) where TMsg : struct
    {
        /// <summary>How far each list level is indented (logical px).</summary>
        public static float RichIndent => 24;

        /// <summary>A code block's line height against its text size.</summary>
        public static float CodeLineHeight => 1.375f;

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
    }
}
