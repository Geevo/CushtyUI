using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Text.Fonts;

/// <summary>The least and the greatest of an outline's coordinates along an axis, for the box round it.</summary>
internal static class CoordinateRange
{
    /// <summary>The least and the greatest of <paramref name="values"/>; both 0 for none.</summary>
    /// <remarks>
    /// Two values at a time in a vector: one by one, the JIT compares with branches, which an outline's ups and
    /// downs mispredict. For NotoSans-Regular's 125,881 points the box took 0.26 ms one by one and takes 0.12 ms. The
    /// values are read as a span of vectors, which leaves no slice to check in the loop, and two pairs of vectors
    /// are kept, so the comparisons of one pair don't wait on the other's. NativeAOT's default x64 target is SSE2,
    /// where a 64-bit Min or Max is seven instructions; on a processor with SSE4.2, which NativeAOT checks for at
    /// run time, it is a compare and a blend: 10.0 to 3.9 million instructions a pass of NotoSans-Regular's glyphs.
    /// </remarks>
    public static void Of(ReadOnlySpan<long> values, out long min, out long max)
    {
        if (Sse42.IsSupported)
        {
            Of<CompareAndBlend>(values, out min, out max);
        }
        else
        {
            Of<PortableMinMax>(values, out min, out max);
        }
    }

    private static void Of<TMinMax>(ReadOnlySpan<long> values, out long min, out long max)
        where TMinMax : struct, IVectorMinMax
    {
        if (values.IsEmpty)
        {
            min = 0;
            max = 0;
            return;
        }

        long least = values[0];
        long greatest = values[0];
        ReadOnlySpan<Vector128<long>> pairs = MemoryMarshal.Cast<long, Vector128<long>>(values);
        if (Vector128.IsHardwareAccelerated && pairs.Length >= 2)
        {
            Vector128<long> leastEven = pairs[0];
            Vector128<long> greatestEven = leastEven;
            Vector128<long> leastOdd = pairs[1];
            Vector128<long> greatestOdd = leastOdd;
            int pair = 2;
            for (; pair < pairs.Length - 1; pair += 2)
            {
                Vector128<long> even = pairs[pair];
                Vector128<long> odd = pairs[pair + 1];
                leastEven = TMinMax.Min(leastEven, even);
                greatestEven = TMinMax.Max(greatestEven, even);
                leastOdd = TMinMax.Min(leastOdd, odd);
                greatestOdd = TMinMax.Max(greatestOdd, odd);
            }

            if (pair < pairs.Length)
            {
                leastEven = TMinMax.Min(leastEven, pairs[pair]);
                greatestEven = TMinMax.Max(greatestEven, pairs[pair]);
            }

            Vector128<long> leastLanes = TMinMax.Min(leastEven, leastOdd);
            Vector128<long> greatestLanes = TMinMax.Max(greatestEven, greatestOdd);
            least = Math.Min(leastLanes[0], leastLanes[1]);
            greatest = Math.Max(greatestLanes[0], greatestLanes[1]);
            values = values[(pairs.Length * Vector128<long>.Count)..];
        }

        foreach (long value in values)
        {
            least = Math.Min(least, value);
            greatest = Math.Max(greatest, value);
        }

        min = least;
        max = greatest;
    }

    /// <summary>A lane by lane Min and Max of 64-bit vectors, for Of to be compiled with each kind.</summary>
    private interface IVectorMinMax
    {
        static abstract Vector128<long> Min(Vector128<long> first, Vector128<long> second);

        static abstract Vector128<long> Max(Vector128<long> first, Vector128<long> second);
    }

    /// <summary>Vector128's Min and Max, which SSE2 does in seven instructions.</summary>
    private struct PortableMinMax : IVectorMinMax
    {
        public static Vector128<long> Min(Vector128<long> first, Vector128<long> second) =>
            Vector128.Min(first, second);

        public static Vector128<long> Max(Vector128<long> first, Vector128<long> second) =>
            Vector128.Max(first, second);
    }

    /// <summary>SSE4.2's 64-bit compare and SSE4.1's blend, two instructions.</summary>
    private struct CompareAndBlend : IVectorMinMax
    {
        public static Vector128<long> Min(Vector128<long> first, Vector128<long> second) =>
            Sse41.BlendVariable(first, second, Sse42.CompareGreaterThan(first, second));

        public static Vector128<long> Max(Vector128<long> first, Vector128<long> second) =>
            Sse41.BlendVariable(first, second, Sse42.CompareGreaterThan(second, first));
    }
}
