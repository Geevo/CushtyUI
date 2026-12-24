using System.Runtime.CompilerServices;
namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// Reads of a font file that give 0 for any byte past its end, for the tables whose own checks FreeType leaves to
/// the reader: a cmap subtable once validated, or a glyph's metrics. A position is a whole-file offset.
/// </summary>
internal static class SfntRead
{
    public static byte Byte(ReadOnlySpan<byte> file, long at)
    {
        return BigEndian.Fits(file.Length, at, 1) ? file[(int)at] : (byte)0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort UInt16(ReadOnlySpan<byte> file, long at)
    {
        return BigEndian.Fits(file.Length, at, 2) ? BigEndian.UInt16(file, (int)at) : (ushort)0;
    }

    public static short Int16(ReadOnlySpan<byte> file, long at) => unchecked((short)UInt16(file, at));

    public static uint UInt24(ReadOnlySpan<byte> file, long at)
    {
        return BigEndian.Fits(file.Length, at, 3) ? BigEndian.UInt24(file, (int)at) : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint UInt32(ReadOnlySpan<byte> file, long at)
    {
        return BigEndian.Fits(file.Length, at, 4) ? BigEndian.UInt32(file, (int)at) : 0;
    }
}

/// <summary>
/// The head table (or an Apple bitmap font's bhed), the fields of it a face uses. Read as FreeType reads it: a
/// 54-byte frame from where the directory says the table starts, which need only lie within the file.
/// </summary>
internal readonly record struct HeadTable(
    ushort UnitsPerEm, short XMin, short YMin, short XMax, short YMax, ushort MacStyle, short IndexToLocFormat)
{
    private const int Length = 54;

    public static FontError Read(ReadOnlySpan<byte> file, SfntDirectory directory, uint tag, out HeadTable head)
    {
        head = default;
        if (!directory.TryFind(tag, out SfntTable table))
        {
            return FontError.MissingTable;
        }

        if (!BigEndian.Fits(file.Length, table.Offset, Length))
        {
            return FontError.Truncated;
        }

        int at = (int)table.Offset;
        head = new HeadTable(
            BigEndian.UInt16(file, at + 18),
            BigEndian.Int16(file, at + 36),
            BigEndian.Int16(file, at + 38),
            BigEndian.Int16(file, at + 40),
            BigEndian.Int16(file, at + 42),
            BigEndian.UInt16(file, at + 44),
            BigEndian.Int16(file, at + 50));
        return FontError.None;
    }
}

/// <summary>The hhea or vhea table: the line's metrics and how many glyphs have an advance of their own.</summary>
internal readonly record struct MetricsHeader(
    short Ascender, short Descender, short LineGap, ushort AdvanceMaximum, ushort MetricCount)
{
    private const int Length = 36;

    public static FontError Read(ReadOnlySpan<byte> file, SfntDirectory directory, uint tag, out MetricsHeader header)
    {
        header = default;
        if (!directory.TryFind(tag, out SfntTable table))
        {
            return FontError.MissingTable;
        }

        if (!BigEndian.Fits(file.Length, table.Offset, Length))
        {
            return FontError.Truncated;
        }

        int at = (int)table.Offset;
        header = new MetricsHeader(
            BigEndian.Int16(file, at + 4),
            BigEndian.Int16(file, at + 6),
            BigEndian.Int16(file, at + 8),
            BigEndian.UInt16(file, at + 10),
            BigEndian.UInt16(file, at + 34));
        return FontError.None;
    }
}

/// <summary>
/// The OS/2 table's fields a face uses. A version of 0xFFFF stands for no table, as in FreeType, which reads a
/// table that ends before its version's fields as none.
/// </summary>
internal readonly record struct Os2Table(
    ushort Version,
    short AvgCharWidth,
    ushort WeightClass,
    ushort WidthClass,
    short StrikeoutSize,
    short StrikeoutPosition,
    ushort Selection,
    ushort FirstCharacter,
    ushort LastCharacter,
    short TypoAscender,
    short TypoDescender,
    short TypoLineGap,
    ushort WinAscent,
    ushort WinDescent)
{
    public const ushort Missing = 0xFFFF;

    // fsSelection's bits.
    public const ushort ItalicBit = 1;
    public const ushort BoldBit = 32;
    public const ushort UseTypoMetricsBit = 128;
    public const ushort WeightWidthSlopeBit = 256;
    public const ushort ObliqueBit = 512;

    private const int Length = 78;

    public static FontError Read(ReadOnlySpan<byte> file, SfntDirectory directory, out Os2Table os2)
    {
        os2 = default;
        if (!directory.TryFind(SfntTag.Os2, out SfntTable table))
        {
            return FontError.MissingTable;
        }

        if (!BigEndian.Fits(file.Length, table.Offset, Length))
        {
            return FontError.Truncated;
        }

        int at = (int)table.Offset;
        os2 = new Os2Table(
            BigEndian.UInt16(file, at),
            BigEndian.Int16(file, at + 2),
            BigEndian.UInt16(file, at + 4),
            BigEndian.UInt16(file, at + 6),
            BigEndian.Int16(file, at + 26),
            BigEndian.Int16(file, at + 28),
            BigEndian.UInt16(file, at + 62),
            BigEndian.UInt16(file, at + 64),
            BigEndian.UInt16(file, at + 66),
            BigEndian.Int16(file, at + 68),
            BigEndian.Int16(file, at + 70),
            BigEndian.Int16(file, at + 72),
            BigEndian.UInt16(file, at + 74),
            BigEndian.UInt16(file, at + 76));

        // The fields of later versions, read as frames one after another as FreeType does.
        long needed = Length;
        if (os2.Version >= 1)
        {
            needed += 8;
        }

        if (os2.Version >= 2)
        {
            needed += 10;
        }

        if (os2.Version >= 5)
        {
            needed += 4;
        }

        return BigEndian.Fits(file.Length, table.Offset, needed) ? FontError.None : FontError.Truncated;
    }

    /// <summary>The length HarfBuzz needs of a table of this version before it reads it at all.</summary>
    public static long HarfBuzzLength(ushort version)
    {
        long needed = Length;
        if (version >= 1)
        {
            needed += 8;
        }

        if (version >= 2)
        {
            needed += 10;
        }

        if (version >= 5)
        {
            needed += 4;
        }

        return needed;
    }
}

/// <summary>The post table's header: the italic angle, the underline and whether the font is fixed pitch.</summary>
internal readonly record struct PostTable(
    uint Format, int ItalicAngle, short UnderlinePosition, short UnderlineThickness, uint FixedPitch)
{
    public const uint NoGlyphNames = 0x30000;

    private const int Length = 32;

    public static FontError Read(ReadOnlySpan<byte> file, SfntDirectory directory, out PostTable post)
    {
        post = default;
        if (!directory.TryFind(SfntTag.Post, out SfntTable table))
        {
            return FontError.MissingTable;
        }

        if (!BigEndian.Fits(file.Length, table.Offset, Length))
        {
            return FontError.Truncated;
        }

        int at = (int)table.Offset;
        post = new PostTable(
            BigEndian.UInt32(file, at),
            BigEndian.Int32(file, at + 4),
            BigEndian.Int16(file, at + 8),
            BigEndian.Int16(file, at + 10),
            BigEndian.UInt32(file, at + 12));
        bool known = post.Format is 0x30000 or 0x25000 or 0x20000 or 0x10000;
        return known ? FontError.None : FontError.InvalidTable;
    }
}

/// <summary>
/// The hmtx (or vmtx) table: each glyph's advance and side bearing. A glyph past the table's last full entry takes
/// that entry's advance and a bearing of its own, as the format says; one past the table's end reads as 0, as in
/// FreeType's tt_face_get_metrics.
/// </summary>
internal readonly record struct MetricsTable(long Offset, long Length, int MetricCount)
{
    public void Get(ReadOnlySpan<byte> file, uint glyph, out short bearing, out ushort advance)
    {
        bearing = 0;
        advance = 0;
        long count = MetricCount;
        if (count == 0 || Length == 0)
        {
            return;
        }

        if (glyph < count)
        {
            long at = Offset + (4L * glyph);
            if (at + 4 > Offset + Length)
            {
                return;
            }

            advance = SfntRead.UInt16(file, at);
            bearing = SfntRead.Int16(file, at + 2);
            return;
        }

        long last = Offset + (4L * (count - 1));
        if (last + 2 > Offset + Length)
        {
            return;
        }

        advance = SfntRead.UInt16(file, last);
        long bearingAt = Offset + (4L * count) + (2L * (glyph - count));
        if (bearingAt + 2 > Offset + Length)
        {
            return;
        }

        bearing = SfntRead.Int16(file, bearingAt);
    }
}
