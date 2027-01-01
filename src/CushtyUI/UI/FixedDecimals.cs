using System.Globalization;

namespace CushtyUI;

/// <summary>
/// Writes a number with up to three decimals (<c>F0</c> to <c>F3</c>) as .NET does, to the digit, at a small part of
/// what it takes: .NET works each digit out in big integers, and a page of numbers writes them again each render.
/// </summary>
internal static class FixedDecimals
{
    private const int MantissaBits = 52;
    private const int MaxDigits = 20;

    private static ReadOnlySpan<ushort> Scales => [1, 10, 100, 1000];

    /// <summary>
    /// Writes <paramref name="value"/>, or says false where .NET has to: another format, a number of 2^53 or more, one
    /// that isn't finite, or too little room.
    /// </summary>
    public static bool TryWrite(
        double value, ReadOnlySpan<char> format, IFormatProvider? provider, Span<char> room, out int written)
    {
        written = 0;
        if (format is not ['F' or 'f', >= '0' and <= '3'])
        {
            return false;
        }

        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int)(bits >> MantissaBits) & 0x7FF;
        int shift = 1023 + MantissaBits - exponent; // how many of the mantissa's bits are a fraction
        if (shift <= 0 || (exponent == 0 && value != 0))
        {
            return false;
        }

        // The mantissa's 53 bits times 1000 are 63 at most: exact, and so is the half it's rounded by.
        int decimals = format[1] - '0';
        ulong mantissa = value == 0 ? 0 : ((ulong)bits & ((1UL << MantissaBits) - 1)) | (1UL << MantissaBits);
        ulong scaled = mantissa * Scales[decimals];
        ulong digits = shift >= 64 ? 0 : Rounded(scaled, shift);

        NumberFormatInfo culture = NumberFormatInfo.GetInstance(provider);
        string point = decimals > 0 ? culture.NumberDecimalSeparator : "";
        string sign = bits < 0 ? culture.NegativeSign : "";
        if (room.Length < sign.Length + point.Length + MaxDigits)
        {
            return false;
        }

        sign.CopyTo(room);
        (ulong whole, ulong fraction) = Math.DivRem(digits, Scales[decimals]);
        whole.TryFormat(room[sign.Length..], out int length, default, CultureInfo.InvariantCulture);
        written = sign.Length + length;
        point.CopyTo(room[written..]);
        written += point.Length + decimals;
        for (int at = written - 1; at >= written - decimals; at--)
        {
            (fraction, ulong digit) = Math.DivRem(fraction, 10);
            room[at] = (char)('0' + digit);
        }

        return true;
    }

    // A value's whole part, rounded: one just between two goes to the even one.
    private static ulong Rounded(ulong value, int fractionBits)
    {
        ulong half = 1UL << (fractionBits - 1);
        ulong up = value + half;
        bool tie = (up & ((half << 1) - 1)) == 0;
        ulong whole = up >> fractionBits;
        return tie ? whole & ~1UL : whole;
    }
}
