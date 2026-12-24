using System.Numerics;

namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// The 16.16 fixed-point arithmetic a composite glyph's transform is applied with. FreeType's FT_MulFix and
/// FT_Hypot (FreeType License) to the bit, so that a scaled component's points are the ones FreeType gives: the
/// multiplication rounds half away from zero, and the length is the CORDIC pseudo-rotation FreeType computes.
/// Overflow wraps, as two's complement does in C, rather than throwing.
/// </summary>
internal static class FixedPoint
{
    // CORDIC: 22 pseudo-rotations, the gain they leave taken out by this factor in 0.32, after a vector has been
    // brought to 29 significant bits.
    private const int Iterations = 23;
    private const ulong Scale = 0xDBD95B16;
    private const int SafeBits = 29;

    /// <summary>a * b / 65536, rounded half away from zero (FT_MulFix).</summary>
    public static long Multiply(long left, long right)
    {
        long product = unchecked(left * right);
        return unchecked(product + 0x8000 + (product >> 63)) >> 16;
    }

    /// <summary>The length of (x, y), as FT_Hypot finds it.</summary>
    public static long Hypot(long x, long y)
    {
        if (x == 0)
        {
            return Math.Abs(y);
        }

        if (y == 0)
        {
            return Math.Abs(x);
        }

        int shift = Normalize(ref x, ref y);
        Polarize(ref x, ref y);
        long length = Downscale(x);
        if (shift > 0)
        {
            return (length + (1L << (shift - 1))) >> shift;
        }

        return (uint)length << -shift;
    }

    private static int Normalize(ref long x, ref long y)
    {
        uint magnitude = unchecked((uint)(Math.Abs(x) | Math.Abs(y)));
        int shift = 31 - BitOperations.LeadingZeroCount(magnitude);
        if (shift <= SafeBits)
        {
            shift = SafeBits - shift;
            x = unchecked((long)((ulong)x << shift));
            y = unchecked((long)((ulong)y << shift));
            return shift;
        }

        shift -= SafeBits;
        x >>= shift;
        y >>= shift;
        return -shift;
    }

    // Turns (x, y) onto the x axis, leaving its length (times the CORDIC gain) in x.
    private static void Polarize(ref long x, ref long y)
    {
        if (y > x)
        {
            if (y > -x)
            {
                (x, y) = (y, -x);
            }
            else
            {
                (x, y) = (-x, -y);
            }
        }
        else if (y < -x)
        {
            (x, y) = (-y, x);
        }

        long bit = 1;
        for (int i = 1; i < Iterations; i++)
        {
            long turned;
            if (y > 0)
            {
                turned = x + ((y + bit) >> i);
                y -= (x + bit) >> i;
            }
            else
            {
                turned = x - ((y + bit) >> i);
                y += (x + bit) >> i;
            }

            x = turned;
            bit <<= 1;
        }
    }

    private static long Downscale(long value)
    {
        bool negative = value < 0;
        ulong magnitude = (ulong)(negative ? -value : value);
        long scaled = (long)(unchecked((magnitude * Scale) + 0x40000000UL) >> 32);
        return negative ? -scaled : scaled;
    }
}
