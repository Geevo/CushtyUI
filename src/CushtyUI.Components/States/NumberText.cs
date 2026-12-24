using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CushtyUI;

/// <summary>Numbers as people type them: <c>2,345.50</c> in English, <c>2.345,50</c> in German.</summary>
internal static class NumberText
{
    private const int GroupSize = 3;
    private const char ArabicDecimal = '\u066B';
    private const char ArabicGroup = '\u066C';

    [InlineArray(64)]
    private struct Characters
    {
        private char _first;
    }

    /// <summary>
    /// Reads a number. A mark on its own is the culture's decimal point, or parts thousands where exactly three digits
    /// follow one to three (<c>2.345</c> in German); a culture's other mark is a decimal point too where that can't be
    /// meant (<c>2.5</c> in German). Of two kinds the last is the point.
    /// </summary>
    public static bool TryRead<TNumber>(ReadOnlySpan<char> text, CultureInfo culture, out TNumber value)
        where TNumber : struct, INumber<TNumber>
    {
        value = TNumber.Zero;
        Characters plain = default;
        int length = 0;
        foreach (char character in text)
        {
            if (char.IsWhiteSpace(character)
                || character is '\'' or '\u2019'
                || char.GetUnicodeCategory(character) == UnicodeCategory.Format)
            {
                continue; // what parts thousands in French and Swiss German, and the marks round an Arabic minus
            }

            if (length == 64)
            {
                return false;
            }

            plain[length++] = character == '\u2212' ? '-' : character;
        }

        Span<char> number = plain[..length];
        int point = PointIn(number, culture);
        if (!GroupsHold(number, point))
        {
            return false;
        }

        int kept = 0;
        for (int i = 0; i < length; i++)
        {
            if (i == point)
            {
                number[kept++] = '.';
            }
            else if (!IsMark(number[i]))
            {
                number[kept++] = number[i];
            }
        }

        return TNumber.TryParse(number[..kept], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && TNumber.IsFinite(value);
    }

    // Where the decimal point is: -1 for a whole number.
    private static int PointIn(ReadOnlySpan<char> number, CultureInfo culture)
    {
        int last = number.LastIndexOfAny(".,\u066B\u066C");
        if (last < 0)
        {
            return -1;
        }

        char mark = number[last];
        int first = number.IndexOfAny(".,\u066B\u066C");
        if (first != last)
        {
            return number[first] == mark ? -1 : last; // 1.234.567 is whole, 1.234,5 isn't
        }

        if (mark == ArabicDecimal || culture.NumberFormat.NumberDecimalSeparator.Contains(mark))
        {
            return last;
        }

        ReadOnlySpan<char> before = number[..last].TrimStart("+-");
        bool leads = before.Length is > 0 and <= GroupSize && before[0] != '0';
        bool groups = leads && number.Length - last - 1 == GroupSize;
        return groups || mark == ArabicGroup ? -1 : last;
    }

    // Whether what's before the point is parted in threes by one mark, or not at all: 1,2,3 isn't a number.
    private static bool GroupsHold(ReadOnlySpan<char> number, int point)
    {
        ReadOnlySpan<char> whole = number[..(point < 0 ? number.Length : point)].TrimStart("+-");
        int digits = 0;
        char mark = '\0';
        foreach (char character in whole)
        {
            if (!IsMark(character))
            {
                digits++;
                continue;
            }

            bool fits = mark == '\0' ? digits is > 0 and <= GroupSize : digits == GroupSize && character == mark;
            if (!fits)
            {
                return false;
            }

            mark = character;
            digits = 0;
        }

        return (mark == '\0' || digits == GroupSize) && (point < 0 || mark == '\0' || number[point] != mark);
    }

    private static bool IsMark(char character) => character is '.' or ',' or ArabicDecimal or ArabicGroup;
}
