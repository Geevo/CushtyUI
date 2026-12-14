# SpanLook

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: How a run of a `StyledText` looks: its colour, the paragraph's where none, and whether it's bold, italic, underlined or struck through.

- `SpanLook(ColorF? TextColor = null, bool Bold = false, bool Italic = false, bool Underline = false, bool Strikethrough = false)`: How a run of a `StyledText` looks: its colour, the paragraph's where none, and whether it's bold, italic, underlined or struck through.
- `bool Bold { get; init; }`
- `bool Italic { get; init; }`
- `bool Strikethrough { get; init; }`
- `ColorF? TextColor { get; init; }`
- `bool Underline { get; init; }`
- `void Deconstruct(out ColorF? TextColor, out bool Bold, out bool Italic, out bool Underline, out bool Strikethrough)`
