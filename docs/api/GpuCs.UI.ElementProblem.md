# ElementProblem

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Record: Something wrong on a page that a person would see or hit, found by `Run`: what it is (`ElementProblem.Code`), the element, what's wrong, how to fix it and the app's line that described the element (or, for a control's inner part, the control).

- `ElementProblem(string Code, int Id, string Element, string Message, string Fix, string? SourceFile, int SourceLine, string? SourceMember)`: Something wrong on a page that a person would see or hit, found by `Run`: what it is (`ElementProblem.Code`), the element, what's wrong, how to fix it and the app's line that described the element (or, for a control's inner part, the control).
- `string Code { get; init; }`
- `string Element { get; init; }`
- `string Fix { get; init; }`
- `int Id { get; init; }`
- `string Message { get; init; }`
- `string? SourceFile { get; init; }`
- `int SourceLine { get; init; }`
- `string? SourceMember { get; init; }`
- `string Where { get; }`: "Pages/Chat.cs:612", or "(no source line)".
- `void Deconstruct(out string Code, out int Id, out string Element, out string Message, out string Fix, out string? SourceFile, out int SourceLine, out string? SourceMember)`
