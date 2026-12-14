# MarkdownTable

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: A table read from Markdown: its header, rows and how each column is aligned.

- `IReadOnlyList<TextAlign> Alignments { get; }`: Each column's alignment, from the colons in the delimiter row.
- `int ColumnCount { get; }`: How many columns the table has, which every row is padded or cut to.
- `IReadOnlyList<RichTextState> Header { get; }`: The header's cells, each one paragraph with its inline marks.
- `IReadOnlyList<RichTextState[]> Rows { get; }`: The body's rows, each `MarkdownTable.ColumnCount` cells. Cells are for showing: the empty ones are one state, shared.
