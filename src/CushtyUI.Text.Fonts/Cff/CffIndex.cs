// Follows FreeType 2.14.3's src/cff/cffload.c, the 64-bit build (FreeType License; David Turner, Robert Wilhelm
// and Werner Lemberg).

using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// A CFF INDEX as FreeType's cff_index_init reads one: a count, an offset size of 1 to 4 bytes, the offsets and
/// then the data, read from the file as FreeType reads it through its stream, so the bounds are the file's, not
/// the table's. CFF2's count is 32 bits, CFF's 16.
/// </summary>
internal struct CffIndex
{
    public long Start;
    public int HeaderSize;
    public uint Count;
    public int OffsetSize;
    public long DataOffset;
    public long DataSize;

    /// <summary>
    /// cff_index_init at the stream's position, which it leaves past the INDEX; <paramref name="load"/> says the
    /// data is needed whole, as FreeType extracts it, rather than skipped.
    /// </summary>
    public static FontError Read(ref SfntStream stream, bool load, bool cff2, out CffIndex index)
    {
        index = default;
        index.Start = stream.Position;
        uint count;
        if (cff2)
        {
            if (!stream.ReadUInt32(out count))
            {
                return FontError.Truncated;
            }

            index.HeaderSize = 5;
        }
        else
        {
            if (!stream.ReadUInt16(out ushort shortCount))
            {
                return FontError.Truncated;
            }

            count = shortCount;
            index.HeaderSize = 3;
        }

        if (count == 0)
        {
            return FontError.None;
        }

        if (!stream.ReadByte(out byte offsetSize))
        {
            return FontError.Truncated;
        }

        if (offsetSize is < 1 or > 4)
        {
            return FontError.InvalidTable;
        }

        index.Count = count;
        index.OffsetSize = offsetSize;

        // FreeType adds the 1 in an unsigned int, which wraps for the largest count.
        ulong size = (ulong)unchecked(count + 1) * offsetSize;
        index.DataOffset = index.Start + index.HeaderSize + (long)size;
        if (!stream.Skip(unchecked((long)(size - offsetSize))))
        {
            return FontError.Truncated;
        }

        if (!ReadOffset(ref stream, offsetSize, out uint last))
        {
            return FontError.Truncated;
        }

        if (last == 0)
        {
            return FontError.InvalidTable;
        }

        index.DataSize = last - 1L;
        bool read = load ? stream.EnterFrame(index.DataSize, out _) : stream.Skip(index.DataSize);
        return read ? FontError.None : FontError.Truncated;
    }

    // cff_index_read_offset: an offset of the INDEX's size, which needs all its bytes in the file.
    private static bool ReadOffset(ref SfntStream stream, int offsetSize, out uint offset)
    {
        offset = 0;
        if (!stream.EnterFrame(offsetSize, out SfntFrame frame))
        {
            return false;
        }

        for (int i = 0; i < offsetSize; i++)
        {
            offset = (offset << 8) | frame.NextByte();
        }

        return true;
    }

    /// <summary>
    /// cff_index_access_element: where element <paramref name="element"/>'s bytes are in the file and how many.
    /// FreeType skips offsets of 0 to the next one that isn't, and cuts an element that runs past the file's end
    /// at the end; an element that is empty or whose offsets go backwards is empty.
    /// </summary>
    public readonly FontError Element(ReadOnlySpan<byte> file, uint element, out long at, out long length)
    {
        at = 0;
        length = 0;
        if (element >= Count)
        {
            return FontError.InvalidArgument;
        }

        var stream = new SfntStream(file, 0);
        if (!stream.Seek(Start + HeaderSize + (element * OffsetSize)))
        {
            return FontError.Truncated;
        }

        if (!ReadOffset(ref stream, OffsetSize, out uint first))
        {
            return FontError.Truncated;
        }

        ulong next = 0;
        bool readFailed = false;
        if (first != 0)
        {
            // FreeType keeps only the last read's error.
            do
            {
                element++;
                readFailed = !ReadOffset(ref stream, OffsetSize, out uint offset);
                next = offset;
            }
            while (next == 0 && element < Count);
        }

        ulong fileSize = (ulong)file.Length;
        if (next > fileSize + 1 || (ulong)DataOffset > fileSize - next + 1)
        {
            next = fileSize - (ulong)DataOffset + 1;
        }

        if (first != 0 && next > first)
        {
            at = DataOffset + first - 1;
            length = (long)(next - first);
        }

        return readFailed ? FontError.Truncated : FontError.None;
    }

    /// <summary>
    /// cff_index_get_pointers: where each element starts in the file and, last, where the data ends, the offsets
    /// clamped as FreeType clamps them so none goes back or past the data; element i is from entry i to i + 1.
    /// </summary>
    public readonly FontError Pointers(ReadOnlySpan<byte> file, out long[] starts)
    {
        starts = [];
        if (Count == 0)
        {
            return FontError.None;
        }

        if (!OffsetsFit(file.Length))
        {
            return FontError.Truncated;
        }

        starts = new long[Count + 1L];
        int at = (int)(Start + HeaderSize);
        ulong current = 0;
        starts[0] = DataOffset;
        for (uint entry = 1; entry <= Count; entry++)
        {
            at += OffsetSize;
            ulong next = unchecked(OffsetAt(file, at) - 1UL);
            if (next < current)
            {
                next = current;
            }
            else if (next > (ulong)DataSize)
            {
                next = (ulong)DataSize;
            }

            starts[entry] = DataOffset + (long)next;
            current = next;
        }

        return FontError.None;
    }

    /// <summary>Whether the offsets are all in the file, as cff_index_load_offsets needs them to be.</summary>
    public readonly bool OffsetsFit(long fileLength)
    {
        long size = ((long)Count + 1) * OffsetSize;
        return Count == 0 || SfntStream.FrameFits(fileLength, Start + HeaderSize, size);
    }

    private readonly uint OffsetAt(ReadOnlySpan<byte> file, int at)
    {
        uint offset = 0;
        for (int i = 0; i < OffsetSize; i++)
        {
            offset = (offset << 8) | file[at + i];
        }

        return offset;
    }
}
