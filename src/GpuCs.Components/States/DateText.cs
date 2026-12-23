using System.Globalization;

namespace GpuCs.UI;

/// <summary>Reads a date as people type one.</summary>
internal static class DateText
{
    // The most digits written together: 08032026.
    private const int MostDigits = 8;
    private const int MostMonths = 13;

    /// <summary>
    /// Reads a date as the field shows it (<paramref name="format"/>) or in numbers in the order the culture writes
    /// them, whatever parts them (<c>8/3/2026</c>, <c>8.3.26</c>, <c>8-3</c>, <c>080326</c>), the year first when it
    /// has four digits (<c>2026-03-08</c>), or with the month's name or its start (<c>8 mar</c>,
    /// <c>March 8th, 2026</c>). A date with no year is in the year of <paramref name="near"/>.
    /// </summary>
    public static bool TryRead(
        ReadOnlySpan<char> text, string format, CultureInfo culture, DateOnly near, out DateOnly day)
    {
        // A format with no year is read below, where the year is near's and not the clock's.
        if (HasYear(format)
            && DateOnly.TryParseExact(text, format, culture, DateTimeStyles.AllowWhiteSpaces, out day))
        {
            return true;
        }

        day = default;
        var parts = new Parts();
        return ReadParts(text, culture, ref parts)
            && TryArrange(ref parts, culture)
            && TryMake(parts, culture, near, out day);
    }

    /// <summary>Whether a date written in the format says its year.</summary>
    public static bool HasYear(string format) =>
        format.Length == 1 ? format[0] is not ('m' or 'M') : format.Contains('y');

    // The numbers typed, in order, with how many digits each has, then what each turned out to be.
    private ref struct Parts
    {
        public (int Number, int Digits) First, Second, Third;
        public int Count;
        public int Month;     // 0: not known yet
        public int Day;
        public int Year;      // -1: not typed
        public int YearDigits;
    }

    private static bool ReadParts(ReadOnlySpan<char> text, CultureInfo culture, ref Parts parts)
    {
        int at = 0;
        while (at < text.Length)
        {
            if (Digit(text[at]) >= 0)
            {
                int number = 0, digits = 0;
                for (; at < text.Length && Digit(text[at]) is >= 0 and int digit; at++)
                {
                    if (++digits > MostDigits)
                    {
                        return false;
                    }

                    number = (number * 10) + digit;
                }

                if (!Add(ref parts, (number, digits)))
                {
                    return false;
                }

                continue;
            }

            int start = at;
            while (at < text.Length && IsLetter(text[at]))
            {
                at++;
            }

            if (at == start)
            {
                at++; // what parts them
            }
            else if (!ReadWord(text[start..at], culture, ref parts))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Add(ref Parts parts, (int Number, int Digits) number)
    {
        switch (parts.Count++)
        {
            case 0:
                parts.First = number;
                return true;
            case 1:
                parts.Second = number;
                return true;
            case 2:
                parts.Third = number;
                return true;
            default:
                return false;
        }
    }

    // A month's name, once; a day's is passed over, and so are the short words round a date (8th, 8 de marzo).
    private static bool ReadWord(ReadOnlySpan<char> word, CultureInfo culture, ref Parts parts)
    {
        DatePatterns patterns = DatePatterns.Of(culture);
        if (MonthNamed(word, culture, patterns) is > 0 and int month)
        {
            bool first = parts.Month == 0;
            parts.Month = month;
            return first;
        }

        return word.Length <= 2 || IsDayName(word, culture, patterns);
    }

    // The month whose name this is, or the only one whose name starts with it; 0 for none.
    private static int MonthNamed(ReadOnlySpan<char> word, CultureInfo culture, DatePatterns patterns)
    {
        // A Hebrew month's name doesn't say its number, which the year's leap month moves.
        if (culture.DateTimeFormat.Calendar is HebrewCalendar)
        {
            return 0;
        }

        int started = 0;
        bool several = false;
        foreach (string[] names in patterns.MonthNames)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (!StartsWith(names[i], word, culture))
                {
                    continue;
                }

                if (names[i].AsSpan().TrimEnd('.').Length == word.Length)
                {
                    return i + 1;
                }

                several |= started > 0 && started != i + 1;
                started = i + 1;
            }
        }

        return word.Length < 3 || several ? 0 : started;
    }

    private static bool IsDayName(ReadOnlySpan<char> word, CultureInfo culture, DatePatterns patterns)
    {
        foreach (string name in patterns.DayNames)
        {
            if (StartsWith(name, word, culture))
            {
                return true;
            }
        }

        return false;
    }

    // In either case, and with or without its accents: fev for février.
    private static bool StartsWith(string name, ReadOnlySpan<char> word, CultureInfo culture) =>
        name.Length >= word.Length
        && culture.CompareInfo.IsPrefix(name, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    // Which number is the day, which the month and which the year.
    private static bool TryArrange(ref Parts parts, CultureInfo culture)
    {
        parts.Year = -1;
        if (parts.Month > 0)
        {
            bool yearFirst = parts.Count == 2 && parts.First.Digits > 2;
            (int day, int dayDigits) = yearFirst ? parts.Second : parts.First;
            if (parts.Count == 2)
            {
                SetYear(ref parts, yearFirst ? parts.First : parts.Second);
            }

            parts.Day = day;
            return parts.Count is 1 or 2 && dayDigits <= 2;
        }

        string order = culture.DateTimeFormat.ShortDatePattern;
        bool dayFirst = order.IndexOf('d') < order.IndexOf('M');
        bool startsWithYear = order.IndexOf('y') < order.IndexOf('M') && order.IndexOf('y') < order.IndexOf('d');
        if (parts.Count == 1 && !Split(ref parts, startsWithYear))
        {
            return false;
        }

        (int Number, int Digits) first = parts.First, second = parts.Second;
        if (parts.Count == 3)
        {
            // Four digits are the year wherever they are; else it's where the culture has it.
            bool yearFirst = parts.First.Digits > 2 || (startsWithYear && parts.Third.Digits <= 2);
            SetYear(ref parts, yearFirst ? parts.First : parts.Third);
            if (yearFirst)
            {
                (first, second) = (parts.Second, parts.Third);
                dayFirst = false; // year, month, day
            }
        }

        (parts.Day, parts.Month) = dayFirst ? (first.Number, second.Number) : (second.Number, first.Number);
        return parts.Count is 2 or 3 && first.Digits <= 2 && second.Digits <= 2;
    }

    // Digits written together: 0803, 080326, 08032026 or 20260308.
    private static bool Split(ref Parts parts, bool startsWithYear)
    {
        (int number, int digits) = parts.First;
        switch (digits)
        {
            case 4:
                (parts.First, parts.Second) = ((number / 100, 2), (number % 100, 2));
                parts.Count = 2;
                return true;
            case 6:
                (parts.First, parts.Second) = ((number / 10_000, 2), (number / 100 % 100, 2));
                parts.Third = (number % 100, 2);
                parts.Count = 3;
                return true;
            case 8 when startsWithYear || (number / 10_000 % 100 > 12 && number / 1_000_000 is 19 or 20):
                (parts.First, parts.Second) = ((number / 10_000, 4), (number / 100 % 100, 2));
                parts.Third = (number % 100, 2);
                parts.Count = 3;
                return true;
            case 8:
                (parts.First, parts.Second) = ((number / 1_000_000, 2), (number / 10_000 % 100, 2));
                parts.Third = (number % 10_000, 4);
                parts.Count = 3;
                return true;
            default:
                return false;
        }
    }

    private static void SetYear(ref Parts parts, (int Number, int Digits) year) =>
        (parts.Year, parts.YearDigits) = year;

    private static bool TryMake(in Parts parts, CultureInfo culture, DateOnly near, out DateOnly day)
    {
        day = default;
        if (parts.Month is < 1 or > MostMonths || parts.Day is < 1 or > 32)
        {
            return false;
        }

        Calendar calendar = culture.DateTimeFormat.Calendar;
        try
        {
            int year = parts.Year;
            if (year < 0)
            {
                year = calendar.GetYear(near.ToDateTime(TimeOnly.MinValue));
            }
            else if (parts.YearDigits <= 2)
            {
                year = calendar.ToFourDigitYear(year);
            }

            if (parts.Month > calendar.GetMonthsInYear(year)
                || parts.Day > calendar.GetDaysInMonth(year, parts.Month))
            {
                return false;
            }

            day = DateOnly.FromDateTime(calendar.ToDateTime(year, parts.Month, parts.Day, 0, 0, 0, 0));
            return true;
        }
        catch (ArgumentException)
        {
            return false; // a year the calendar doesn't hold
        }
    }

    private static int Digit(char character) => CharUnicodeInfo.GetDecimalDigitValue(character);

    private static bool IsLetter(char character) =>
        char.IsLetter(character)
        || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark;
}
