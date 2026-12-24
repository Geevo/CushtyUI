// Follows FreeType 2.14.3's src/base/ftcalc.c and include/freetype/internal/ftcalc.h and ftobjs.h, the 64-bit
// versions (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Numerics;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// FreeType's fixed-point arithmetic as the auto-hinter uses it: 26.6 positions and 16.16 scales in 64-bit
/// longs, wrapping on overflow where FreeType's ADD_LONG and MUL_LONG do, so every result is FreeType's bit
/// for bit.
/// </summary>
internal static class FixedMath
{
    /// <summary>FT_MulFix: value times multiplier over 65536, rounded half away from zero.</summary>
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
    /// <remarks>
    /// FreeType's FT_MOVE_SIGN flips a sign for each negative operand; the result is negative where an odd number
    /// are, which is where their exclusive or is. Taken so, and the magnitudes by FT_ABS without a branch, nothing
    /// here is a call or branches on a sign.
    /// </remarks>
    public static long MulDiv(long value, long multiplier, long divisor)
    {
        unchecked
        {
            ulong unsignedC = Magnitude(divisor);
            ulong quotient = unsignedC > 0
                ? Divide((Magnitude(value) * Magnitude(multiplier)) + (unsignedC >> 1), unsignedC)
                : 0x7FFFFFFFUL;
            return WithSign((long)quotient, value ^ multiplier ^ divisor);
        }
    }

    /// <summary>FT_MulDiv_No_Round: value times multiplier over divisor, truncated.</summary>
    public static long MulDivNoRound(long value, long multiplier, long divisor)
    {
        unchecked
        {
            ulong unsignedC = Magnitude(divisor);
            ulong quotient = unsignedC > 0 ? Divide(Magnitude(value) * Magnitude(multiplier), unsignedC) : 0x7FFFFFFFUL;
            return WithSign((long)quotient, value ^ multiplier ^ divisor);
        }
    }

    /// <summary>FT_DivFix: value times 65536 over divisor, rounded; 0x7FFFFFFF signed where divisor is 0.</summary>
    public static long DivFix(long value, long divisor)
    {
        unchecked
        {
            ulong unsignedB = Magnitude(divisor);
            ulong quotient = unsignedB > 0
                ? Divide((Magnitude(value) << 16) + (unsignedB >> 1), unsignedB)
                : 0x7FFFFFFFUL;
            return WithSign((long)quotient, value ^ divisor);
        }
    }

    /// <summary>
    /// The quotient of two unsigned 64-bit values, by a 32-bit division where both fit in 32 bits, as the hinter's
    /// nearly always do: on many Intel processors a 64-bit division takes twice as long or more, and Clang compiles
    /// FreeType's divisions so.
    /// </summary>
    private static ulong Divide(ulong dividend, ulong divisor) =>
        ((dividend | divisor) >> 32) == 0 ? (uint)dividend / (uint)divisor : dividend / divisor;

    /// <summary>A value made positive as an unsigned one, the least long as 2^63, as FT_MOVE_SIGN does.</summary>
    private static ulong Magnitude(long value) => unchecked((ulong)Abs(value));

    /// <summary><paramref name="magnitude"/>, negated where <paramref name="sign"/> is negative.</summary>
    private static long WithSign(long magnitude, long sign)
    {
        long mask = sign >> 63;
        return unchecked((magnitude ^ mask) - mask);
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
    public static long Abs(long value)
    {
        long sign = value >> 63;
        return unchecked((value ^ sign) - sign);
    }

    /// <inheritdoc cref="Abs(long)"/>
    public static int Abs(int value)
    {
        int sign = value >> 31;
        return unchecked((value ^ sign) - sign);
    }

    /// <summary>ft_corner_orientation: the sign of the cross product of the in and out vectors.</summary>
    public static int CornerOrientation(long inX, long inY, long outX, long outY)
    {
        long delta = unchecked((inX * outY) - (inY * outX));
        return (delta > 0 ? 1 : 0) - (delta < 0 ? 1 : 0);
    }
}

/// <summary>
/// A divisor that stays the same for many divisions of values under 2^26, each done by a multiply and a shift
/// (Granlund and Montgomery's method): with l the bits of the divisor, rounded up, the multiplier 2^(26 + l) over
/// the divisor, rounded up, gives the truncated quotient of any such value exactly, and their product fits in 53
/// bits. A 32-bit division takes 26 cycles on many Intel processors; this takes four.
/// </summary>
internal readonly struct InvariantDivisor
{
    /// <summary>How many bits a dividend may have.</summary>
    public const int DividendBits = 26;

    private readonly ulong _multiplier;
    private readonly int _shift;

    public InvariantDivisor(uint divisor)
    {
        ArgumentOutOfRangeException.ThrowIfZero(divisor);
        int bits = 32 - BitOperations.LeadingZeroCount(divisor - 1);
        _shift = DividendBits + bits;
        _multiplier = ((1UL << _shift) + divisor - 1) / divisor;
    }

    /// <summary><paramref name="dividend"/>, which must be under 2^26, over the divisor, truncated.</summary>
    public uint Divide(uint dividend) => (uint)((dividend * _multiplier) >> _shift);
}
