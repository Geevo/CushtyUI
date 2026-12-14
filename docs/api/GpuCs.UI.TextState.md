# TextState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: Text typed into an element with `OnText`: what the keyboard (or an input method) committed, as a text field would have taken it. A terminal turns it into what it sends its program.

- `TextState()`
- `ReadOnlySpan<char> Text { get; }`: The characters typed, valid until the next text arrives.
