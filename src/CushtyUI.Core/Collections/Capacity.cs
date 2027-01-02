using System.Numerics;
using System.Runtime;

namespace CushtyUI.Collections;

/// <summary>
/// How far a buffer that grew for a busy moment gives memory back once things are quiet: what an array of
/// <c>length</c> holding <c>used</c> items should shrink to, or its length when it should stay as it is.
/// </summary>
internal static class Capacity
{
    /// <summary>What the process allocates between rests before one is worth a collection: 1 MB.</summary>
    internal const long WorthCollecting = 1 << 20;

    private static long s_allocatedAtCollection;
    private static long s_letGo;

    /// <summary>How many times <see cref="GiveBack"/> collected (tests).</summary>
    internal static int RestCollections;

    /// <summary>
    /// Counts memory the framework let go of towards the next rest's collection. Letting go allocates nothing, so
    /// without this a page of pictures left for an empty one would keep them: nothing else asks for a collection.
    /// </summary>
    public static void CountLetGo(long bytes) => Interlocked.Add(ref s_letGo, bytes);

    /// <summary>
    /// After the trims of a rest: collects the arrays they let go and hands the memory back to the system. An app
    /// that allocates nothing a frame runs no collection of its own, so what a big page grew stayed committed for the
    /// rest of the session however small the page shown after (a page of 3,000 elements and back: 42 MB). Once
    /// a rest, and only when the process has allocated or let go <see cref="WorthCollecting"/> since the last: a few
    /// milliseconds, with nothing to do.
    /// </summary>
    public static void GiveBack()
    {
        long allocated = GC.GetTotalAllocatedBytes(precise: false);
        long since = allocated - Interlocked.Read(ref s_allocatedAtCollection);
        if (since + Interlocked.Read(ref s_letGo) < WorthCollecting)
        {
            return;
        }

        Interlocked.Exchange(ref s_letGo, 0);
        Interlocked.Exchange(ref s_allocatedAtCollection, allocated);
        Interlocked.Increment(ref RestCollections);
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        // Aggressive also decommits what the collector would keep for the next allocations: a forced collection
        // emptied the heap but kept 23 MB of the 42.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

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
    /// What an array of <paramref name="length"/> should grow to when <paramref name="expected"/> items are coming. A
    /// page far larger than the last gets its own size and an eighth more, in one step: doubled until it fits, it
    /// leaves each array outgrown in memory until a collection, and half the last one unused. A page that grows little
    /// by little doubles it, so it isn't copied at every step.
    /// </summary>
    public static int Grown(int length, int expected)
    {
        int doubled = length * 2;
        return expected > doubled ? expected + expected / 8 : doubled;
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
