namespace CushtyUI;

/// <summary>
/// An app's words in every language it ships: what the generator makes of a <c>Strings</c> folder, one book a
/// folder, behind the <c>Strings</c> class it writes. The source language's words are that class's own literals; a
/// translation's are made when the app first shows it, once.
/// </summary>
public sealed class StringBook
{
    private const int Forms = 6;

    private readonly sbyte[] _pluralHoles;
    private readonly byte[]? _choices;
    private readonly int[] _starts;
    private LanguageInfo[] _languages;
    private (Func<int, StringPack> Load, int Index)[] _loads;
    private StringPack?[] _packs;
    private int _shipped;
    private StringPack _pack;

    /// <summary>The words of an app in each of its languages, as the generator writes them.</summary>
    /// <param name="languages">The languages the folder has, the source first (the pseudo languages last).</param>
    /// <param name="pluralHoles">
    /// For each key with holes, in order, the hole whose number picks its plural form, or -1 for a key with one form.
    /// </param>
    /// <param name="load">A language's words, by its place in <paramref name="languages"/>.</param>
    /// <param name="framework">
    /// CushtyUI's own words: shown in the language the app's own words are, and given their languages by the app.
    /// </param>
    /// <param name="choices">
    /// For each key with holes, how many lines a select key has (one for each member of the enum its hole holds, and
    /// 'other'), 0 for the rest; null when none selects.
    /// </param>
    public StringBook(
        LanguageInfo[] languages, sbyte[] pluralHoles, Func<int, StringPack> load, bool framework = false,
        byte[]? choices = null)
    {
        _languages = languages;
        _pluralHoles = pluralHoles;
        _choices = choices;
        _starts = new int[pluralHoles.Length];
        int slot = 0;
        for (int key = 0; key < pluralHoles.Length; key++)
        {
            _starts[key] = slot;
            slot += pluralHoles[key] < 0 ? 1 : FormsOf(key);
        }

        _loads = new (Func<int, StringPack>, int)[languages.Length];
        for (int i = 0; i < languages.Length; i++)
        {
            _loads[i] = (load, i);
        }

        _packs = new StringPack?[languages.Length];
        _shipped = Shipped(languages);
        IsFramework = framework;
        _pack = Pack(0);
        AppLanguage.Register(this);
    }

    /// <summary>The languages the app ships, the source first, each named in itself.</summary>
    public ReadOnlySpan<LanguageInfo> Languages => _languages.AsSpan(0, _shipped);

    // For a translator, in a debug build: how many keys the source has, and the keys each language lacks.
    internal int KeyCount { get; private set; }

    internal string[][]? Lacking { get; private set; }

    /// <summary>
    /// In a debug build, how many keys the source has and the keys each language shipped lacks, in the order of
    /// <see cref="Languages"/> (written by the generator, for <c>lang report</c>).
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void Report(int keys, string[][] lacking)
    {
        KeyCount = keys;
        Lacking = lacking;
    }

    // Every language, the pseudo ones too.
    internal ReadOnlySpan<LanguageInfo> AllLanguages => _languages;

    /// <summary>The language shown, one of <see cref="Languages"/> (or a pseudo language).</summary>
    public LanguageInfo Language { get; private set; }

    /// <summary>
    /// The plain keys' words in the language shown, in the generator's order; null in the source language.
    /// </summary>
    public string[]? Words
    {
        get
        {
            if (!IsFramework)
            {
                s_keysRead++;
            }

            return _pack.Words;
        }
    }

    // How many of an app's keys this thread has read: the script's sweep renders once and sees whether the page
    // shows words from keys at all, before it checks the page in the pseudo languages.
    [ThreadStatic]
    private static int s_keysRead;

    internal static int KeysRead => s_keysRead;

    /// <summary>CushtyUI's own words, which follow the language the app's are shown in.</summary>
    public bool IsFramework { get; }

    // How numbers and dates are written among the words shown.
    internal System.Globalization.CultureInfo Culture { get; private set; } =
        System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>
    /// More languages for CushtyUI's own words, from the app that ships them (written by the generator): one the book
    /// has already is replaced, the source too, so an app can word the framework its own way.
    /// </summary>
    public void Add(LanguageInfo[] languages, Func<int, StringPack> load)
    {
        for (int i = 0; i < languages.Length; i++)
        {
            int at = Array.FindIndex(_languages, known => string.Equals(known.Tag, languages[i].Tag,
                StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                at = _languages.Length;
                Array.Resize(ref _languages, at + 1);
                Array.Resize(ref _loads, at + 1);
                Array.Resize(ref _packs, at + 1);
            }

            _languages[at] = languages[i];
            _loads[at] = (load, i);
            _packs[at] = null;
        }

        _shipped = Shipped(_languages);
        AppLanguage.Reapply();
    }

    internal int PluralHole(int key) => _pluralHoles[key];

    // How many forms a key with several has: a select key's lines, or the six plural forms.
    private int FormsOf(int key) => _choices != null && _choices[key] > 0 ? _choices[key] : Forms;

    internal ReadOnlySpan<char> Template(int key, in PluralNumber count, int choice = -1)
    {
        s_keysRead++;
        int start = _starts[key];
        if (_pluralHoles[key] < 0)
        {
            return _pack.Phrases[start];
        }

        if (_choices != null && _choices[key] > 0)
        {
            // The line for the enum member, else 'other', the last.
            int other = _choices[key] - 1;
            int line = (uint)choice < (uint)other ? choice : other;
            return _pack.Phrases[start + line] ?? _pack.Phrases[start + other];
        }

        PluralForm form = _pack.Plural(count);
        return _pack.Phrases[start + (int)form] ?? _pack.Phrases[start + (int)PluralForm.Other];
    }

    // Shows the language that best matches the tag asked for: itself, then its language without the region (fr for
    // fr-CA), then another region of that language, then the source. asked is the language the app was asked for, which
    // CushtyUI's own words don't take: theirs is the app's.
    internal void Use(string? tag, string? asked)
    {
        _pack = Pack(tag == null ? 0 : AppLanguage.Match(tag, _languages));
        Culture = AppLanguage.CultureFor(asked, Language.Tag, _pack.Culture);
    }

    private StringPack Pack(int language)
    {
        Language = _languages[language];
        if (_packs[language] is { } made)
        {
            return made;
        }

        (Func<int, StringPack> load, int index) = _loads[language];
        return _packs[language] = load(index);
    }

    // The languages before the pseudo ones, which a picker doesn't list.
    private static int Shipped(LanguageInfo[] languages)
    {
        int count = languages.Length;
        while (count > 1 && AppLanguage.IsPseudo(languages[count - 1].Tag))
        {
            count--;
        }

        return count;
    }
}

/// <summary>One language's words in a <see cref="StringBook"/> (written by the generator).</summary>
/// <param name="words">The plain keys' words, or null for the source language, whose are literals.</param>
/// <param name="phrases">
/// Each key with holes, in order: its text, or its six plural forms (zero one two few many other), a form the
/// language doesn't use null. A hole is its place in the key's list, <c>{0}</c>, with a format after a colon.
/// </param>
/// <param name="plural">Which form a number takes in the language.</param>
/// <param name="culture">
/// How the language writes numbers and dates (separators, month and day names, date patterns), or null for the
/// invariant culture's, as English writes them.
/// </param>
public sealed class StringPack(
    string[]? words, string?[] phrases, PluralRule plural, System.Globalization.CultureInfo? culture = null)
{
    internal string[]? Words { get; } = words;

    internal string?[] Phrases { get; } = phrases;

    internal PluralRule Plural { get; } = plural;

    internal System.Globalization.CultureInfo? Culture { get; } = culture;
}

/// <summary>Which plural form a number takes in a language (written by the generator from CLDR's rules).</summary>
public delegate PluralForm PluralRule(in PluralNumber number);

/// <summary>
/// A number as CLDR's plural rules see it: its whole part and the fraction digits it is written with, so 1 and 1.5
/// can take different forms (<c>1 hour</c>, <c>1.5 hours</c>). Negative numbers count as their size.
/// </summary>
public readonly struct PluralNumber
{
    private const int MaxDigits = 18;

    /// <summary>A whole number.</summary>
    public PluralNumber(long whole)
    {
        Whole = whole == long.MinValue ? long.MaxValue : Math.Abs(whole);
    }

    /// <summary>A number with fraction digits: as many as it is written with, trailing zeros left out.</summary>
    public PluralNumber(decimal value)
    {
        decimal size = Math.Abs(value);
        decimal whole = decimal.Truncate(size);
        Whole = whole >= long.MaxValue ? long.MaxValue : (long)whole;
        decimal fraction = size - whole;
        if (fraction == 0)
        {
            return;
        }

        // Dividing by 1.000... drops trailing zeros: 1.50 is written 1.5.
        fraction /= 1.000000000000000000000000000000000m;
        int digits = Math.Min((int)fraction.Scale, MaxDigits);
        Digits = digits;
        Fraction = (long)decimal.Round(fraction * Pow10(digits));
    }

    /// <summary>CLDR's <c>i</c>: the whole part.</summary>
    public long Whole { get; }

    /// <summary>CLDR's <c>v</c>: how many fraction digits are shown (CLDR's <c>t</c> is the same as
    /// <see cref="Fraction"/>, trailing zeros being left out).</summary>
    public int Digits { get; }

    /// <summary>CLDR's <c>f</c>: the fraction digits shown, as a whole number (5 for 1.5, 25 for 1.25).</summary>
    public long Fraction { get; }

    /// <summary>CLDR's <c>n = value</c>: the number is exactly this whole number.</summary>
    public bool Is(long whole) => Fraction == 0 && Whole == whole;

    /// <summary>A double's digits as the shortest decimal that gives it back: 0.1, not 0.10000000000000001.</summary>
    public static PluralNumber Of(double value) =>
        double.IsFinite(value) && Math.Abs(value) < 7.9e27 ? new((decimal)value) : new(long.MaxValue);

    /// <summary>A float's digits to its own precision, seven (1.1, not 1.10000002384).</summary>
    public static PluralNumber Of(float value) =>
        float.IsFinite(value) && Math.Abs(value) < 7.9e27f ? new((decimal)value) : new(long.MaxValue);

    private static decimal Pow10(int digits)
    {
        decimal power = 1;
        for (int i = 0; i < digits; i++)
        {
            power *= 10;
        }

        return power;
    }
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
    /// <summary>
    /// For 0, in languages with a form of its own for it, as Arabic. English uses <see cref="Other"/>.
    /// </summary>
    Zero,
    /// <summary>For 1: "1 file". In some languages for other numbers too, as French's 0.</summary>
    One,
    /// <summary>For 2, in languages with a form of its own for it, as Arabic.</summary>
    Two,
    /// <summary>For small numbers, in languages that tell them apart: Polish's 2 to 4.</summary>
    Few,
    /// <summary>For larger numbers, in languages that tell them apart: Polish's 5 to 21.</summary>
    Many,
    /// <summary>For every other number: "3 files". Each language has it.</summary>
    Other,
}
