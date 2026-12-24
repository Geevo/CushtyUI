using System.Buffers;

namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// A decoder's working buffers. A small one comes from the shared pool, as it will be wanted again soon; one the
/// size of a large image does not: the pool would keep it, and the memory with it, long after the picture is shown.
/// </summary>
internal static class Scratch
{
    // From this many elements a buffer is an image's size rather than a row's or a table's.
    private const int LargeLength = 1 << 20;

    public static T[] Rent<T>(int length)
    {
        return length >= LargeLength ? GC.AllocateUninitializedArray<T>(length) : ArrayPool<T>.Shared.Rent(length);
    }

    public static void Return<T>(T[] array)
    {
        if (array.Length < LargeLength)
        {
            ArrayPool<T>.Shared.Return(array);
        }
    }
}
