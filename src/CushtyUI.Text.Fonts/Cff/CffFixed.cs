// Follows FreeType 2.14.3's src/psaux/psfixed.h and the 32-bit arithmetic of src/base/ftcalc.c that the Adobe
// engine uses (FreeType License; Adobe Systems Incorporated, David Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// The Adobe engine's 16.16 numbers, which are 32 bits and wrap: CF2_Fixed and its macros, and FreeType's
/// FT_MulFix, FT_DivFix and FT_MulDiv as the engine reads their results, cut to 32 bits.
/// </summary>
internal static class CffFixed
{
    public const int One = 0x10000;
    public const int Maximum = 0x7FFFFFFF;

    /// <summary>cf2_intToFixed.</summary>
    public static int FromInt(long value)
    {
        return (int)((uint)value << 16);
    }

    /// <summary>cf2_fixedToInt: rounded to a whole number, as a short.</summary>
    public static short ToInt(int value)
    {
        return (short)(((uint)value + 0x8000U) >> 16);
    }

    /// <summary>cf2_fixedRound.</summary>
    public static int Round(int value)
    {
        return (int)(((uint)value + 0x8000U) & 0xFFFF0000U);
    }

    /// <summary>cf2_fixedFloor.</summary>
    public static int Floor(int value)
    {
        return (int)((uint)value & 0xFFFF0000U);
    }

    /// <summary>cf2_fixedFraction.</summary>
    public static int Fraction(int value)
    {
        return value - Floor(value);
    }

    /// <summary>cf2_fixedAbs, whose negation wraps.</summary>
    public static int Abs(int value)
    {
        return value < 0 ? (int)(0U - (uint)value) : value;
    }

    /// <summary>FT_MulFix on 32-bit operands, rounded half away from zero, cut to 32 bits.</summary>
    public static int MulFix(int value, int multiplier)
    {
        long product = (long)value * multiplier;
        return (int)((product + 0x8000 + (product >> 63)) >> 16);
    }

    /// <summary>FT_DivFix, cut to 32 bits.</summary>
    public static int DivFix(int value, int divisor)
    {
        return (int)FixedMath.DivFix(value, divisor);
    }

    /// <summary>FT_MulDiv, cut to 32 bits.</summary>
    public static int MulDiv(int value, int multiplier, int divisor)
    {
        return (int)FixedMath.MulDiv(value, multiplier, divisor);
    }

    /// <summary>FT_SqrtFixed with 64-bit arithmetic: the square root of a 16.16 number, rounded up.</summary>
    public static int SquareRoot(uint value)
    {
        if (value == 0)
        {
            return 0;
        }

        ulong remainder = ((ulong)value << 16) - 1;
        uint root = 1U << ((17 + FixedMath.Msb(value)) >> 1);
        uint previous;
        do
        {
            previous = root;
            root = (previous + (uint)(remainder / previous) + 1) >> 1;
        }
        while (root != previous);

        return (int)root;
    }
}
