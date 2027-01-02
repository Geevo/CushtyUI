using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Collections;

/// <summary>
/// Items that start on a cache line, for a large array copied to the GPU every frame. An array of .NET's own starts at
/// any multiple of 8 bytes, whichever the arrays made before it leave it. One that starts in the last few bytes of a
/// 4 KB page is slow to copy to the start of another: the processor tells recent writes from reads by their place in
/// the page, so each read seems to want what was just written and waits for it.
/// </summary>
internal sealed class AlignedBuffer<T> where T : unmanaged
{
    /// <summary>Bytes in a cache line; where a processor has longer ones, in half of one.</summary>
    public const int Alignment = 64;

    // Pinned, so that the first item stays on its line; the items start this many bytes in.
    private byte[] _bytes = [];
    private int _start;

    public AlignedBuffer(int length) => Make(length);

    public int Length { get; private set; }

    public ref T this[int index] => ref Items[index];

    private Span<T> Items => MemoryMarshal.Cast<byte, T>(_bytes.AsSpan(_start, Length * Unsafe.SizeOf<T>()));

    public Span<T> AsSpan(int start, int count) => Items.Slice(start, count);

    /// <summary>Makes room for <paramref name="length"/> items and keeps those there are.</summary>
    public void Resize(int length)
    {
        Span<T> kept = Items[..Math.Min(Length, length)];
        Make(length);
        kept.CopyTo(Items);
    }

    private void Make(int length)
    {
        _bytes = GC.AllocateArray<byte>(checked((length * Unsafe.SizeOf<T>()) + Alignment - 1), pinned: true);
        _start = (int)(-Marshal.UnsafeAddrOfPinnedArrayElement(_bytes, 0) & (Alignment - 1));
        Length = length;
    }
}
