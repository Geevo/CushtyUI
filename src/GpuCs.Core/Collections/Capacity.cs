using System.Numerics;

namespace GpuCs.Collections;

/// <summary>
/// How far a buffer that grew for a busy moment gives memory back once things are quiet: what an array of
/// <c>length</c> holding <c>used</c> items should shrink to, or its length when it should stay as it is.
/// </summary>
internal static class Capacity
{
    /// <summary>
    /// Twice the power of two that holds <paramref name="used"/>, at least <paramref name="minimum"/>, when the array
    /// is at least twice that; otherwise <paramref name="length"/>. So an array shrinks only when it holds four times
    /// what it uses, and keeps room for the use to double before it grows again.
    /// </summary>
    public static int Trimmed(int length, int used, int minimum)
    {
        int holds = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, used));
        int wanted = Math.Max(minimum, holds * 2);
        return length >= wanted * 2 ? wanted : length;
    }

    /// <summary>
    /// Shrinks <paramref name="table"/> by the same rule as <see cref="Trimmed"/>: only where it holds four times what
    /// it has, never below <paramref name="minimum"/>, so a table at its starting size isn't remade.
    /// </summary>
    public static void TrimExcess<TKey, TValue>(Dictionary<TKey, TValue> table, int minimum)
        where TKey : notnull
    {
        int size = table.EnsureCapacity(0);
        int wanted = Trimmed(size, table.Count, minimum);
        if (wanted < size)
        {
            table.TrimExcess(wanted);
        }
    }
}
