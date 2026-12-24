using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>A table the directory names: where it is in the file and how long, both in bytes.</summary>
internal readonly record struct SfntTable(uint Tag, long Offset, long Length);

/// <summary>
/// An sfnt file's container and its table directory: a TrueType or OpenType file, or one face of a collection.
/// This one is laid out as FreeType's sfnt driver (FreeType License) is where the format leaves a choice of how, so
/// that a directory FreeType repairs is repaired here the same way: an entry past the end of the file is dropped,
/// an hmtx or vmtx that runs past it is cut to fit, the first of two entries with one tag wins, and a directory
/// with no head is refused.
/// </summary>
internal sealed class SfntDirectory
{
    private const int HeaderLength = 12;
    private const int EntryLength = 16;
    private const int CollectionHeaderLength = 12;

    // The smallest head (or bhed) table FreeType takes; the table is 54 bytes, some tools write 56.
    private const long SmallestHead = 0x36;

    // FreeType's estimate of the least a collection's face can take: one table entry and its offset.
    private const int SmallestCollectionFace = 28 + 4;

    private SfntDirectory(uint formatTag, SfntTable[] tables)
    {
        FormatTag = formatTag;
        Tables = tables;
    }

    /// <summary>The face's own format tag: 0x00010000 or 'true' for TrueType, 'OTTO' for CFF.</summary>
    public uint FormatTag { get; }

    /// <summary>The tables kept, in the directory's order.</summary>
    public SfntTable[] Tables { get; }

    /// <summary>The table with this tag and a length other than 0, as FreeType looks one up.</summary>
    public bool TryFind(uint tag, out SfntTable table)
    {
        foreach (SfntTable entry in Tables)
        {
            if (entry.Tag == tag && entry.Length != 0)
            {
                table = entry;
                return true;
            }
        }

        table = default;
        return false;
    }

    /// <summary>Whether the directory has a table with this tag and a length other than 0.</summary>
    public bool Has(uint tag) => TryFind(tag, out _);

    /// <summary>
    /// How far from <paramref name="offset"/> the next table starts, or the file's end where none does after it:
    /// how much room a short loca has to be read longer in.
    /// </summary>
    public long RoomAfter(long offset, long fileLength)
    {
        long distance = 0x7FFFFFFF;
        bool found = false;
        foreach (SfntTable entry in Tables)
        {
            long difference = entry.Offset - offset;
            if (difference > 0 && difference < distance)
            {
                distance = difference;
                found = true;
            }
        }

        return found ? distance : fileLength - offset;
    }

    /// <summary>
    /// The faces in a file: a collection's count, 1 for a single font, and where each face's directory starts.
    /// </summary>
    public static FontError ReadContainer(ReadOnlySpan<byte> file, out long[] faceOffsets)
    {
        faceOffsets = [];
        if (!BigEndian.Fits(file.Length, 0, 4))
        {
            return FontError.Truncated;
        }

        uint tag = BigEndian.UInt32(file, 0);
        if (tag == SfntTag.Woff)
        {
            return FontError.NotSupported;
        }

        bool known = tag is SfntTag.TrueType or SfntTag.Collection or SfntTag.OpenTypeCff or SfntTag.AppleTrueType
            or SfntTag.AppleType1 or SfntTag.AppleKeyboard or SfntTag.AppleLastResort or SfntTag.TrueTypeWindows31;
        if (!known)
        {
            return FontError.UnknownFileFormat;
        }

        if (tag != SfntTag.Collection)
        {
            faceOffsets = [0];
            return FontError.None;
        }

        if (!BigEndian.Fits(file.Length, 0, CollectionHeaderLength))
        {
            return FontError.Truncated;
        }

        int count = BigEndian.Int32(file, 8);
        if (count == 0)
        {
            return FontError.InvalidTable;
        }

        if ((ulong)(long)count > (ulong)(file.Length / SmallestCollectionFace))
        {
            return FontError.ArrayTooLarge;
        }

        if (!BigEndian.Fits(file.Length, CollectionHeaderLength, 4L * count))
        {
            return FontError.Truncated;
        }

        var offsets = new long[count];
        for (int i = 0; i < count; i++)
        {
            offsets[i] = BigEndian.UInt32(file, CollectionHeaderLength + (4 * i));
        }

        faceOffsets = offsets;
        return FontError.None;
    }

    /// <summary>
    /// The table directory at <paramref name="offset"/>, as FreeType's tt_face_load_font_dir reads it.
    /// </summary>
    public static FontError Read(ReadOnlySpan<byte> file, long offset, out SfntDirectory? directory)
    {
        directory = null;
        long size = file.Length;
        if (!BigEndian.Fits(size, offset, HeaderLength))
        {
            return FontError.Truncated;
        }

        int at = (int)offset;
        uint formatTag = BigEndian.UInt32(file, at);
        int tableCount = BigEndian.UInt16(file, at + 4);
        long entries = offset + HeaderLength;
        int valid;
        if (formatTag != SfntTag.OpenTypeCff)
        {
            FontError error = Check(file, entries, ref tableCount, out valid);
            if (error != FontError.None)
            {
                return error;
            }
        }
        else
        {
            valid = tableCount;
            if (valid == 0)
            {
                return FontError.UnknownFileFormat;
            }
        }

        if (!BigEndian.Fits(size, entries, (long)tableCount * EntryLength))
        {
            return FontError.Truncated;
        }

        var tables = new SfntTable[valid];
        int stored = 0;
        for (int i = 0; i < tableCount; i++)
        {
            int entry = (int)entries + (i * EntryLength);
            uint tag = BigEndian.UInt32(file, entry);
            long tableOffset = BigEndian.UInt32(file, entry + 8);
            long length = BigEndian.UInt32(file, entry + 12);
            if (tableOffset > size)
            {
                continue;
            }

            if (length > size - tableOffset)
            {
                if (tag is not (SfntTag.HorizontalMetrics or SfntTag.VerticalMetrics))
                {
                    continue;
                }

                // A metrics table cut to the file, to a whole number of 4-byte entries.
                length = (size - tableOffset) & ~3L;
            }

            if (Contains(tables.AsSpan(0, stored), tag) || stored == tables.Length)
            {
                continue;
            }

            tables[stored++] = new SfntTable(tag, tableOffset, length);
        }

        if (stored == 0)
        {
            return FontError.UnknownFileFormat;
        }

        directory = new SfntDirectory(formatTag, stored == tables.Length ? tables : tables[..stored]);
        return FontError.None;
    }

    private static bool Contains(ReadOnlySpan<SfntTable> tables, uint tag)
    {
        foreach (SfntTable table in tables)
        {
            if (table.Tag == tag)
            {
                return true;
            }
        }

        return false;
    }

    // FreeType's check_table_dir: counts the entries it will keep, cuts the count to the entries the file holds, and
    // refuses a directory with no head (or bhed), or one too short, unless it has both SING and META.
    private static FontError Check(ReadOnlySpan<byte> file, long entries, ref int tableCount, out int valid)
    {
        long size = file.Length;
        valid = 0;
        bool hasHead = false;
        bool hasSing = false;
        bool hasMeta = false;
        for (int i = 0; i < tableCount; i++)
        {
            long entry = entries + (i * (long)EntryLength);
            if (!BigEndian.Fits(size, entry, EntryLength))
            {
                tableCount = i;
                break;
            }

            uint tag = BigEndian.UInt32(file, (int)entry);
            long tableOffset = BigEndian.UInt32(file, (int)entry + 8);
            long length = BigEndian.UInt32(file, (int)entry + 12);
            if (tableOffset > size)
            {
                continue;
            }

            if (length > size - tableOffset && tag is not (SfntTag.HorizontalMetrics or SfntTag.VerticalMetrics))
            {
                continue;
            }

            valid++;
            if (tag is SfntTag.Head or SfntTag.AppleBitmapHead)
            {
                hasHead = true;
                if (length < SmallestHead)
                {
                    return FontError.MissingTable;
                }
            }
            else if (tag == SfntTag.Sing)
            {
                hasSing = true;
            }
            else if (tag == SfntTag.Meta)
            {
                hasMeta = true;
            }
        }

        if (valid == 0)
        {
            return FontError.UnknownFileFormat;
        }

        if (hasHead || (hasSing && hasMeta))
        {
            return FontError.None;
        }

        return FontError.MissingTable;
    }
}
