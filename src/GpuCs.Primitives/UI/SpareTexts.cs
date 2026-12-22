using System.Numerics;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// The text layouts removed elements gave back, for new texts to take: each gets the smallest that holds it, so a
/// date isn't handed one that held "Folder" and grown while a larger one sits unused. They are kept by how long a
/// text they hold, so finding one costs the same however many there are: a page of thousands of texts takes the
/// place of another with thousands of spares to look among.
/// </summary>
internal sealed class SpareTexts
{
    // Texts this short have a stack for each length held, longer ones for each doubling of it.
    private const int ExactSizes = 128;
    private const int Doublings = 24;
    private const int BitsAWord = 64;

    // How many of the newest of a doubling are looked at for one that fits closely.
    private const int Looked = 32;

    // The newest of each size; each layout knows the one under it.
    private readonly TextLayout?[] _newest = new TextLayout?[ExactSizes + Doublings];

    // A bit for each size with a spare in it.
    private readonly ulong[] _filled = new ulong[(ExactSizes + Doublings + BitsAWord - 1) / BitsAWord];

    public int Count { get; private set; }

    public void Add(TextLayout layout)
    {
        int size = SizeOf(layout.Capacity);
        layout.NextSpare = _newest[size];
        _newest[size] = layout;
        _filled[size / BitsAWord] |= 1UL << (size % BitsAWord);
        Count++;
    }

    /// <summary>The smallest that holds a text of <paramref name="length"/>, or null when none does.</summary>
    public TextLayout? TakeFitting(int length)
    {
        int size = SizeOf(length);
        if (size >= ExactSizes)
        {
            // One doubling holds some that fit and some that don't.
            if (TakeClosest(size, length) is { } closest)
            {
                return closest;
            }

            size++;
        }

        int filled = FirstFilled(size);
        return filled < 0 ? null : TakeNewest(filled);
    }

    /// <summary>One of the largest, for a text none of them holds to grow, or null when there are none.</summary>
    public TextLayout? TakeLargest()
    {
        for (int word = _filled.Length - 1; word >= 0; word--)
        {
            if (_filled[word] != 0)
            {
                return TakeNewest((word * BitsAWord) + BitOperations.Log2(_filled[word]));
            }
        }

        return null;
    }

    /// <summary>
    /// Lets go of all but <paramref name="kept"/>: the shortest, which cost the least to keep, and no more than
    /// <paramref name="ofEach"/> of a size, so that several sizes are left.
    /// </summary>
    public void Trim(int kept, int ofEach)
    {
        if (Count <= kept)
        {
            return;
        }

        Count = 0;
        for (int size = FirstFilled(0); size >= 0; size = FirstFilled(size + 1))
        {
            int keep = Math.Min(ofEach, kept - Count);
            if (keep == 0)
            {
                Empty(size);
                continue;
            }

            TextLayout last = _newest[size]!;
            Count++;
            for (int i = 1; i < keep && last.NextSpare is { } next; i++)
            {
                last = next;
                Count++;
            }

            last.NextSpare = null;
        }
    }

    private static int SizeOf(int length)
    {
        if (length < ExactSizes)
        {
            return length;
        }

        int doubling = BitOperations.Log2((uint)length) - BitOperations.Log2(ExactSizes);
        return ExactSizes + Math.Min(doubling, Doublings - 1);
    }

    // The first size at or above this one with a spare in it, or -1.
    private int FirstFilled(int size)
    {
        int word = size / BitsAWord;
        if (word >= _filled.Length)
        {
            return -1;
        }

        ulong filled = _filled[word] & (ulong.MaxValue << (size % BitsAWord));
        while (filled == 0)
        {
            if (++word == _filled.Length)
            {
                return -1;
            }

            filled = _filled[word];
        }

        return (word * BitsAWord) + BitOperations.TrailingZeroCount(filled);
    }

    private TextLayout TakeNewest(int size) => Take(size, above: null, _newest[size]!);

    private TextLayout? TakeClosest(int size, int length)
    {
        TextLayout? best = null, aboveBest = null, above = null;
        TextLayout? spare = _newest[size];
        for (int looked = 0; looked < Looked && spare != null; looked++)
        {
            if (spare.Capacity >= length && (best == null || spare.Capacity < best.Capacity))
            {
                best = spare;
                aboveBest = above;
            }

            above = spare;
            spare = spare.NextSpare;
        }

        return best == null ? null : Take(size, aboveBest, best);
    }

    private TextLayout Take(int size, TextLayout? above, TextLayout layout)
    {
        if (above != null)
        {
            above.NextSpare = layout.NextSpare;
        }
        else
        {
            _newest[size] = layout.NextSpare;
            if (layout.NextSpare == null)
            {
                Empty(size);
            }
        }

        layout.NextSpare = null;
        Count--;
        return layout;
    }

    private void Empty(int size)
    {
        _newest[size] = null;
        _filled[size / BitsAWord] &= ~(1UL << (size % BitsAWord));
    }
}
