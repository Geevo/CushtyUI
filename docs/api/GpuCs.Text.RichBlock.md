# RichBlock

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: A block's kind and, for list items, its level (0 is the outermost).

- `RichBlock(RichBlockKind Kind, int Level = 0)`: A block's kind and, for list items, its level (0 is the outermost).
- `int HeadingLevel { get; }`: 1 to 6 for a heading, 0 for any other block.
- `bool IsHeading { get; }`
- `bool IsList { get; }`
- `bool IsTask { get; }`: A task item, its box checked or not.
- `RichBlockKind Kind { get; init; }`
- `int Level { get; init; }`
- `void Deconstruct(out RichBlockKind Kind, out int Level)`
- `static RichBlockKind Heading(int level)`: The heading kind for a level, 1 to 6 (deeper levels are 6).
- `static bool IsListKind(RichBlockKind kind)`: A list item's kind: bulleted, numbered or a task.
