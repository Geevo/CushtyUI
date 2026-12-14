# TextAttributeRun

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A run of a text's characters with the same formatting (UTF-16 offsets into the node's value; end exclusive): a rich-text editor's marks, and whether its words are marked misspelled.

- `TextAttributeRun(int Start, int End, RichMark Marks, bool Misspelled = false)`: A run of a text's characters with the same formatting (UTF-16 offsets into the node's value; end exclusive): a rich-text editor's marks, and whether its words are marked misspelled.
- `int End { get; init; }`
- `RichMark Marks { get; init; }`
- `bool Misspelled { get; init; }`
- `int Start { get; init; }`
- `void Deconstruct(out int Start, out int End, out RichMark Marks, out bool Misspelled)`
