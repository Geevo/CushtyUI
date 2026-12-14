# CodeTokenizer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Static class: Splits source code into runs to colour, for a code block in a chat or a document: comments, strings, numbers, keywords, calls, types and punctuation, the shapes C, C#, Java, JavaScript, TypeScript, Rust, Go, Python and shell share, and in JSON, YAML and TOML their keys and literals. It reads a run at a time and allocates nothing; it doesn't parse, so it is a guide, as a highlighter without a grammar is. A block comment or string left open at the end of a line carries on into the next only within one call.

- `(CodeToken Kind, int Length) Next(ReadOnlySpan<char> code, int at, ReadOnlySpan<char> language)`: The run of `code` starting at `at`: its kind and how many characters it takes. A run never crosses a line break, which is a `CodeToken.Plain` run of its own.
