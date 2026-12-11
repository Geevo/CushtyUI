using System.Globalization;
using System.Text;

namespace GpuCs.Text;

/// <summary>
/// What a text field asks about spelling. <see cref="SpellChecker"/> reads Hunspell dictionaries; a platform's own
/// checker (Windows, macOS) or a test's fake can stand in. Called on the app thread.
/// </summary>
public interface ISpellChecker
{
    /// <summary>
    /// True if <paramref name="word"/> is spelled right (or there is nothing to check it against). Must not allocate.
    /// </summary>
    bool Check(ReadOnlySpan<char> word);

    /// <summary>Up to <paramref name="max"/> words <paramref name="word"/> might have meant, best first.</summary>
    string[] Suggest(ReadOnlySpan<char> word, int max = 5);

    /// <summary>Characters besides letters that belong inside a word (an apostrophe, say).</summary>
    ReadOnlySpan<char> WordChars { get; }

    /// <summary>
    /// Goes up whenever answers may have changed (a word learned or ignored, a dictionary loaded), so fields check
    /// again.
    /// </summary>
    int Version { get; }
}

/// <summary>
/// Checks spelling with the Hunspell dictionaries the desktop already has (<c>/usr/share/hunspell</c>,
/// <c>/usr/share/myspell</c>) and any folder the app adds, so an app can ship its own on any OS. On Windows, which
/// keeps no Hunspell files, a language with none is checked by Windows' own spelling service (the languages Settings ›
/// Language has installed). With several languages chosen, a word is wrong only when every dictionary says so. Words
/// the person adds go in <see cref="LearnedWordsFile"/>; ignored words last until the app closes.
/// </summary>
public sealed class SpellChecker : ISpellChecker
{
    private static readonly List<string> Folders =
        ["/usr/share/hunspell", "/usr/share/myspell", "/usr/share/myspell/dicts"];

    private volatile HunspellDictionary[] _dictionaries = [];
    private readonly HashSet<string> _learned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignored = new(StringComparer.Ordinal);
    private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _learnedLookup, _ignoredLookup;
    private string _wordChars = "'’";
    private string[] _languages = [];
    private volatile string[] _systemLanguages = [];       // Windows: the languages with no Hunspell file
    private string[]? _systemMadeFor;
    private WindowsSpelling[] _system = [];
    private int _version;
    private Task? _loading;

    /// <summary>Raised on the loading thread when dictionaries finish loading. A window wakes for it.</summary>
    public event Action? Changed;

    /// <summary>
    /// A checker for <paramref name="languages"/> (such as "en_GB"), or the system's language if none are given. Load
    /// with <see cref="LoadAsync"/> or <see cref="Load"/>.
    /// </summary>
    public SpellChecker(params string[] languages)
    {
        _learnedLookup = _learned.GetAlternateLookup<ReadOnlySpan<char>>();
        _ignoredLookup = _ignored.GetAlternateLookup<ReadOnlySpan<char>>();
        _languages = languages.Length > 0 ? languages : [SystemLanguage()];
    }

    /// <summary>
    /// Adds a folder of <c>.aff</c> and <c>.dic</c> files to search first (an app's own dictionaries).
    /// </summary>
    public static void AddFolder(string folder)
    {
        lock (Folders)
        {
            if (!Folders.Contains(folder))
            {
                Folders.Insert(0, folder);
            }
        }
    }

    /// <summary>
    /// The language of the session (<c>LANGUAGE</c>, <c>LC_ALL</c>, <c>LC_MESSAGES</c>, <c>LANG</c>), as "en_GB"; on
    /// Windows, where none is set, its display language; "en_US" otherwise.
    /// </summary>
    public static string SystemLanguage()
    {
        foreach (string name in (ReadOnlySpan<string>)["LANGUAGE", "LC_ALL", "LC_MESSAGES", "LANG"])
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            string first = value.Split(':')[0];
            int cut = first.IndexOfAny(['.', '@']);
            if (cut >= 0)
            {
                first = first[..cut];
            }

            if (first.Length >= 2 && first != "C" && first != "POSIX")
            {
                return first.Replace('-', '_');
            }
        }

        string culture = CultureInfo.CurrentUICulture.Name;
        if (OperatingSystem.IsWindows() && culture.Length >= 2)
        {
            return culture.Replace('-', '_');
        }

        return "en_US";
    }

    /// <summary>The languages with a dictionary installed, as "en_GB", sorted.</summary>
    public static string[] Available()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        string[] folders;
        lock (Folders)
        {
            folders = [.. Folders];
        }

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (string aff in Directory.EnumerateFiles(folder, "*.aff"))
            {
                string name = Path.GetFileNameWithoutExtension(aff);
                if (File.Exists(Path.ChangeExtension(aff, ".dic")))
                {
                    found.Add(name);
                }
            }
        }

        return [.. found];
    }

    /// <summary>Where a language's dictionary is (the path without its extension), or null.</summary>
    public static string? Find(string language)
    {
        string[] folders;
        lock (Folders)
        {
            folders = [.. Folders];
        }

        foreach (string name in Candidates(language))
        {
            foreach (string folder in folders)
            {
                string basePath = Path.Combine(folder, name);
                if (File.Exists(basePath + ".aff") && File.Exists(basePath + ".dic"))
                {
                    return basePath;
                }
            }
        }

        return null;
    }

    // en_GB, then en-GB, then the language alone ("de" finds de_DE).
    private static IEnumerable<string> Candidates(string language)
    {
        yield return language;
        yield return language.Replace('_', '-');
        int cut = language.IndexOfAny(['_', '-']);
        string lang = cut > 0 ? language[..cut] : language;
        if (lang != language)
        {
            yield return lang;
        }

        foreach (string available in Available())
        {
            if (available.StartsWith(lang + "_", StringComparison.Ordinal))
            {
                yield return available;
                yield break;
            }
        }
    }

    /// <summary>The chosen languages. Setting them loads the new dictionaries (on this thread).</summary>
    public string[] Languages
    {
        get => _languages;
        set
        {
            _languages = value;
            Load();
        }
    }

    /// <summary>The dictionaries loaded, in the order of <see cref="Languages"/> (those found).</summary>
    public IReadOnlyList<HunspellDictionary> Dictionaries => _dictionaries;

    /// <summary>True once the dictionaries are loaded (even if none were found).</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Loads the dictionaries for <see cref="Languages"/> on this thread.</summary>
    public void Load()
    {
        var list = new List<HunspellDictionary>();
        var system = new List<string>();
        foreach (string lang in _languages)
        {
            string? basePath = Find(lang);
            if (basePath == null)
            {
                if (OperatingSystem.IsWindows())
                {
                    system.Add(lang);
                }

                continue;
            }

            try
            {
                list.Add(HunspellDictionary.Load(basePath + ".aff", basePath + ".dic"));
            }
            catch (IOException)
            {
                // a dictionary that can't be read is left out
            }
            catch (InvalidDataException)
            {
                // and so is one that isn't a dictionary
            }
        }

        var chars = new StringBuilder("'’");
        foreach (HunspellDictionary dictionary in list)
        {
            foreach (char character in dictionary.WordChars)
            {
                if (!char.IsDigit(character) && chars.ToString().IndexOf(character) < 0)
                {
                    chars.Append(character);
                }
            }
        }

        _wordChars = chars.ToString();
        _dictionaries = [.. list];
        _systemLanguages = [.. system];
        IsLoaded = true;
        Interlocked.Increment(ref _version);
        Changed?.Invoke();
    }

    /// <summary>Loads the dictionaries on the thread pool; until then every word counts as right.</summary>
    public Task LoadAsync() => _loading ??= Task.Run(Load);

    /// <summary>Uses an already loaded dictionary (tests, or an app that reads its own).</summary>
    public void Use(params HunspellDictionary[] dictionaries)
    {
        _dictionaries = dictionaries;
        IsLoaded = true;
        Interlocked.Increment(ref _version);
        Changed?.Invoke();
    }

    public int Version => Volatile.Read(ref _version);

    public ReadOnlySpan<char> WordChars => _wordChars;

    public bool Check(ReadOnlySpan<char> input)
    {
        scoped ReadOnlySpan<char> word = input;
        HunspellDictionary[] dicts = _dictionaries;
        WindowsSpelling[] system = SystemCheckers();
        if ((dicts.Length == 0 && system.Length == 0) || word.IsEmpty)
        {
            return true;
        }

        if (_learned.Count > 0 && (_learnedLookup.Contains(word) || LearnedLower(word)))
        {
            return true;
        }

        if (_ignored.Count > 0 && _ignoredLookup.Contains(word))
        {
            return true;
        }
        // A typographic apostrophe checks as a straight one; dictionaries that list ’ map it back with ICONV.
        Span<char> straight = stackalloc char[Math.Min(word.Length, 256)];
        if (input.Length <= 256 && input.IndexOf('’') >= 0)
        {
            input.CopyTo(straight);
            straight[..input.Length].Replace('’', '\'');
            word = straight[..input.Length];
        }

        foreach (HunspellDictionary dictionary in dicts)
        {
            if (dictionary.Check(word))
            {
                return true;
            }
        }

        foreach (WindowsSpelling checker in system)
        {
            if (checker.Check(word))
            {
                return true;
            }
        }

        return false;
    }

    // Windows' checkers for the languages with no Hunspell file, made on the thread that checks (the app's, which COM
    // ties them to) when first asked after a load, and again only when a load changes the languages.
    private WindowsSpelling[] SystemCheckers()
    {
        string[] languages = _systemLanguages;
        if (!OperatingSystem.IsWindows() || ReferenceEquals(languages, _systemMadeFor))
        {
            return _system;
        }

        foreach (WindowsSpelling old in _system)
        {
            old.Dispose();
        }

        var made = new List<WindowsSpelling>();
        foreach (string language in languages)
        {
            if (WindowsSpelling.TryCreate(language) is { } checker)
            {
                made.Add(checker);
            }
        }

        _system = [.. made];
        _systemMadeFor = languages;
        return _system;
    }

    // "Gpucs" at the start of a sentence is right if "gpucs" was learned.
    private bool LearnedLower(ReadOnlySpan<char> word)
    {
        if (word.Length > 128 || !char.IsUpper(word[0]))
        {
            return false;
        }

        Span<char> lower = stackalloc char[word.Length];
        word.ToLowerInvariant(lower);
        return _learnedLookup.Contains(lower);
    }

    public string[] Suggest(ReadOnlySpan<char> word, int max = 5)
    {
        HunspellDictionary[] dicts = _dictionaries;
        WindowsSpelling[] system = SystemCheckers();
        string plain = word.ToString().Replace('’', '\'');
        if (dicts.Length == 1 && system.Length == 0)
        {
            return Typographic(dicts[0].Suggest(plain, max), word);
        }
        // several dictionaries: take turns, so each language's best comes first
        var lists = new List<string[]>();
        foreach (HunspellDictionary dictionary in dicts)
        {
            lists.Add(dictionary.Suggest(plain, max));
        }

        foreach (WindowsSpelling checker in system)
        {
            lists.Add(checker.Suggest(plain, max));
        }

        var all = new List<string>();
        for (int i = 0; all.Count < max; i++)
        {
            bool any = false;
            foreach (string[] list in lists)
            {
                if (i >= list.Length)
                {
                    continue;
                }

                any = true;
                if (!all.Contains(list[i]))
                {
                    all.Add(list[i]);
                }

                if (all.Count == max)
                {
                    break;
                }
            }

            if (!any)
            {
                break;
            }
        }

        return Typographic([.. all], word);
    }

    // The person typed ’: suggest with ’ too.
    private static string[] Typographic(string[] list, ReadOnlySpan<char> word)
    {
        if (word.IndexOf('’') < 0)
        {
            return list;
        }

        for (int i = 0; i < list.Length; i++)
        {
            list[i] = list[i].Replace('\'', '’');
        }

        return list;
    }

    /// <summary>A file of learned words, one per line: read now, and written each time a word is learned.</summary>
    public string? LearnedWordsFile
    {
        get => _learnedFile;
        set
        {
            _learnedFile = value;
            if (value != null && File.Exists(value))
            {
                foreach (string line in File.ReadAllLines(value))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                    {
                        _learned.Add(trimmed);
                    }
                }

                Interlocked.Increment(ref _version);
            }
        }
    }
    private string? _learnedFile;

    /// <summary>The words learned, in no order.</summary>
    public IReadOnlyCollection<string> LearnedWords => _learned;

    /// <summary>Adds a word to the dictionary for good (and to <see cref="LearnedWordsFile"/>).</summary>
    public void Learn(string word)
    {
        // The file is a word a line, each trimmed as it's read: a word with a line's end in it would come back two.
        if (string.IsNullOrWhiteSpace(word) || word.AsSpan().IndexOfAnyInRange('\0', '\u001f') >= 0
            || word.Trim().Length != word.Length || !_learned.Add(word))
        {
            return;
        }

        Interlocked.Increment(ref _version);
        if (_learnedFile == null)
        {
            return;
        }

        string? dir = Path.GetDirectoryName(_learnedFile);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.AppendAllText(_learnedFile, word + "\n");
    }

    /// <summary>Takes a learned word out again.</summary>
    public void Forget(string word)
    {
        if (!_learned.Remove(word))
        {
            return;
        }

        Interlocked.Increment(ref _version);
        if (_learnedFile != null)
        {
            var lines = new List<string>(_learned);
            lines.Sort(StringComparer.Ordinal);
            File.WriteAllLines(_learnedFile, lines);
        }
    }

    /// <summary>Stops marking a word until the app closes.</summary>
    public void Ignore(string word)
    {
        if (string.IsNullOrEmpty(word) || !_ignored.Add(word))
        {
            return;
        }

        Interlocked.Increment(ref _version);
    }
}
