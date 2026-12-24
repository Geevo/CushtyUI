// The auto-hinter's fixed-point arithmetic against FreeType 2.14.3's src/base/ftcalc.c, as its 64-bit build
// computes it (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

public partial class AutoHinterTests
{
    /// <summary>Values the divisions are tried with: signs, the ends of the ranges and what is past 32 bits.</summary>
    private static readonly long[] Operands =
    [
        0, 1, -1, 2, -2, 63, 64, -64, 1000, -1000, 0x7FFF, -0x8000, 0x8000, 65535, 65536, -65536,
        0x12345, 0x7FFFFFFF, -0x7FFFFFFF, 0x80000000, -0x80000000, 0xFFFFFFFF, 0x100000000, -0x100000000,
        0x123456789A, long.MaxValue, long.MinValue, long.MinValue + 1,
    ];

    [Test]
    public async Task DivisionsGiveWhatFreeTypesGive()
    {
        int compared = 0;
        foreach (long first in Operands)
        {
            foreach (long second in Operands)
            {
                await Assert.That(FixedMath.DivFix(first, second)).IsEqualTo(FreeTypeDivFix(first, second));
                foreach (long third in Operands)
                {
                    long rounded = FreeTypeMulDiv(first, second, third, round: true);
                    await Assert.That(FixedMath.MulDiv(first, second, third)).IsEqualTo(rounded);
                    long noRound = FreeTypeMulDiv(first, second, third, round: false);
                    await Assert.That(FixedMath.MulDivNoRound(first, second, third)).IsEqualTo(noRound);
                    compared++;
                }
            }
        }

        await Assert.That(compared).IsEqualTo(Operands.Length * Operands.Length * Operands.Length);
    }

    [Test]
    public async Task AnInvariantDivisorDividesAsDivisionDoes()
    {
        const uint Limit = 1u << InvariantDivisor.DividendBits;
        var random = new Random(12345);
        var divisors = new List<uint> { 1, 2, 3, 7, 10, 640, 1000, 0xFFFF, 0x10001, Limit - 1, Limit, Limit + 1 };
        for (int bit = 2; bit < 32; bit++)
        {
            divisors.Add((1u << bit) - 1);
            divisors.Add(1u << bit);
            divisors.Add((1u << bit) + 1);
        }

        divisors.Add(int.MaxValue);
        for (int i = 0; i < 200; i++)
        {
            divisors.Add((uint)random.Next(1, int.MaxValue));
        }

        foreach (uint divisor in divisors)
        {
            var invariant = new InvariantDivisor(divisor);
            var dividends = new List<uint> { 0, 1, Limit - 1, Limit - 2 };
            for (uint multiple = 1; multiple <= 4 && (ulong)divisor * multiple < Limit; multiple++)
            {
                dividends.Add((divisor * multiple) - 1);
                dividends.Add(divisor * multiple);
                dividends.Add((divisor * multiple) + 1);
            }

            for (int i = 0; i < 200; i++)
            {
                dividends.Add((uint)random.Next(0, (int)Limit));
            }

            foreach (uint dividend in dividends)
            {
                await Assert.That(invariant.Divide(dividend)).IsEqualTo(dividend / divisor);
            }
        }
    }

    /// <summary>FT_DivFix with FT_MOVE_SIGN, as ftcalc.c has it.</summary>
    private static long FreeTypeDivFix(long dividend, long divisor)
    {
        int sign = 1;
        ulong unsignedA = MoveSign(dividend, ref sign);
        ulong unsignedB = MoveSign(divisor, ref sign);
        ulong quotient = unsignedB > 0 ? unchecked((unsignedA << 16) + (unsignedB >> 1)) / unsignedB : 0x7FFFFFFFUL;
        return sign < 0 ? unchecked(-(long)quotient) : unchecked((long)quotient);
    }

    /// <summary>FT_MulDiv, or FT_MulDiv_No_Round, with FT_MOVE_SIGN, as ftcalc.c has them.</summary>
    private static long FreeTypeMulDiv(long first, long second, long divisor, bool round)
    {
        int sign = 1;
        ulong unsignedA = MoveSign(first, ref sign);
        ulong unsignedB = MoveSign(second, ref sign);
        ulong unsignedC = MoveSign(divisor, ref sign);
        ulong product = unchecked(unsignedA * unsignedB);
        ulong rounding = round ? unsignedC >> 1 : 0;
        ulong quotient = unsignedC > 0 ? unchecked(product + rounding) / unsignedC : 0x7FFFFFFFUL;
        return sign < 0 ? unchecked(-(long)quotient) : unchecked((long)quotient);
    }

    private static ulong MoveSign(long value, ref int sign)
    {
        if (value < 0)
        {
            sign = -sign;
            return unchecked(0UL - (ulong)value);
        }

        return (ulong)value;
    }
}
