# MarkdownPart

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: One part of a `MarkdownDocument`, in the order they're read.

- `string Code { get; private init; }`: A code block's text, its lines joined by '\n', without the fences.
- `MarkdownPartKind Kind { get; }`
- `string Language { get; private init; }`: A code block's language, the first word of its info string ("ts"), or "".
- `RichTextState? Rich { get; private init; }`: The blocks of a `MarkdownPartKind.Rich` part.
- `MarkdownTable? Table { get; private init; }`: The table of a `MarkdownPartKind.Table` part.
