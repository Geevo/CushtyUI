namespace GpuCs.UI;

/// <summary>
/// An app's words in every language it ships: what the generator makes of a <c>Strings</c> folder, one book a
/// folder, behind the <c>Strings</c> class it writes. The source language's words are that class's own literals; a
/// translation's are made when the app first shows it, once.
/// </summary>
public sealed class StringBook
{
    private const int Forms = 6;

    private readonly LanguageInfo[] _languages;
    private readonly sbyte[] _pluralHoles;
    private readonly int[] _starts;
    private readonly Func<int, StringPack> _load;
    private readonly StringPack?[] _packs;
    private StringPack _pack;

    /// <param name="languages">The languages the folder has, the source first.</param>
    /// <param name="pluralHoles">
    /// For each key with holes, in order, the hole whose number picks its plural form, or -1 for a key with one form.
    /// </param>
    /// <param name="load">A language's words, by its place in <paramref name="languages"/>.</param>
    public StringBook(LanguageInfo[] languages, sbyte[] pluralHoles, Func<int, StringPack> load)
    {
        _languages = languages;
        _pluralHoles = pluralHoles;
        _starts = new int[pluralHoles.Length];
        int slot = 0;
        for (int key = 0; key < pluralHoles.Length; key++)
        {
            _starts[key] = slot;
            slot += pluralHoles[key] < 0 ? 1 : Forms;
        }

        _load = load;
        _packs = new StringPack?[languages.Length];
        _pack = Pack(0);
        AppLanguage.Register(this);
    }

    /// <summary>The languages the app ships, the source first, each named in itself.</summary>
    public ReadOnlySpan<LanguageInfo> Languages => _languages;

    /// <summary>The language shown, one of <see cref="Languages"/>.</summary>
    public LanguageInfo Language { get; private set; }

    /// <summary>
    /// The plain keys' words in the language shown, in the generator's order; null in the source language.
    /// </summary>
    public string[]? Words => _pack.Words;

    internal int PluralHole(int key) => _pluralHoles[key];

    internal ReadOnlySpan<char> Template(int key, long count)
    {
        int start = _starts[key];
        if (_pluralHoles[key] < 0)
        {
            return _pack.Phrases[start];
        }

        long number = count == long.MinValue ? long.MaxValue : Math.Abs(count);
        PluralForm form = _pack.Plural(number);
        return _pack.Phrases[start + (int)form] ?? _pack.Phrases[start + (int)PluralForm.Other];
    }

    // Shows the language that best matches the tag asked for: itself, then its language without the region (fr for
    // fr-CA), then another region of that language, then the source.
    internal void Use(string? tag)
    {
        _pack = Pack(tag == null ? 0 : AppLanguage.Match(tag, _languages));
    }

    private StringPack Pack(int language)
    {
        Language = _languages[language];
        return _packs[language] ??= _load(language);
    }
}

/// <summary>One language's words in a <see cref="StringBook"/> (written by the generator).</summary>
/// <param name="words">The plain keys' words, or null for the source language, whose are literals.</param>
/// <param name="phrases">
/// Each key with holes, in order: its text, or its six plural forms (zero one two few many other), a form the
/// language doesn't use null. A hole is its place in the key's list, <c>{0}</c>, with a format after a colon.
/// </param>
/// <param name="plural">Which form a number takes in the language.</param>
public sealed class StringPack(string[]? words, string?[] phrases, Func<long, PluralForm> plural)
{
    internal string[]? Words { get; } = words;

    internal string?[] Phrases { get; } = phrases;

    internal Func<long, PluralForm> Plural { get; } = plural;
}

/// <summary>A language an app ships: its tag (<c>fr</c>, <c>pt-BR</c>) and its name in itself.</summary>
public readonly struct LanguageInfo(string tag, string name)
{
    /// <summary>The language's tag, as its file is named: <c>fr</c>, <c>pt-BR</c>.</summary>
    public string Tag { get; } = tag;

    /// <summary>The language's name in itself: <c>Français</c>.</summary>
    public string Name { get; } = name;
}

/// <summary>CLDR's plural categories: which form of a word a number takes.</summary>
public enum PluralForm
{
    Zero,
    One,
    Two,
    Few,
    Many,
    Other,
}
