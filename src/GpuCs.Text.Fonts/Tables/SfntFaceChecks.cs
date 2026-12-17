namespace GpuCs.Text.Fonts.Tables;

/// <summary>Which bitmap strike table a face's strikes come from, as FreeType's sbit_table_type says.</summary>
internal enum StrikeTable
{
    None,
    ColorBitmapLocations,
    BitmapLocations,
    StandardBitmapGraphics,
}

/// <summary>
/// The checks a face's flags come from, of tables this step reads no further: bitmap strikes, colour palettes and
/// layers, SVG glyphs, kerning and font variations. Each is laid out as FreeType's loader of that table
/// (ttsbit.c, ttcpal.c, ttcolr.c, ttsvg.c, ttkern.c and sfobjs.c, FreeType License) is where the format leaves a
/// choice of how, so that a table FreeType refuses gives the face the flags FreeType gives it: the same sizes,
/// counts and offsets are checked, in the same order.
/// </summary>
internal static class SfntFaceChecks
{
    private const int StrikeLength = 48;
    private const int StandardStrikeEntryLength = 4;
    private const int TableHeaderLength = 8;
    private const long SvgHeaderLength = 10;
    private const long SvgRecordLength = 12;
    private const long SvgSmallestList = 2 + SvgRecordLength;

    /// <summary>
    /// The strike table FreeType's tt_face_load_sbit settles on and how many of its strikes have a size, which is
    /// what makes a face's fixed sizes.
    /// </summary>
    public static StrikeTable CountStrikes(
        ReadOnlySpan<byte> file, SfntDirectory directory, out int sizes, out bool overlay)
    {
        sizes = 0;
        overlay = false;
        StrikeTable kind;
        if (directory.TryFind(SfntTag.ColorBitmapLocations, out SfntTable table))
        {
            kind = StrikeTable.ColorBitmapLocations;
        }
        else if (directory.TryFind(SfntTag.BitmapLocations, out table)
            || directory.TryFind(SfntTag.AppleBitmapLocations, out table))
        {
            kind = StrikeTable.BitmapLocations;
        }
        else if (directory.TryFind(SfntTag.StandardBitmapGraphics, out table))
        {
            kind = StrikeTable.StandardBitmapGraphics;
        }
        else
        {
            return StrikeTable.None;
        }

        if (table.Length < TableHeaderLength)
        {
            return StrikeTable.None;
        }

        long start = table.Offset;
        long count;
        if (kind == StrikeTable.StandardBitmapGraphics)
        {
            ushort version = SfntRead.UInt16(file, start);
            ushort flags = SfntRead.UInt16(file, start + 2);
            uint strikes = SfntRead.UInt32(file, start + 4);
            if (version < 1 || flags is not (1 or 3) || strikes >= 0x10000)
            {
                return StrikeTable.None;
            }

            overlay = flags == 3;
            count = Math.Min(strikes, (table.Length - TableHeaderLength) / StandardStrikeEntryLength);
        }
        else
        {
            uint version = SfntRead.UInt32(file, start);
            uint strikes = SfntRead.UInt32(file, start + 4);
            bool known = (version & 0xFFFF0000) == 0x00020000 || (version & 0xFFFF) == 0x0200
                || (version & 0xFFFF0000) == 0x00030000 || (version & 0xFFFF) == 0x0300;
            if (!known || strikes >= 0x10000)
            {
                return StrikeTable.None;
            }

            count = Math.Min(strikes, (table.Length - TableHeaderLength) / StrikeLength);
        }

        // The strikes' data: sbix holds its own; the others need CBDT, EBDT or bdat, any of them.
        long dataLength = table.Length;
        if (kind != StrikeTable.StandardBitmapGraphics)
        {
            bool found = directory.TryFind(SfntTag.ColorBitmapData, out SfntTable data)
                || directory.TryFind(SfntTag.BitmapData, out data)
                || directory.TryFind(SfntTag.AppleBitmapData, out data);
            dataLength = found ? data.Length : 0;
        }

        if (dataLength == 0)
        {
            return kind;
        }

        for (long i = 0; i < count; i++)
        {
            if (StrikeHasSize(file, kind, start, i, table.Length))
            {
                sizes++;
            }
        }

        return kind;
    }

    // tt_face_load_strike_metrics, as far as whether the strike's x and y sizes are both other than 0.
    private static bool StrikeHasSize(ReadOnlySpan<byte> file, StrikeTable kind, long start, long strike, long length)
    {
        if (kind != StrikeTable.StandardBitmapGraphics)
        {
            long at = start + TableHeaderLength + (strike * StrikeLength);
            return SfntRead.Byte(file, at + 44) != 0 && SfntRead.Byte(file, at + 45) != 0;
        }

        uint offset = SfntRead.UInt32(file, start + TableHeaderLength + (StandardStrikeEntryLength * strike));
        if (unchecked(offset + 4u) > length)
        {
            return false;
        }

        long position = start + offset;
        return BigEndian.Fits(file.Length, position, 4) && SfntRead.UInt16(file, position) != 0;
    }

    /// <summary>Whether FreeType's tt_face_load_cpal keeps the CPAL table, which COLR needs.</summary>
    public static bool HasPalettes(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.ColorPalettes, out SfntTable table) || table.Length < 12)
        {
            return false;
        }

        long at = table.Offset;
        long size = table.Length;
        ushort version = SfntRead.UInt16(file, at);
        long entries = SfntRead.UInt16(file, at + 2);
        long palettes = SfntRead.UInt16(file, at + 4);
        long colors = SfntRead.UInt16(file, at + 6);
        long colorsOffset = SfntRead.UInt32(file, at + 8);
        bool fits = version <= 1
            && 12 + (palettes * 2) <= size
            && colorsOffset < size
            && colors * 4 <= size - colorsOffset
            && entries <= colors;
        if (!fits)
        {
            return false;
        }

        if (version == 1)
        {
            long offsets = 12 + (palettes * 2);
            if (offsets + 12 > size)
            {
                return false;
            }

            long types = SfntRead.UInt32(file, at + offsets);
            long labels = SfntRead.UInt32(file, at + offsets + 4);
            long entryLabels = SfntRead.UInt32(file, at + offsets + 8);
            if (!ArrayFits(types, palettes * 2, size)
                || !ArrayFits(labels, palettes * 2, size)
                || !ArrayFits(entryLabels, entries * 2, size))
            {
                return false;
            }
        }

        // The first palette is set up at once, which needs one.
        if (palettes == 0)
        {
            return false;
        }

        long first = SfntRead.UInt16(file, at + 12);
        return first + entries <= colors;
    }

    // An optional array at an offset in the table: none, or one that ends within it.
    private static bool ArrayFits(long offset, long length, long size)
    {
        return offset == 0 || (offset < size && length <= size - offset);
    }

    /// <summary>
    /// Whether FreeType's tt_face_load_colr keeps the COLR table. Of a version 1 table in a variable font, the
    /// offsets of its variation data are checked, but not the data, which FreeType reads and this doesn't.
    /// </summary>
    public static bool HasColorLayers(ReadOnlySpan<byte> file, SfntDirectory directory, bool palettes, bool variable)
    {
        if (!palettes || !directory.TryFind(SfntTag.Color, out SfntTable table) || table.Length < 14)
        {
            return false;
        }

        long at = table.Offset;
        long size = table.Length;
        ushort version = SfntRead.UInt16(file, at);
        if (version > 1)
        {
            return false;
        }

        long baseGlyphs = SfntRead.UInt16(file, at + 2);
        long baseGlyphsOffset = SfntRead.UInt32(file, at + 4);
        long layersOffset = SfntRead.UInt32(file, at + 8);
        long layers = SfntRead.UInt16(file, at + 12);
        if (size <= baseGlyphsOffset || (size - baseGlyphsOffset) / 6 < baseGlyphs)
        {
            return false;
        }

        if (size <= layersOffset || (size - layersOffset) / 4 < layers)
        {
            return false;
        }

        if (version == 0)
        {
            return true;
        }

        if (size < 34)
        {
            return false;
        }

        long paintsOffset = SfntRead.UInt32(file, at + 14);
        if (size - 4 <= paintsOffset)
        {
            return false;
        }

        long paints = SfntRead.UInt32(file, at + paintsOffset);
        if ((size - paintsOffset - 4) / 6 < paints)
        {
            return false;
        }

        long layerListOffset = SfntRead.UInt32(file, at + 18);
        if (size <= layerListOffset)
        {
            return false;
        }

        if (layerListOffset != 0)
        {
            if (size - 4 <= layerListOffset)
            {
                return false;
            }

            long layerList = SfntRead.UInt32(file, at + layerListOffset);
            if ((size - layerListOffset) / 4 < layerList)
            {
                return false;
            }
        }

        long clipsOffset = SfntRead.UInt32(file, at + 22);
        if (size <= clipsOffset)
        {
            return false;
        }

        if (variable)
        {
            long mapOffset = SfntRead.UInt32(file, at + 26);
            long storeOffset = SfntRead.UInt32(file, at + 30);
            if (mapOffset >= size || size <= storeOffset)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether FreeType's tt_face_load_svg keeps the SVG table.</summary>
    public static bool HasSvg(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.Svg, out SfntTable table) || table.Length < SvgHeaderLength + SvgSmallestList)
        {
            return false;
        }

        long size = table.Length;
        long listOffset = SfntRead.UInt32(file, table.Offset + 2);
        if (listOffset < SvgHeaderLength || listOffset > size - SvgSmallestList)
        {
            return false;
        }

        long entries = SfntRead.UInt16(file, table.Offset + listOffset);
        return listOffset + 2 + (entries * SvgRecordLength) <= size;
    }

    /// <summary>Whether FreeType's tt_face_load_kern finds a horizontal format 0 subtable among the first 32.</summary>
    public static bool HasKerning(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.Kerning, out SfntTable table) || table.Length < 4)
        {
            return false;
        }

        long limit = table.Offset + table.Length;
        int tables = Math.Min((int)SfntRead.UInt16(file, table.Offset + 2), 32);
        long at = table.Offset + 4;
        for (int i = 0; i < tables; i++)
        {
            if (at + 6 > limit)
            {
                break;
            }

            long length = SfntRead.UInt16(file, at + 2);
            ushort coverage = SfntRead.UInt16(file, at + 4);
            if (length <= 6 + 8)
            {
                break;
            }

            long next = Math.Min(at + length, limit);
            bool horizontal = (coverage >> 8) == 0 && (coverage & 3) == 1 && at + 6 + 8 <= next;
            if (horizontal)
            {
                return true;
            }

            at = next;
        }

        return false;
    }

    /// <summary>Whether sfnt_init_face finds an fvar it takes for a variable font's.</summary>
    public static bool HasVariations(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.FontVariations, out SfntTable table) || table.Length < 20)
        {
            return false;
        }

        long at = table.Offset;
        uint version = SfntRead.UInt32(file, at);
        long offset = SfntRead.UInt16(file, at + 4);
        long axes = SfntRead.UInt16(file, at + 8);
        long axisLength = SfntRead.UInt16(file, at + 10);
        long instances = SfntRead.UInt16(file, at + 12);
        long instanceLength = SfntRead.UInt16(file, at + 14);
        return version == 0x00010000
            && axisLength == 20
            && axes != 0
            && axes <= 0x3FFE
            && (instanceLength == 4 + (4 * axes) || instanceLength == 6 + (4 * axes))
            && instances <= 0x7EFF
            && offset + (axisLength * axes) + (instanceLength * instances) <= table.Length;
    }
}
