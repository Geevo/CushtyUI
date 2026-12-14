# RichTextStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Struct: A rich-text editor's look: the font family its text is set in (four faces), a font for code, and its size and colours. Whole-document only: a part of the text can't have its own size or colour.

- `RichTextStyle()`
- `float BlockSpace`: The space between blocks against the text size; 0 is 0.6.
- `FontId Bold`
- `FontId BoldItalic`
- `FontId? Code`: A monospace font for code marks and code blocks; null sets code in `RichTextStyle.Regular`.
- `ColorF CodeBorder`: A 1 px line round a code block, for a fill close to the page's; transparent is none.
- `ColorF CodeFill`: A code block's fill; transparent is the theme's hover fill.
- `float CodeLineHeight`: A code block's line height against its size (20 / 13: 13 px code on 20 px lines); 0 is 1.375.
- `float CodeSize`: Code's size in logical px; 0 is the text's.
- `ColorF Color`: The text's colour; transparent is the theme's.
- `ColorF InlineCodeFill`: Inline code's fill; transparent is the theme's hover fill.
- `Edges InlineCodePadding`: Inline code's padding inside its fill, in logical px.
- `float InlineCodeRadius`: Inline code's corner radius; 0 is 3.
- `FontId Italic`
- `float LineHeight`: A line's height against the text size (1.625 for CSS's leading-relaxed); 0 is the font's own.
- `ColorF LinkColor`: Links' colour; transparent is the theme's accent.
- `float ListSpace`: The space between a list's items in logical px; 0 is 2.
- `ColorF QuoteColor`: A quote's text colour; transparent is the theme's muted text.
- `FontId Regular`
- `ColorF RuleColor`: The bar down a quote's side; transparent is the theme's border.
- `float Size`: Text size in logical px; 0 is the theme's.
- `CodeColors Syntax`: The colours code blocks are highlighted in; unset, `For` the theme.
- `bool WrapCode`: Whether a code block's long lines wrap, rather than the block scrolling sideways.
- `readonly FontId Face(RichMark marks)`: Selects the font face for a run with `marks`.
- `readonly RichTextStyle WithFaces()`: Returns this style with default font faces filled in when constructed via `default`.
