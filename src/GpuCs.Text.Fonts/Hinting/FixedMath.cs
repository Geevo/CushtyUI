// Follows FreeType 2.14.3's src/base/ftcalc.c and include/freetype/internal/ftcalc.h and ftobjs.h, the 64-bit
// versions (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Numerics;
using System.Runtime.CompilerServices;

namespace GpuCs.Text.Fonts;

/// <summary>
/// FreeType's fixed-point arithmetic as the auto-hinter uses it: 26.6 positions and 16.16 scales in 64-bit
/// longs, wrapping on overflow where FreeType's ADD_LONG and MUL_LONG do, so every result is FreeType's bit
/// for bit.
/// </summary>
internal static class FixedMath
{
    /// <summary>FT_MulFix: value times multiplier over 65536, rounded half away from zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long MulFix(long value, long multiplier)
    {
        unchecked
        {
            long product = value * multiplier;
            product += 0x8000 + (product >> 63);
            return product >> 16;
        }
    }

    /// <summary>FT_MulDiv: value times multiplier over divisor, rounded; 0x7FFFFFFF signed for divisor 0.</summary>
    public static long MulDiv(long value, long multiplier, long divisor)
    {
        unchecked
        {
            int sign = 1;
            ulong unsignedA = MoveSign(value, ref sign);
            ulong unsignedB = MoveSign(multiplier, ref sign);
            ulong unsignedC = MoveSign(divisor, ref sign);
            ulong quotient = unsignedC > 0 ? ((unsignedA * unsignedB) + (unsignedC >> 1)) / unsignedC : 0x7FFFFFFFUL;
            long result = (long)quotient;
            return sign < 0 ? -result : result;
        }
    }

    /// <summary>FT_MulDiv_No_Round: value times multiplier over divisor, truncated.</summary>
    public static long MulDivNoRound(long value, long multiplier, long divisor)
    {
        unchecked
        {
            int sign = 1;
            ulong unsignedA = MoveSign(value, ref sign);
            ulong unsignedB = MoveSign(multiplier, ref sign);
            ulong unsignedC = MoveSign(divisor, ref sign);
            ulong quotient = unsignedC > 0 ? unsignedA * unsignedB / unsignedC : 0x7FFFFFFFUL;
            long result = (long)quotient;
            return sign < 0 ? -result : result;
        }
    }

    /// <summary>FT_DivFix: value times 65536 over divisor, rounded; 0x7FFFFFFF signed where divisor is 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long DivFix(long value, long divisor)
    {
        unchecked
        {
            int sign = 1;
            ulong unsignedA = MoveSign(value, ref sign);
            ulong unsignedB = MoveSign(divisor, ref sign);
            ulong quotient = unsignedB > 0 ? ((unsignedA << 16) + (unsignedB >> 1)) / unsignedB : 0x7FFFFFFFUL;
            long result = (long)quotient;
            return sign < 0 ? -result : result;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MoveSign(long value, ref int sign)
    {
        unchecked
        {
            if (value < 0)
            {
                sign = -sign;
                return 0UL - (ulong)value;
            }

            return (ulong)value;
        }
    }

    /// <summary>FT_MSB: the index of the highest set bit of a 32-bit value, which must not be 0.</summary>
    public static int Msb(uint value) => 31 - BitOperations.LeadingZeroCount(value);

    /// <summary>FT_PIX_FLOOR.</summary>
    public static long PixFloor(long value) => value & ~63L;

    /// <summary>FT_PIX_ROUND, wrapping as FT_PIX_ROUND_LONG does.</summary>
    public static long PixRound(long value) => unchecked(value + 32) & ~63L;

    /// <summary>FT_PIX_CEIL, wrapping as FT_PIX_CEIL_LONG does.</summary>
    public static long PixCeil(long value) => unchecked(value + 63) & ~63L;

    /// <summary>
    /// FT_ABS: the value made positive, without Math.Abs's overflow check (the least value stays itself, as it does
    /// in C) and without a branch, which the signs of an outline's steps would mispredict.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Abs(long value)
    {
        long sign = value >> 63;
        return unchecked((value ^ sign) - sign);
    }

    /// <inheritdoc cref="Abs(long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Abs(int value)
    {
        int sign = value >> 31;
        return unchecked((value ^ sign) - sign);
    }

    /// <summary>FT_HYPOT: the length of a vector by alpha max plus beta min, alpha 1 and beta 3/8.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Hypot(long x, long y)
    {
        Order(Abs(x), Abs(y), out long greater, out long lesser);
        return greater + ((3 * lesser) >> 3);
    }

    /// <summary>
    /// The greater and the lesser of two values that aren't negative, so their difference can't overflow, without
    /// a branch: which is greater changes from one step of an outline to the next, and a branch mispredicts it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Order(long first, long second, out long greater, out long lesser)
    {
        long difference = first - second;
        long secondIsGreater = difference >> 63;
        greater = first - (difference & secondIsGreater);
        lesser = second + (difference & secondIsGreater);
    }

    /// <inheritdoc cref="Order(long, long, out long, out long)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Order(int first, int second, out int greater, out int lesser)
    {
        int difference = first - second;
        int secondIsGreater = difference >> 31;
        greater = first - (difference & secondIsGreater);
        lesser = second + (difference & secondIsGreater);
    }

    /// <summary>ft_corner_is_flat: whether the in and out vectors make a nearly straight line.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CornerIsFlat(long inX, long inY, long outX, long outY)
    {
        long sumX = inX + outX;
        long sumY = inY + outY;
        long lengthIn = Hypot(inX, inY);
        long lengthOut = Hypot(outX, outY);
        long lengthSum = Hypot(sumX, sumY);
        return lengthIn + lengthOut - lengthSum < (lengthSum >> 4);
    }

    /// <summary>ft_corner_orientation: the sign of the cross product of the in and out vectors.</summary>
    public static int CornerOrientation(long inX, long inY, long outX, long outY)
    {
        long delta = unchecked((inX * outY) - (inY * outX));
        return (delta > 0 ? 1 : 0) - (delta < 0 ? 1 : 0);
    }
}
