using System.Globalization;

namespace CushtyUI;

/// <summary>How a language writes a date in words, with its day's name and with a short month.</summary>
internal sealed class DatePatterns
{
    private const string DayName = "dddd";
    private const string MonthName = "MMMM";
    private const string DateParts = "dMyg";

    private static DatePatterns? s_last;

    private readonly CultureInfo _culture;

    private DatePatterns(CultureInfo culture)
    {
        _culture = culture;
        string written = culture.DateTimeFormat.LongDatePattern;
        // A culture that says nothing of its own is written as in English.
        if (written == CultureInfo.InvariantCulture.DateTimeFormat.LongDatePattern)
        {
            return;
        }

        string date = WithoutDayName(written);
        if (PartAt(date, 0, 'd') < 0 || PartAt(date, 0, 'M') < 0 || PartAt(date, 0, 'y') < 0)
        {
            return;
        }

        Named = written.Contains(DayName, StringComparison.Ordinal) ? written : $"{DayName}, {date}";
        Short = date.Replace(MonthName, "MMM", StringComparison.Ordinal);
    }

    // The day's name goes with the words that belong to it, up to the date's next part: Danish 'den', a particle
    // written onto the name in Thai.
    private static string WithoutDayName(string pattern)
    {
        int at = pattern.IndexOf(DayName, StringComparison.Ordinal);
        if (at < 0)
        {
            return pattern;
        }

        int next = PartAt(pattern, at + DayName.Length, DateParts);
        string before = PartAt(pattern[..at], 0, DateParts) < 0 ? "" : pattern[..at];
        string after = next < 0 ? "" : pattern[next..];
        return (before + after).Trim(' ', ',', '\u060C', '\u3001');
    }

    // Where one of these letters next stands for a part of the date, outside quotes; -1 for nowhere.
    private static int PartAt(string pattern, int from, params ReadOnlySpan<char> parts)
    {
        bool quoted = false;
        for (int i = from; i < pattern.Length; i++)
        {
            if (pattern[i] == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && parts.Contains(pattern[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>With the day's name and the month in full: <c>lundi 23 février 2026</c>.</summary>
    public string Named { get; } = "dddd, d MMMM yyyy";

    /// <summary>With a short month and no day's name: <c>23 févr. 2026</c>.</summary>
    public string Short { get; } = "d MMM yyyy";

    /// <summary>Its months' names in each form it writes them, January first.</summary>
    public string[][] MonthNames => field ??=
    [
        _culture.DateTimeFormat.MonthNames,
        _culture.DateTimeFormat.MonthGenitiveNames,
        _culture.DateTimeFormat.AbbreviatedMonthNames,
        _culture.DateTimeFormat.AbbreviatedMonthGenitiveNames,
    ];

    /// <summary>Its days' names in full, whose starts are the short ones.</summary>
    public string[] DayNames => field ??= _culture.DateTimeFormat.DayNames;

    /// <summary>Those of a culture, kept while it is the one asked for.</summary>
    public static DatePatterns Of(CultureInfo culture) =>
        s_last is { } last && ReferenceEquals(last._culture, culture) ? last : s_last = new DatePatterns(culture);
}
