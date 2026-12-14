# SpellChecker

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: Checks spelling with the Hunspell dictionaries the desktop already has (`/usr/share/hunspell`, `/usr/share/myspell`) and any folder the app adds, so an app can ship its own on any OS. On Windows, which keeps no Hunspell files, a language with none is checked by Windows' own spelling service (the languages Settings › Language has installed). With several languages chosen, a word is wrong only when every dictionary says so. Words the person adds go in `SpellChecker.LearnedWordsFile`; ignored words last until the app closes.

- `SpellChecker(params string[] languages)`: A checker for `languages` (such as "en_GB"), or the system's language if none are given. Load with `LoadAsync` or `Load`.
- `Action? Changed`: Raised on the loading thread when dictionaries finish loading. A window wakes for it.
- `IReadOnlyList<HunspellDictionary> Dictionaries { get; }`: The dictionaries loaded, in the order of `SpellChecker.Languages` (those found).
- `bool IsLoaded { get; private set; }`: True once the dictionaries are loaded (even if none were found).
- `string[] Languages { get; set; }`: The chosen languages. Setting them loads the new dictionaries (on this thread).
- `IReadOnlyCollection<string> LearnedWords { get; }`: The words learned, in no order.
- `string? LearnedWordsFile { get; set; }`: A file of learned words, one per line: read now, and written each time a word is learned.
- `int Version { get; }`
- `ReadOnlySpan<char> WordChars { get; }`
- `static void AddFolder(string folder)`: Adds a folder of `.aff` and `.dic` files to search first (an app's own dictionaries).
- `static string[] Available()`: The languages with a dictionary installed, as "en_GB", sorted.
- `bool Check(ReadOnlySpan<char> input)`
- `static string? Find(string language)`: Where a language's dictionary is (the path without its extension), or null.
- `void Forget(string word)`: Takes a learned word out again.
- `void Ignore(string word)`: Stops marking a word until the app closes.
- `void Learn(string word)`: Adds a word to the dictionary for good (and to `SpellChecker.LearnedWordsFile`).
- `void Load()`: Loads the dictionaries for `SpellChecker.Languages` on this thread.
- `Task LoadAsync()`: Loads the dictionaries on the thread pool; until then every word counts as right.
- `string[] Suggest(ReadOnlySpan<char> word, int max = 5)`
- `static string SystemLanguage()`: The language of the session (`LANGUAGE`, `LC_ALL`, `LC_MESSAGES`, `LANG`), as "en_GB"; on Windows, where none is set, its display language; "en_US" otherwise.
- `void Use(params HunspellDictionary[] dictionaries)`: Uses an already loaded dictionary (tests, or an app that reads its own).
