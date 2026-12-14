# HunspellDictionary

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: A Hunspell dictionary (an `.aff` and a `.dic` file) read in C#, with no native library. `Check` answers whether a word is spelled right, as libhunspell would; `Suggest` offers what it might be. Checking allocates nothing. It is safe to check from several threads once loaded.

- `long ApproximateBytes { get; }`: Roughly what the loaded tables hold, in bytes.
- `string Encoding { get; private set; }`: The `.aff` file's character set, as it names it (`UTF-8`, `ISO8859-1`, ...).
- `int StemCount { get; }`: The number of stems read from the `.dic` file, hidden capitalised forms included.
- `string WordChars { get; private set; }`: The characters, beyond letters, that make up words in this language (`WORDCHARS`).
- `bool Check(ReadOnlySpan<char> word)`: True if `word` is spelled right. Allocates nothing.
- `bool ContainsStem(ReadOnlySpan<char> word)`: True if the word is a stem in the `.dic` file (no affixes, any flags).
- `static HunspellDictionary Load(Stream aff, Stream dic)`: Reads a dictionary from two streams (an app can ship its own dictionary as resources).
- `static HunspellDictionary Load(string affPath, string dicPath)`: Reads a dictionary from its two files.
- `string[] Suggest(ReadOnlySpan<char> word, int max = 5)`: Up to `max` words `word` might have meant, best first. Empty if none. Allocates; call it for a menu, not per keystroke.
