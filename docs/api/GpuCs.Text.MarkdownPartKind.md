# MarkdownPartKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Enum: What a part of a `MarkdownDocument` is.

- `Code`: A fenced code block: `MarkdownPart.Code` and its `MarkdownPart.Language`.
- `Rich`: Paragraphs, headings, lists and quotes, in `MarkdownPart.Rich`.
- `Table`: A GitHub table: `MarkdownPart.Table`.
