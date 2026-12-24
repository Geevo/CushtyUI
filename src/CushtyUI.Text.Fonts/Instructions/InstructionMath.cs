using System.Numerics;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The fixed-point arithmetic the TrueType instructions are specified in: 26.6 distances, 2.14 unit vectors and
/// 16.16 scales, each a 32-bit value. Every product is taken in 64 bits, rounded half away from zero and cut back to
/// 32 bits, and every sum wraps as two's complement does, so a hostile program can overflow a value but never trap.
/// </summary>
internal static class InstructionMath
{
    /// <summary>A unit vector's length in 2.14: 1.0.</summary>
    public const int UnitVector = 0x4000;

    /// <summary><paramref name="value"/> times <paramref name="multiplier"/> over 65536, rounded.</summary>
    public static int MulFix(int value, int multiplier) => unchecked((int)FixedMath.MulFix(value, multiplier));

    /// <summary><paramref name="value"/> times 65536 over <paramref name="divisor"/>, rounded.</summary>
    public static int DivFix(int value, int divisor) => unchecked((int)FixedMath.DivFix(value, divisor));

    /// <summary><paramref name="value"/> times <paramref name="multiplier"/> over <paramref name="divisor"/>.</summary>
    public static int MulDiv(int value, int multiplier, int divisor) =>
        unchecked((int)FixedMath.MulDiv(value, multiplier, divisor));

    /// <summary>As <see cref="MulDiv"/>, truncated rather than rounded.</summary>
    public static int MulDivTruncated(int value, int multiplier, int divisor) =>
        unchecked((int)FixedMath.MulDivNoRound(value, multiplier, divisor));

    /// <summary>A 26.6 value times a 2.14 one, rounded: a distance along a unit vector's component.</summary>
    public static int MulFix14(int value, int component)
    {
        long product = (long)value * component;
        product += 0x2000 + (product >> 63);
        return unchecked((int)(product >> 14));
    }

    /// <summary>The dot product of a 26.6 vector and a 2.14 unit vector, rounded: a projection.</summary>
    public static int DotFix14(int x, int y, int vectorX, int vectorY)
    {
        long sum = ((long)x * vectorX) + ((long)y * vectorY);
        sum += 0x2000 + (sum >> 63);
        return unchecked((int)(sum >> 14));
    }

    /// <summary>A 26.6 value rounded to the nearest pixel, wrapping as the sum does.</summary>
    public static int PixelRound(int value) => unchecked(value + 32) & -64;

    /// <summary>A 26.6 value rounded down to a pixel.</summary>
    public static int PixelFloor(int value) => value & -64;

    /// <summary>A 26.6 value rounded up to a pixel, wrapping as the sum does.</summary>
    public static int PixelCeiling(int value) => unchecked(value + 63) & -64;

    /// <summary>
    /// The 2.14 unit vector along (<paramref name="x"/>, <paramref name="y"/>): Newton's iterations on the
    /// reciprocal of its length from a linear first guess, in 16.16, then cut to 2.14. A zero vector leaves
    /// <paramref name="unitX"/> and <paramref name="unitY"/> as they were.
    /// </summary>
    public static void Normalize(int x, int y, ref int unitX, ref int unitY)
    {
        if (x == 0 && y == 0)
        {
            return;
        }

        int signX = x < 0 ? -1 : 1;
        int signY = y < 0 ? -1 : 1;
        uint magnitudeX = unchecked((uint)(x < 0 ? -x : x));
        uint magnitudeY = unchecked((uint)(y < 0 ? -y : y));
        if (magnitudeX == 0)
        {
            unitX = 0;
            unitY = magnitudeY > 0 ? signY * 0x10000 / 4 : 0;
            return;
        }

        if (magnitudeY == 0)
        {
            unitX = signX * 0x10000 / 4;
            unitY = 0;
            return;
        }

        // Bring the estimated length to between 2/3 and 4/3 of 1.0 in 16.16.
        uint estimate = magnitudeX > magnitudeY ? magnitudeX + (magnitudeY >> 1) : magnitudeY + (magnitudeX >> 1);
        int shift = BitOperations.LeadingZeroCount(estimate);
        shift -= 15 + (estimate >= (0xAAAAAAAAU >> shift) ? 1 : 0);
        if (shift > 0)
        {
            magnitudeX <<= shift;
            magnitudeY <<= shift;
            estimate = magnitudeX > magnitudeY ? magnitudeX + (magnitudeY >> 1) : magnitudeY + (magnitudeX >> 1);
        }
        else
        {
            magnitudeX >>= -shift;
            magnitudeY >>= -shift;
            estimate >>= -shift;
        }

        unchecked
        {
            // The reciprocal of the length, less one, refined until it stops growing.
            int reciprocal = 0x10000 - (int)estimate;
            int scaledX = (int)magnitudeX;
            int scaledY = (int)magnitudeY;
            uint resultX;
            uint resultY;
            int step;
            do
            {
                resultX = (uint)(scaledX + ((scaledX * reciprocal) >> 16));
                resultY = (uint)(scaledY + ((scaledY * reciprocal) >> 16));
                step = -(int)((resultX * resultX) + (resultY * resultY)) / 0x200;
                step = step * ((0x10000 + reciprocal) >> 8) / 0x10000;
                reciprocal += step;
            }
            while (step > 0);

            unitX = (signX < 0 ? -(int)resultX : (int)resultX) / 4;
            unitY = (signY < 0 ? -(int)resultY : (int)resultY) / 4;
        }
    }
}
