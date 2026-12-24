// Follows FreeType 2.14.3's src/cff/cffparse.c, the 64-bit build (FreeType License; David Turner, Robert Wilhelm and
// Werner Lemberg).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// The numbers of a CFF DICT, read as FreeType's cff_parse_integer, cff_parse_real and the functions over them read
/// them: an integer of one to five bytes, or a real of packed decimal digits made 16.16 fixed point, a power of ten
/// asked for folded in. A number that runs past the DICT's end reads as 0, as FreeType's limit checks make it.
/// </summary>
internal static class CffNumbers
{
    // The operator byte a real starts with.
    public const byte RealStart = 30;

    private static readonly long[] PowerTens =
    [
        1L, 10L, 100L, 1000L, 10000L, 100000L, 1000000L, 10000000L, 100000000L, 1000000000L,
    ];

    // The most each power of ten can multiply without overflowing a long: power_ten_limits.
    private static readonly long[] PowerTenLimits =
    [
        long.MaxValue / 1L,
        long.MaxValue / 10L,
        long.MaxValue / 100L,
        long.MaxValue / 1000L,
        long.MaxValue / 10000L,
        long.MaxValue / 100000L,
        long.MaxValue / 1000000L,
        long.MaxValue / 10000000L,
        long.MaxValue / 100000000L,
        long.MaxValue / 1000000000L,
    ];

    /// <summary>
    /// cff_parse_integer: the integer whose first byte is at <paramref name="start"/>. FreeType checks a number
    /// against the DICT's end only where the end is at or past where the number's bytes start.
    /// </summary>
    public static long Integer(ReadOnlySpan<byte> data, long start, long limit)
    {
        long cursor = start + 1;
        int first = data[(int)start];
        if (first == 28)
        {
            if (cursor + 2 > limit && limit >= cursor)
            {
                return 0;
            }

            return (short)((data[(int)cursor] << 8) | data[(int)cursor + 1]);
        }

        if (first == 29)
        {
            if (cursor + 4 > limit && limit >= cursor)
            {
                return 0;
            }

            // FreeType makes it a long from four bytes as unsigned: it isn't sign-extended in a 64-bit long.
            return ((uint)data[(int)cursor] << 24) | ((uint)data[(int)cursor + 1] << 16)
                | ((uint)data[(int)cursor + 2] << 8) | data[(int)cursor + 3];
        }

        if (first < 247)
        {
            return first - 139;
        }

        if (cursor + 1 > limit && limit >= cursor)
        {
            return 0;
        }

        if (first < 251)
        {
            return ((first - 247) * 256) + data[(int)cursor] + 108;
        }

        return (-(first - 251) * 256) - data[(int)cursor] - 108;
    }

    /// <summary>
    /// cff_parse_real: the real at <paramref name="start"/> times ten to <paramref name="powerTen"/>, in 16.16, or,
    /// asked for a scaling, as precise as it can be with the power of ten it is scaled by in
    /// <paramref name="scaling"/>.
    /// </summary>
    public static long Real(
        ReadOnlySpan<byte> data, long start, long limit, long powerTen, bool wantScaling, out long scaling)
    {
        scaling = 0;
        long cursor = start;
        int nibble;
        int sign = 0;
        bool exponentNegative = false;
        bool overflow = false;
        long number = 0;
        long exponent = 0;
        long exponentAdd = 0;
        long integerLength = 0;
        long fractionLength = 0;

        // The integer part. Each nibble is read high then low, a new byte every other one.
        int phase = 4;
        for (; ; )
        {
            if (phase != 0)
            {
                cursor++;
                if (cursor + 1 > limit && limit >= cursor)
                {
                    return 0;
                }
            }

            nibble = (data[(int)cursor] >> phase) & 0xF;
            phase = 4 - phase;
            if (nibble == 0xE)
            {
                sign = 1;
            }
            else if (nibble > 9)
            {
                break;
            }
            else if (number >= 0xCCCCCCCL)
            {
                // A digit that can't be added raises the exponent.
                exponentAdd++;
            }
            else if (nibble != 0 || number != 0)
            {
                integerLength++;
                number = (number * 10) + nibble;
            }
        }

        if (nibble == 0xA)
        {
            for (; ; )
            {
                if (phase != 0)
                {
                    cursor++;
                    if (cursor + 1 > limit && limit >= cursor)
                    {
                        return 0;
                    }
                }

                nibble = (data[(int)cursor] >> phase) & 0xF;
                phase = 4 - phase;
                if (nibble >= 10)
                {
                    break;
                }

                if (nibble == 0 && number == 0)
                {
                    exponentAdd--;
                }
                else if (number < 0xCCCCCCCL && fractionLength < 9)
                {
                    fractionLength++;
                    number = (number * 10) + nibble;
                }
            }
        }

        if (nibble == 12)
        {
            exponentNegative = true;
            nibble = 11;
        }

        if (nibble == 11)
        {
            for (; ; )
            {
                if (phase != 0)
                {
                    cursor++;
                    if (cursor + 1 > limit && limit >= cursor)
                    {
                        return 0;
                    }
                }

                nibble = (data[(int)cursor] >> phase) & 0xF;
                phase = 4 - phase;
                if (nibble >= 10)
                {
                    break;
                }

                if (exponent > 1000)
                {
                    overflow = true;
                }
                else
                {
                    exponent = (exponent * 10) + nibble;
                }
            }

            if (exponentNegative)
            {
                exponent = -exponent;
            }
        }

        if (number == 0)
        {
            return 0;
        }

        long result;
        if (overflow)
        {
            result = exponentNegative ? 0 : 0x7FFFFFFFL;
            return sign != 0 ? -result : result;
        }

        exponent += powerTen + exponentAdd;
        if (wantScaling)
        {
            result = ScaledReal(number, exponent, integerLength, fractionLength, out scaling);
        }
        else
        {
            result = UnscaledReal(number, exponent, integerLength, fractionLength);
        }

        return sign != 0 ? -result : result;
    }

    // cff_parse_real's ending where a scaling is asked for: the digits kept as 16.16 with the power of ten apart.
    private static long ScaledReal(
        long number, long exponent, long integerLength, long fractionLength, out long scaling)
    {
        fractionLength += integerLength;
        exponent += integerLength;
        if (fractionLength > 5)
        {
            if (number / PowerTens[fractionLength - 5] > 0x7FFFL)
            {
                scaling = exponent - 4;
                return FixedMath.DivFix(number, PowerTens[fractionLength - 4]);
            }

            scaling = exponent - 5;
            return FixedMath.DivFix(number, PowerTens[fractionLength - 5]);
        }

        if (number > 0x7FFFL)
        {
            scaling = exponent - fractionLength + 1;
            return FixedMath.DivFix(number, 10);
        }

        if (exponent > 0)
        {
            // Make the scaling as small as it can be.
            long newFractionLength = Math.Min(exponent, 5);
            long shift = newFractionLength - fractionLength;
            if (shift > 0)
            {
                exponent -= newFractionLength;
                number *= PowerTens[shift];
                if (number > 0x7FFFL)
                {
                    number /= 10;
                    exponent += 1;
                }
            }
            else
            {
                exponent -= fractionLength;
            }
        }
        else
        {
            exponent -= fractionLength;
        }

        scaling = exponent;
        return (long)((ulong)number << 16);
    }

    // cff_parse_real's ending without a scaling: the number in 16.16, 0x7FFFFFFF past what that holds.
    private static long UnscaledReal(long number, long exponent, long integerLength, long fractionLength)
    {
        integerLength += exponent;
        fractionLength -= exponent;
        if (integerLength > 5)
        {
            return 0x7FFFFFFFL;
        }

        if (integerLength < -5)
        {
            return 0;
        }

        // Drop the digits that don't count.
        if (integerLength < 0)
        {
            number /= PowerTens[-integerLength];
            fractionLength += integerLength;
        }

        if (fractionLength == 10)
        {
            number /= 10;
            fractionLength -= 1;
        }

        if (fractionLength > 0)
        {
            // FreeType's quirk: a number too big here reads as 0, not as the largest.
            if (number / PowerTens[fractionLength] > 0x7FFFL)
            {
                return 0;
            }

            return FixedMath.DivFix(number, PowerTens[fractionLength]);
        }

        number *= PowerTens[-fractionLength];
        if (number > 0x7FFFL)
        {
            return 0x7FFFFFFFL;
        }

        return (long)((ulong)number << 16);
    }

    /// <summary>cff_parse_num for a number of the DICT: a real truncated to an integer, else the integer.</summary>
    public static long Number(ReadOnlySpan<byte> data, long at, long limit)
    {
        if (data[(int)at] == RealStart)
        {
            return Real(data, at, limit, 0, false, out _) >> 16;
        }

        return Integer(data, at, limit);
    }

    /// <summary>cff_parse_num for a blended value, which FreeType keeps in 16.16 and reads rounded to a short.
    /// </summary>
    public static long BlendedNumber(int blended)
    {
        uint top = (uint)blended >> 8;
        return (short)((top + 0x80U) >> 8);
    }

    /// <summary>do_fixed for a number of the DICT: the number in 16.16, times ten to <paramref name="scaling"/>.
    /// </summary>
    public static long Fixed(ReadOnlySpan<byte> data, long at, long limit, long scaling)
    {
        if (data[(int)at] == RealStart)
        {
            return Real(data, at, limit, scaling, false, out _);
        }

        long value = Integer(data, at, limit);
        if (scaling != 0)
        {
            if ((FixedMath.Abs(value) << 16) > PowerTenLimits[scaling])
            {
                return value > 0 ? 0x7FFFFFFFL : -0x7FFFFFFFL;
            }

            value *= PowerTens[scaling];
        }

        if (value > 0x7FFF)
        {
            return 0x7FFFFFFFL;
        }

        if (value < -0x7FFF)
        {
            return -0x7FFFFFFFL;
        }

        return (long)((ulong)value << 16);
    }

    /// <summary>do_fixed for a blended value, already 16.16.</summary>
    public static long BlendedFixed(int blended, long scaling)
    {
        long value = blended;
        if (scaling != 0)
        {
            if (FixedMath.Abs(value) > PowerTenLimits[scaling])
            {
                return value > 0 ? 0x7FFFFFFFL : -0x7FFFFFFFL;
            }

            value *= PowerTens[scaling];
        }

        return value;
    }

    /// <summary>
    /// cff_parse_fixed_dynamic: the number in 16.16 as precise as it can be, with the power of ten it is scaled by.
    /// </summary>
    public static long DynamicFixed(ReadOnlySpan<byte> data, long at, long limit, out long scaling)
    {
        if (data[(int)at] == RealStart)
        {
            return Real(data, at, limit, 0, true, out scaling);
        }

        long number = Integer(data, at, limit);
        if (number <= 0x7FFFL)
        {
            scaling = 0;
            return (long)((ulong)number << 16);
        }

        int integerLength;
        for (integerLength = 5; integerLength < 10; integerLength++)
        {
            if (number < PowerTens[integerLength])
            {
                break;
            }
        }

        if (number / PowerTens[integerLength - 5] > 0x7FFFL)
        {
            scaling = integerLength - 4;
            return FixedMath.DivFix(number, PowerTens[integerLength - 4]);
        }

        scaling = integerLength - 5;
        return FixedMath.DivFix(number, PowerTens[integerLength - 5]);
    }

    /// <summary>The power of ten <paramref name="exponent"/>, 0 to 9.</summary>
    public static long PowerTen(long exponent) => PowerTens[exponent];
}
