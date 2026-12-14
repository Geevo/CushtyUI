# StyledRun

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A stretch of a `StyledText`: `Length` characters from `Start`, drawn with the look at `Look` in the looks the paragraph is given, or the paragraph's own past their end.

- `StyledRun(int Start, int Length, int Look)`: A stretch of a `StyledText`: `Length` characters from `Start`, drawn with the look at `Look` in the looks the paragraph is given, or the paragraph's own past their end.
- `int Length { get; init; }`
- `int Look { get; init; }`
- `int Start { get; init; }`
- `void Deconstruct(out int Start, out int Length, out int Look)`
