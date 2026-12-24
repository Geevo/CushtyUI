using System.Globalization;

namespace CushtyUI.Hosting;

// How the person writes numbers, money, dates and times, where Linux's region settings set that apart from the language
// (LC_NUMERIC, LC_MONETARY and LC_TIME, which .NET doesn't read): an English desktop with British or German formats.
internal static class SystemRegion
{
    /// <summary>
    /// <paramref name="person"/>, the culture .NET read, with the formats the variables name; null where they set
    /// none apart from it. <paramref name="culture"/> finds a tag's culture, or null.
    /// </summary>
    public static CultureInfo? Read(
        CultureInfo person, Func<string, string?> variable, Func<string, CultureInfo?> culture)
    {
        // LC_ALL is over them all, and .NET has read it. A build with invariant globalisation has no cultures.
        if (!string.IsNullOrEmpty(variable("LC_ALL")) || person.Name.Length == 0)
        {
            return null;
        }

        // What a category doesn't say, LANG does: LC_MESSAGES, which .NET takes over it, is the words' alone.
        string? general = SystemLanguage.Tag(variable("LANG"));
        string? TagOf(string category)
        {
            string? set = variable(category);
            string? tag = string.IsNullOrEmpty(set) ? general : SystemLanguage.Tag(set);
            return string.Equals(tag, person.Name, StringComparison.OrdinalIgnoreCase) ? null : tag;
        }

        CultureInfo? Of(string? tag) => tag == null ? null : culture(tag);
        string? timeTag = TagOf("LC_TIME");
        CultureInfo? numbers = Of(TagOf("LC_NUMERIC"));
        CultureInfo? money = Of(TagOf("LC_MONETARY"));
        CultureInfo? time = Of(timeTag);
        if (numbers == null && money == null && time == null)
        {
            return null;
        }

        var written = (CultureInfo)person.Clone();
        if (numbers != null)
        {
            CopyNumbers(numbers.NumberFormat, written.NumberFormat);
        }

        if (money != null)
        {
            CopyMoney(money.NumberFormat, written.NumberFormat);
        }

        if (time != null)
        {
            string timeLanguage = timeTag!.Split('-')[0];
            if (string.Equals(timeLanguage, person.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase))
            {
                written.DateTimeFormat = (DateTimeFormatInfo)time.DateTimeFormat.Clone();
            }
            else
            {
                CopyTime(time.DateTimeFormat, written.DateTimeFormat);
            }
        }

        return written;
    }

    /// <summary>The culture of a tag, or null where there's none by it.</summary>
    public static CultureInfo? Find(string tag)
    {
        try
        {
            return CultureInfo.GetCultureInfo(tag);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static void CopyNumbers(NumberFormatInfo from, NumberFormatInfo to)
    {
        to.NumberDecimalSeparator = from.NumberDecimalSeparator;
        to.NumberGroupSeparator = from.NumberGroupSeparator;
        to.NumberGroupSizes = from.NumberGroupSizes;
        to.PercentDecimalSeparator = from.PercentDecimalSeparator;
        to.PercentGroupSeparator = from.PercentGroupSeparator;
        to.PercentGroupSizes = from.PercentGroupSizes;
        to.PercentPositivePattern = from.PercentPositivePattern;
        to.PercentNegativePattern = from.PercentNegativePattern;
    }

    private static void CopyMoney(NumberFormatInfo from, NumberFormatInfo to)
    {
        to.CurrencySymbol = from.CurrencySymbol;
        to.CurrencyDecimalDigits = from.CurrencyDecimalDigits;
        to.CurrencyDecimalSeparator = from.CurrencyDecimalSeparator;
        to.CurrencyGroupSeparator = from.CurrencyGroupSeparator;
        to.CurrencyGroupSizes = from.CurrencyGroupSizes;
        to.CurrencyPositivePattern = from.CurrencyPositivePattern;
        to.CurrencyNegativePattern = from.CurrencyNegativePattern;
    }

    // Another language's dates, among this one's words: written in its order where they're all figures, and the week
    // starts on its day, but the months and days keep this language's names.
    private static void CopyTime(DateTimeFormatInfo from, DateTimeFormatInfo to)
    {
        to.FirstDayOfWeek = from.FirstDayOfWeek;
        to.CalendarWeekRule = from.CalendarWeekRule;
        to.TimeSeparator = from.TimeSeparator;
        to.ShortTimePattern = from.ShortTimePattern;
        to.LongTimePattern = from.LongTimePattern;
        if (!from.ShortDatePattern.Contains("MMM", StringComparison.Ordinal))
        {
            to.DateSeparator = from.DateSeparator;
            to.ShortDatePattern = from.ShortDatePattern;
        }
    }
}
