# TextMark

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A stretch of a text field's text with a wavy line under it, in its kind's colour: an error, a warning or a hint, as an editor marks what a compiler or a linter found. `TextMarks` gives a field its marks.

- `TextMark(int Start, int Length, NoticeKind Kind = Error)`: A stretch of a text field's text with a wavy line under it, in its kind's colour: an error, a warning or a hint, as an editor marks what a compiler or a linter found. `TextMarks` gives a field its marks.
- `NoticeKind Kind { get; init; }`
- `int Length { get; init; }`
- `int Start { get; init; }`
- `void Deconstruct(out int Start, out int Length, out NoticeKind Kind)`
