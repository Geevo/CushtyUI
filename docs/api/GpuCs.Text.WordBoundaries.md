# WordBoundaries

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Static class: The segments of a line of text, as a person moves through it word by word: a word, a run of spaces, or a run of punctuation. Each word is a segment of its own (`don't`, `3.14`, `हिन्दी`, `東京`), spaces next to spaces are one, and so is punctuation next to punctuation. A line break is a segment by itself.

- `IWordBreaker? Breaker { get; set; }`: The breaker in use, or null to break where a character's kind changes.
- `WordStyle PlatformStyle { get; }`: The platform this process runs on, as `TextEditor` moves by word.
