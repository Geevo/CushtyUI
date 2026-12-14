# IWordBreaker

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Interface: Finds the word boundaries of a piece of text by Unicode's rules (UAX #29), for Ctrl+arrows, Ctrl+Backspace and a double-click. gpu-cs's text library installs one through libunibreak, with ICU's dictionaries for Thai, Lao, Khmer, Myanmar, Chinese and Japanese; without one, `WordBoundaries` breaks where a character's kind changes.

- `void FindBreaks(ReadOnlySpan<char> text, Span<byte> breaks)`: Sets `breaks[i]` to 1 where a word boundary falls after character `i` of `text`, else 0. The last character's entry is 1. Called from more than one thread at once.
