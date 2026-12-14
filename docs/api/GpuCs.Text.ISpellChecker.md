# ISpellChecker

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Interface: What a text field asks about spelling. `SpellChecker` reads Hunspell dictionaries; a platform's own checker (Windows, macOS) or a test's fake can stand in. Called on the app thread.

- `int Version { get; }`: Goes up whenever answers may have changed (a word learned or ignored, a dictionary loaded), so fields check again.
- `ReadOnlySpan<char> WordChars { get; }`: Characters besides letters that belong inside a word (an apostrophe, say).
- `bool Check(ReadOnlySpan<char> word)`: True if `word` is spelled right (or there is nothing to check it against). Must not allocate.
- `string[] Suggest(ReadOnlySpan<char> word, int max = 5)`: Up to `max` words `word` might have meant, best first.
