using System;
using System.Collections.Generic;
using System.Globalization;

namespace CushtyUI.Analyzers;

/// <summary>Whether a hole's format suits its type (CUSHTY021), tried on a sample value of the type.</summary>
internal static class Formats
{
    private static readonly HashSet<string> Numbers = new(StringComparer.Ordinal)
    {
        "int", "long", "uint", "ulong", "short", "ushort", "byte", "sbyte", "float", "double", "decimal",
    };

    private static readonly HashSet<string> Integers = new(StringComparer.Ordinal)
    {
        "int", "long", "uint", "ulong", "short", "ushort", "byte", "sbyte",
    };

    private static readonly HashSet<string> Dates = new(StringComparer.Ordinal)
    {
        "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly",
    };

    /// <summary>What's wrong with a hole's format, or null when it suits the hole's type.</summary>
    public static string? Problem(string type, string name, bool isEnum, string format)
    {
        if (format.Length == 0)
        {
            return null;
        }

        if (type == "string" || isEnum)
        {
            return $"'{{{name}:{format}}}': a {(isEnum ? "choice" : "string")} hole takes no format, and it is " +
                "written as it is";
        }

        try
        {
            if (Numbers.Contains(type))
            {
                char letter = char.ToUpperInvariant(format[0]);
                bool standard = format.Length <= 3 && char.IsLetter(format[0])
                    && (format.Length == 1 || int.TryParse(format.Substring(1), out _));
                if (standard && "CDEFGNPRX".IndexOf(letter) < 0)
                {
                    return $"'{{{name}:{format}}}': '{format}' isn't a number's format: N0, F2, P0, C, or 0.## " +
                        "and the like";
                }

                if (standard && letter is 'D' or 'X' && !Integers.Contains(type))
                {
                    return $"'{{{name}:{format}}}': {format} is for whole numbers, and {name} is a {type}";
                }

                if (!standard && format.IndexOf('0') < 0 && format.IndexOf('#') < 0)
                {
                    return $"'{{{name}:{format}}}': {format} has no digit in it (0 or #), so the number isn't shown; " +
                        "a number's format is N0, F2, P0, or 0.## and the like";
                }

                _ = 1234.5m.ToString(format, CultureInfo.InvariantCulture);
                return null;
            }

            if (Dates.Contains(type))
            {
                if (format.Length == 1 && "dDfFgGmMoOrRsStTuUyY".IndexOf(format[0]) < 0)
                {
                    return $"'{{{name}:{format}}}': '{format}' isn't a date's format: d, D, t, or d MMM and the like";
                }

                if (LooksNumeric(format))
                {
                    return $"'{{{name}:{format}}}': {format} is a number's format, and {name} is a {type}";
                }

                _ = new DateTime(2026, 3, 9, 14, 5, 0).ToString(format, CultureInfo.InvariantCulture);
                return null;
            }

            if (type == "TimeSpan")
            {
                _ = new TimeSpan(1, 2, 3).ToString(format, CultureInfo.InvariantCulture);
            }
        }
        catch (FormatException)
        {
            return $"'{{{name}:{format}}}': '{format}' can't format a {type}";
        }

        return null;
    }

    // N0, F2, #,##0: a number's, which a date would write as its letters.
    private static bool LooksNumeric(string format) =>
        format.IndexOf('#') >= 0 || format[0] == '0'
        || (format.Length <= 3
            && "NnCcPpEeXx".IndexOf(format[0]) >= 0
            && (format.Length == 1 || char.IsDigit(format[1])));
}
