# Misspelling

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: A misspelled word in a text: where it is, and what it might have been.

- `Misspelling(int Start, int End, string Word, string[] Suggestions)`: A misspelled word in a text: where it is, and what it might have been.
- `int End { get; init; }`
- `int Start { get; init; }`
- `string[] Suggestions { get; init; }`
- `string Word { get; init; }`
- `void Deconstruct(out int Start, out int End, out string Word, out string[] Suggestions)`
