using System.Globalization;

namespace GpuCs.UI;

/// <summary>How a language writes a date in words, with its day's name and with a short month.</summary>
internal sealed class DatePatterns
{
    private const string DayName = "dddd";
    private const string MonthName = "MMMM";

    private static DatePatterns? s_last;

    private readonly CultureInfo _culture;

    private DatePatterns(CultureInfo culture)
    {
        _culture = culture;
        string written = culture.DateTimeFormat.LongDatePattern;
        // A culture that says nothing of its own is written as in English.
        if (written == CultureInfo.InvariantCulture.DateTimeFormat.LongDatePattern
            || !written.Contains(MonthName, StringComparison.Ordinal))
        {
            return;
        }

        string date = written.Replace(DayName, "", StringComparison.Ordinal).Trim(' ', ',', '\u060C', '\u3001');
        Named = written.Contains(DayName, StringComparison.Ordinal) ? written : $"{DayName}, {date}";
        Short = date.Replace(MonthName, "MMM", StringComparison.Ordinal);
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
