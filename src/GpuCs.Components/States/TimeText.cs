using System.Globalization;

namespace GpuCs.UI;

/// <summary>Reads a time of day as people type one.</summary>
internal static class TimeText
{
    /// <summary>
    /// Reads <c>9</c>, <c>930</c>, <c>9:30</c>, <c>9.30</c>, <c>9h30</c>, <c>14:05</c> and <c>14:05:20</c>, each with
    /// <c>am</c>, <c>pm</c>, <c>a</c>, <c>p</c> or the culture's own words for them before or after, as minutes since
    /// midnight. With none of those the hour is as typed, on a 24 hour clock.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<char> text, CultureInfo culture, out int minutes)
    {
        minutes = 0;
        Span<int> numbers = stackalloc int[3];
        Span<int> digits = stackalloc int[3];
        numbers.Clear();
        digits.Clear();
        Span<char> word = stackalloc char[48];
        int groups = 0, letters = 0;
        bool inNumber = false;
        foreach (char character in text)
        {
            int digit = CharUnicodeInfo.GetDecimalDigitValue(character);
            if (digit >= 0)
            {
                groups += inNumber ? 0 : 1;
                inNumber = true;
                if (groups > numbers.Length || digits[groups - 1] == 4)
                {
                    return false;
                }

                numbers[groups - 1] = (numbers[groups - 1] * 10) + digit;
                digits[groups - 1]++;
                continue;
            }

            inNumber = false;
            bool hourMark = character is 'h' or 'H' && groups == 1 && letters == 0; // 9h30
            if (!IsLetter(character) || hourMark)
            {
                continue;
            }

            if (letters == word.Length)
            {
                return false;
            }

            word[letters++] = character;
        }

        int hour = numbers[0], minute = numbers[1];
        if (groups == 1 && digits[0] > 2)
        {
            (hour, minute) = (hour / 100, hour % 100); // 930, 1430
        }
        else if (groups == 0 || digits[0] > 2 || digits[1] > 2 || digits[2] > 2)
        {
            return false;
        }

        if (letters > 0 && !TryHalf(word[..letters], culture.DateTimeFormat, ref hour)
            && !TryAsWritten(word[..letters], culture, ref hour))
        {
            return false;
        }

        minutes = (hour * 60) + minute;
        return hour < 24 && minute < 60 && numbers[2] < 60;
    }

    // The hour on a 24 hour clock, from the word for its half of the day.
    private static bool TryHalf(ReadOnlySpan<char> word, DateTimeFormatInfo format, ref int hour)
    {
        bool morning = Says(word, format.AMDesignator) || Says(word, "am");
        bool afternoon = Says(word, format.PMDesignator) || Says(word, "pm");
        if (morning == afternoon || (morning && hour > 12))
        {
            return false;
        }

        if (hour <= 12)
        {
            hour = (hour % 12) + (afternoon ? 12 : 0);
        }

        return true;
    }

    // The hour whose time the culture writes with these letters and this number: some have words of their own round
    // one, on a 24 hour clock too (Bulgarian's "9:30 ч.").
    private static bool TryAsWritten(ReadOnlySpan<char> word, CultureInfo culture, ref int hour)
    {
        Span<char> written = stackalloc char[64];
        for (int candidate = hour % 12; candidate < 24; candidate += 12)
        {
            if (!new TimeOnly(candidate, 0).TryFormat(written, out int length, "t", culture))
            {
                return false;
            }

            if (FirstNumber(written[..length]) == hour && Says(word, written[..length], whole: true))
            {
                hour = candidate;
                return true;
            }
        }

        return false;
    }

    private static int FirstNumber(ReadOnlySpan<char> text)
    {
        int number = -1;
        foreach (char character in text)
        {
            int digit = CharUnicodeInfo.GetDecimalDigitValue(character);
            if (digit >= 0)
            {
                number = (Math.Max(number, 0) * 10) + digit;
            }
            else if (number >= 0)
            {
                break;
            }
        }

        return number;
    }

    // Half of one of a pair counts: a script outside the first 65,536 characters has letters of two.
    private static bool IsLetter(char character) => char.IsLetter(character) || char.IsSurrogate(character);

    // Whether the letters typed are the designator's, or its first unless it must be all of them: "p" for "p. m.".
    private static bool Says(ReadOnlySpan<char> word, ReadOnlySpan<char> designator, bool whole = false)
    {
        int matched = 0;
        foreach (char character in designator)
        {
            if (!IsLetter(character))
            {
                continue;
            }

            if (matched == word.Length)
            {
                return !whole;
            }

            if (char.ToLowerInvariant(character) != char.ToLowerInvariant(word[matched]))
            {
                return false;
            }

            matched++;
        }

        return matched > 0 && matched == word.Length;
    }
}
