using System.Collections.Concurrent;
using System.Globalization;

namespace CushtyUI;

/// <summary>
/// The language the app shows, for every window: a page reads and sets it as a bare <c>Language</c>. Setting it
/// shows each <c>Strings</c> class's words in the language that best matches, numbers and dates as that language
/// writes them, the layout right to left for Arabic, Hebrew and the like, and every window renders again.
/// </summary>
public static class AppLanguage
{
    /// <summary>The pseudo language: the source's words made longer, accented and bracketed (debug builds).</summary>
    public const string Pseudo = "pseudo";

    /// <summary>The pseudo language written right to left, the layout mirrored.</summary>
    public const string PseudoRightToLeft = "pseudo-rtl";

    private static readonly Lock Books = new();
    private static StringBook[] s_books = [];
    private static string? s_current;
    private static CultureInfo s_person = CultureInfo.CurrentCulture; // how the person has their system write them
    private static string s_personLanguage = s_person.TwoLetterISOLanguageName;

    /// <summary>
    /// The language asked for, a tag such as <c>fr</c> or <c>pt-BR</c>; before one is, the source language of the
    /// first <c>Strings</c> class the app used, or <c>en</c>.
    /// </summary>
    public static string Current
    {
        get
        {
            if (s_current != null)
            {
                return s_current;
            }

            return Primary() is { } book ? book.Languages[0].Tag : "en";
        }
    }

    /// <summary>
    /// The language the app's words are shown in: of those it ships, the best match for <see cref="Current"/>.
    /// </summary>
    public static string Shown { get; private set; } = "en";

    /// <summary>
    /// Whether the language shown is written right to left (Arabic, Hebrew, Persian, Urdu and the like, or
    /// <c>pseudo-rtl</c>): the layout is mirrored, rows running from the right.
    /// </summary>
    public static bool IsRightToLeft { get; private set; }

    /// <summary>Counts the changes of language: a window whose render saw another renders again.</summary>
    public static int Version { get; private set; }

    /// <summary>
    /// How numbers, money and dates are written: a hole in a render's text with no culture of its own takes it. It is
    /// the person's own, <see cref="CultureInfo.CurrentCulture"/> as the app starts (on Linux with the formats its
    /// region settings name, <c>LC_TIME</c> and the like), unless the app is shown in another language because that
    /// one was asked for: then it is that language's, with the person's currency. English in Britain writes £ and the
    /// day first, and an app with no German writes a German's dates as Germany does. The process's own culture stays
    /// as it was, so logs and files the app writes don't change with the language.
    /// </summary>
    public static CultureInfo Culture { get; private set; } = s_person;

    /// <summary>
    /// Shows the app in a language: each <c>Strings</c> class's best match for it (<c>fr</c>'s words for
    /// <c>fr-CA</c>), its source language where it has none. Every window renders again.
    /// </summary>
    public static void Set(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        string normal = tag.Trim().Replace('_', '-');
        if (string.Equals(normal, s_current, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (Books)
        {
            s_current = normal;
        }

        Reapply();
    }

    /// <summary>The language asked for, or null where none has been.</summary>
    internal static string? Asked => s_current;

    /// <summary>
    /// Puts back what <see cref="Asked"/> was before a language was tried. Setting <see cref="Current"/> back would ask
    /// for a language where none was: another change, which every window renders for, and another
    /// <see cref="Culture"/>.
    /// </summary>
    internal static void Restore(string? asked)
    {
        if (string.Equals(asked, s_current, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (Books)
        {
            s_current = asked;
        }

        Reapply();
    }

    /// <summary>Every language some <c>Strings</c> class the app has used ships, each once, sources first.</summary>
    public static IReadOnlyList<LanguageInfo> Shipped
    {
        get
        {
            var shipped = new List<LanguageInfo>();
            foreach (StringBook book in s_books)
            {
                if (book.IsFramework)
                {
                    continue;
                }

                foreach (LanguageInfo language in book.Languages)
                {
                    if (!shipped.Exists(known => string.Equals(known.Tag, language.Tag, StringComparison.Ordinal)))
                    {
                        shipped.Add(language);
                    }
                }
            }

            return shipped;
        }
    }

    /// <summary>Whether this build has the pseudo languages: a debug build's generated <c>Strings</c> do.</summary>
    public static bool HasPseudo
    {
        get
        {
            foreach (StringBook book in s_books)
            {
                if (!book.IsFramework && Match(Pseudo, book.AllLanguages) > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Whether a tag is one of the pseudo languages.</summary>
    public static bool IsPseudo(string tag) => tag.StartsWith(Pseudo, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a language is written right to left: Arabic, Hebrew, Persian, Urdu and the rest.</summary>
    public static bool WritesRightToLeft(string tag)
    {
        if (string.Equals(tag, PseudoRightToLeft, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        ReadOnlySpan<char> language = Base(tag);
        foreach (string rightToLeft in (ReadOnlySpan<string>)["ar", "he", "iw", "fa", "ur", "ps", "sd", "ug", "yi",
            "dv", "ckb", "syr"])
        {
            if (language.Equals(rightToLeft, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static void Register(StringBook book)
    {
        lock (Books)
        {
            s_books = [.. s_books, book];
        }

        // CushtyUI's own words, met first in a render, take the language shown and change nothing else: no window
        // renders again for them.
        if (book.IsFramework)
        {
            book.Use(Shown, s_current);
            return;
        }

        Reapply();
    }

    /// <summary>The books of words, the app's (each Strings folder) and CushtyUI's own (<c>IsFramework</c>).</summary>
    internal static StringBook[] AllBooks
    {
        get
        {
            lock (Books)
            {
                return s_books;
            }
        }
    }

    // Each book shows its best match for the language asked for: the app's first, then CushtyUI's own words in the
    // language the app's are shown in, so a French app's dialogs say Annuler and an English-only one's Cancel.
    internal static void Reapply()
    {
        string? current;
        StringBook[] books;
        lock (Books)
        {
            current = s_current;
            books = s_books;
        }

        // The app's books each show their best match; the language shown is the first that has it as asked, else
        // the first book's (an app's own Strings class, a library's after it).
        StringBook? primary = null;
        bool primaryHasIt = false;
        foreach (StringBook book in books)
        {
            if (book.IsFramework)
            {
                continue;
            }

            book.Use(current, current);
            bool hasIt = string.Equals(book.Language.Tag, current, StringComparison.OrdinalIgnoreCase);
            if (primary == null || (hasIt && !primaryHasIt))
            {
                primary = book;
                primaryHasIt = hasIt;
            }
        }

        string? shown = primary?.Language.Tag;
        foreach (StringBook book in books)
        {
            if (book.IsFramework)
            {
                book.Use(shown, current);
            }
        }

        // An app with no Strings shows its source language, left to right, except in pseudo-rtl, to check its layout.
        bool pseudoMirror = current != null
            && string.Equals(current, PseudoRightToLeft, StringComparison.OrdinalIgnoreCase);
        Shown = shown ?? (pseudoMirror ? PseudoRightToLeft : "en");
        IsRightToLeft = WritesRightToLeft(Shown);
        CushtyUI.Text.TextLanguage.App = CushtyUI.Text.TextLanguage.TagOf(Shown);
        Culture = primary?.Culture ?? s_person;
        s_datesWritten = IsPseudo(Shown) ? new() : null;
        Version++;
    }

    // In a pseudo language, what holes wrote of dates and times: words of the region's, "Monday 9 March", which come
    // from no key and need none. Null in any other language, and a new one at each change.
    private static ConcurrentDictionary<string, bool>? s_datesWritten;

    /// <summary>
    /// Whether <see cref="DateWritten"/> wants the dates a render writes: a pseudo language is shown.
    /// </summary>
    internal static bool KeepsDates => s_datesWritten != null;

    /// <summary>A hole wrote a date or a time as <paramref name="words"/>.</summary>
    internal static void DateWritten(ReadOnlySpan<char> words)
    {
        const int Most = 4096; // a clock with its seconds on a page left open writes a new one each second
        if (s_datesWritten is { } dates && words.ContainsAnyInRange('A', 'z'))
        {
            if (dates.Count >= Most)
            {
                dates.Clear();
            }

            dates.TryAdd(words.ToString(), true);
        }
    }

    /// <summary><paramref name="words"/> without the dates and times holes wrote in them.</summary>
    internal static string WithoutDates(string words)
    {
        // The longest first: "March" out of "Monday 9 March" would leave a Monday nothing wrote.
        foreach (string date in (s_datesWritten?.Keys ?? []).OrderByDescending(date => date.Length))
        {
            words = words.Replace(date, "", StringComparison.Ordinal);
        }

        return words;
    }

    /// <summary>
    /// The person's own way of writing numbers and dates as the app starts, in place of the one read as its words were
    /// first met: a culture its <c>Main</c> set, Linux's region settings, or a test's.
    /// </summary>
    internal static void UsePerson(CultureInfo culture, string language)
    {
        s_person = culture;
        s_personLanguage = language;
        Reapply();
    }

    /// <summary>
    /// How numbers and dates are written among words in language <paramref name="tag"/>: the person's own way where
    /// it's their language, or only stands in for the one asked for (<paramref name="asked"/>), which the app doesn't
    /// have. Else the language's (<paramref name="own"/>) with their currency, as a price is in the money of where
    /// they are whatever language it's read in.
    /// </summary>
    internal static CultureInfo CultureFor(string? asked, string tag, CultureInfo? own)
    {
        CultureInfo language = own ?? CultureInfo.InvariantCulture;
        if (s_personLanguage == CultureInfo.InvariantCulture.TwoLetterISOLanguageName)
        {
            return language; // the system says nothing of the person: a build with invariant globalisation
        }

        bool standsIn = asked == null
            || (!IsPseudo(asked) && !Base(tag).Equals(Base(asked), StringComparison.OrdinalIgnoreCase));
        if (standsIn || Base(tag).Equals(s_personLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return s_person;
        }

        var written = (CultureInfo)language.Clone();
        if (own == null)
        {
            WriteAsPerson(written);
        }

        written.NumberFormat.CurrencySymbol = s_person.NumberFormat.CurrencySymbol;
        written.NumberFormat.CurrencyDecimalDigits = s_person.NumberFormat.CurrencyDecimalDigits;
        return written;
    }

    // English, which every country reads and none owns: its names of months and days, and the numbers, the short dates,
    // the clock and the week's first day of where the person is.
    private static void WriteAsPerson(CultureInfo english)
    {
        english.NumberFormat = (NumberFormatInfo)s_person.NumberFormat.Clone();
        DateTimeFormatInfo person = s_person.DateTimeFormat;
        DateTimeFormatInfo dates = english.DateTimeFormat;
        dates.ShortDatePattern = person.ShortDatePattern;
        dates.DateSeparator = person.DateSeparator;
        dates.ShortTimePattern = person.ShortTimePattern;
        dates.LongTimePattern = person.LongTimePattern;
        dates.TimeSeparator = person.TimeSeparator;
        dates.FirstDayOfWeek = person.FirstDayOfWeek;
        dates.FullDateTimePattern = dates.LongDatePattern + " " + dates.LongTimePattern;
    }

    /// <summary>
    /// Which of <paramref name="languages"/> best shows <paramref name="tag"/>: the same tag, then the language without
    /// its region (<c>fr</c> for <c>fr-CA</c>), then another region of it (<c>pt-PT</c> for <c>pt-BR</c>), else the
    /// first (the source).
    /// </summary>
    public static int Match(string tag, ReadOnlySpan<LanguageInfo> languages)
    {
        for (int i = 0; i < languages.Length; i++)
        {
            if (string.Equals(languages[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        if (IsPseudo(tag))
        {
            return 0;
        }

        ReadOnlySpan<char> language = Base(tag);
        for (int i = 0; i < languages.Length; i++)
        {
            if (languages[i].Tag.AsSpan().Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < languages.Length; i++)
        {
            if (Base(languages[i].Tag).Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return 0;
    }

    // The app's own words: the first book that isn't CushtyUI's.
    private static StringBook? Primary()
    {
        foreach (StringBook book in s_books)
        {
            if (!book.IsFramework)
            {
                return book;
            }
        }

        return null;
    }

    private static ReadOnlySpan<char> Base(string tag)
    {
        int dash = tag.IndexOf('-');
        return dash < 0 ? tag : tag.AsSpan(0, dash);
    }
}
