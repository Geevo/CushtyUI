using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The tracking table, trak (Follows HarfBuzz 14.1.0's src/hb-aat-layout-trak-table.hh, Old MIT License): space
/// added after each grapheme by the point size, interpolated between the sizes the table gives. Applied, as the
/// reference applies it, only to fonts with a STAT table.
/// </summary>
internal sealed class TrackingTable
{
    private const uint Tag = 0x7472616B;

    // CoreText's default size, HB_CORETEXT_DEFAULT_FONT_SIZE, where the font has no point size.
    private const float DefaultPointSize = 12f;

    // The track read: 0, the font's normal tracking.
    private const float Track = 0f;

    private readonly ReadOnlyMemory<byte> _table;
    private readonly int _horizontal;
    private readonly int _vertical;

    private TrackingTable(ReadOnlyMemory<byte> table, int horizontal, int vertical)
    {
        _table = table;
        _horizontal = horizontal;
        _vertical = vertical;
    }

    public static TrackingTable Empty { get; } = new(ReadOnlyMemory<byte>.Empty, 0, 0);

    /// <summary>Whether the font has a trak table HarfBuzz would read, hb_aat_layout_has_tracking.</summary>
    public bool HasData => !_table.IsEmpty;

    public static TrackingTable Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount)
    {
        ReadOnlyMemory<byte> table = AatTables.Find(file, directory, Tag);
        if (table.IsEmpty)
        {
            return Empty;
        }

        var sanitizer = new AatSanitizer(table.Span, glyphCount);
        int horizontal = (int)sanitizer.U16(6);
        int vertical = (int)sanitizer.U16(8);
        if (!sanitizer.CheckStruct(0, 12) || sanitizer.U16(0) != 1 || !SanitizeData(ref sanitizer, 6, horizontal) ||
            !SanitizeData(ref sanitizer, 8, vertical))
        {
            return Empty;
        }

        return new TrackingTable(table, horizontal, vertical);
    }

    // An Offset16To<TrackData>, which may be 0 for none.
    private static bool SanitizeData(ref AatSanitizer sanitizer, long offset, int data)
    {
        if (!sanitizer.CheckStruct(offset, 2))
        {
            return false;
        }

        if (data == 0)
        {
            return true;
        }

        uint tracks = sanitizer.U16(data);
        uint sizes = sanitizer.U16(data + 2);
        if (!sanitizer.CheckStruct(data, 8) || !sanitizer.CheckStruct(data + 4, 4) ||
            !sanitizer.CheckArray(sanitizer.U32(data + 4), sizes, 4) || !sanitizer.CheckArray(data + 8, tracks, 8))
        {
            return false;
        }

        for (uint i = 0; i < tracks; i++)
        {
            long entry = data + 8 + (i * 8L);
            if (!sanitizer.CheckStruct(entry, 8) || !sanitizer.CheckStruct(entry + 6, 2) ||
                !sanitizer.CheckArray(sanitizer.U16(entry + 6), sizes, 2))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>trak::apply: the track 0 value at the font's point size added to each grapheme's first glyph.</summary>
    public void Apply(ShapingFont font, ShapingBuffer buffer)
    {
        float pointSize = font.PointSize > 0f ? font.PointSize : DefaultPointSize;
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        ReadOnlySpan<byte> table = _table.Span;
        float tracking = Tracking(table, horizontal ? _horizontal : _vertical, pointSize);
        int advance = horizontal ? font.ScaleUnitsRoundX(tracking) : font.ScaleUnitsRoundY(tracking);
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        int start = 0;
        while (start < buffer.Length)
        {
            if (horizontal)
            {
                positions[start].XAdvance += advance;
            }
            else
            {
                positions[start].YAdvance += advance;
            }

            int end = start + 1;
            while (end < buffer.Length && info[end].IsContinuation)
            {
                end++;
            }

            start = end;
        }
    }

    // TrackData::get_tracking for track 0: the tracks either side of 0, each read at the point size, interpolated.
    private static float Tracking(ReadOnlySpan<byte> table, int data, float pointSize)
    {
        if (data == 0)
        {
            return 0f;
        }

        int count = OpenType.U16(table, data);
        int sizes = OpenType.U16(table, data + 2);
        long sizeTable = OpenType.U32(table, data + 4);
        int tracks = data + 8;
        if (count == 0)
        {
            return 0f;
        }

        if (count == 1)
        {
            return Value(table, tracks, pointSize, sizeTable, sizes);
        }

        int first = 0;
        int last = count - 1;
        while (first + 1 < count && TrackValue(table, tracks, first + 1) <= Track)
        {
            first++;
        }

        while (last > 0 && TrackValue(table, tracks, last - 1) >= Track)
        {
            last--;
        }

        if (first == last)
        {
            return Value(table, tracks + (first * 8), pointSize, sizeTable, sizes);
        }

        float firstTrack = TrackValue(table, tracks, first);
        float lastTrack = TrackValue(table, tracks, last);
        float position = (Track - firstTrack) / (lastTrack - firstTrack);
        float firstValue = Value(table, tracks + (first * 8), pointSize, sizeTable, sizes);
        float lastValue = Value(table, tracks + (last * 8), pointSize, sizeTable, sizes);
        return firstValue + (position * (lastValue - firstValue));
    }

    private static float TrackValue(ReadOnlySpan<byte> table, int tracks, int index)
    {
        return Fixed(table, tracks + (index * 8));
    }

    private static float Fixed(ReadOnlySpan<byte> table, long position)
    {
        return position <= int.MaxValue ? (int)OpenType.U32(table, (int)position) * (1f / 65536) : 0f;
    }

    private static int Word(ReadOnlySpan<byte> table, long position)
    {
        return position <= int.MaxValue ? OpenType.S16(table, (int)position) : 0;
    }

    // TrackTableEntry::get_value: the entry's value at the point size, between the sizes either side of it.
    private static float Value(ReadOnlySpan<byte> table, int entry, float pointSize, long sizeTable, int sizes)
    {
        long values = OpenType.U16(table, entry + 6);
        if (sizes == 0)
        {
            return 0f;
        }

        if (sizes == 1)
        {
            return Word(table, values);
        }

        int index = 0;
        while (index < sizes && Fixed(table, sizeTable + (index * 4L)) < pointSize)
        {
            index++;
        }

        if (index == 0)
        {
            return Word(table, values);
        }

        if (index == sizes)
        {
            return Word(table, values + ((sizes - 1) * 2L));
        }

        if (Fixed(table, sizeTable + (index * 4L)) == pointSize)
        {
            return Word(table, values + (index * 2L));
        }

        return Interpolate(table, index - 1, pointSize, sizeTable, values);
    }

    private static float Interpolate(ReadOnlySpan<byte> table, int index, float pointSize, long sizeTable,
        long values)
    {
        float lowSize = Fixed(table, sizeTable + (index * 4L));
        float highSize = Fixed(table, sizeTable + ((index + 1) * 4L));
        int lowValue = Word(table, values + (index * 2L));
        int highValue = Word(table, values + ((index + 1) * 2L));

        // Sizes out of order are taken in order.
        if (highSize < lowSize)
        {
            (lowSize, highSize) = (highSize, lowSize);
            (lowValue, highValue) = (highValue, lowValue);
        }

        if (pointSize < lowSize)
        {
            return lowValue;
        }

        if (pointSize > highSize)
        {
            return highValue;
        }

        if (lowSize == highSize)
        {
            return (lowValue + highValue) * 0.5f;
        }

        float position = (pointSize - lowSize) / (highSize - lowSize);
        return lowValue + (position * (highValue - lowValue));
    }
}

/// <summary>
/// The anchor point table, ankr (Follows HarfBuzz 14.1.0's src/hb-aat-layout-ankr-table.hh, Old MIT License): each
/// glyph's anchor points, which kerx's format 4 attaches marks by.
/// </summary>
internal sealed class AnchorTable
{
    private const uint Tag = 0x616E6B72;

    private readonly ReadOnlyMemory<byte> _table;
    private readonly int _lookup;
    private readonly long _anchors;

    private AnchorTable(ReadOnlyMemory<byte> table, int lookup, long anchors)
    {
        _table = table;
        _lookup = lookup;
        _anchors = anchors;
    }

    public static AnchorTable Empty { get; } = new(ReadOnlyMemory<byte>.Empty, 0, 0);

    public static AnchorTable Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount)
    {
        ReadOnlyMemory<byte> table = AatTables.Find(file, directory, Tag);
        if (table.IsEmpty)
        {
            return Empty;
        }

        var sanitizer = new AatSanitizer(table.Span, glyphCount);
        uint lookup = sanitizer.U32(4);
        uint anchors = sanitizer.U32(8);
        if (!sanitizer.CheckStruct(0, 12) || sanitizer.U16(0) != 0 || !sanitizer.CheckRange(0, anchors) ||
            !sanitizer.CheckStruct(4, 4))
        {
            return Empty;
        }

        if (lookup != 0)
        {
            var check = new AnchorListCheck(anchors);
            if (!AatLookup.Sanitize(ref sanitizer, lookup, 2, withBase: true, ref check))
            {
                return Empty;
            }
        }

        return new AnchorTable(table, (int)Math.Min(lookup, int.MaxValue), anchors);
    }

    /// <summary>get_anchor: a glyph's anchor point <paramref name="index"/>, (0, 0) where it has none.</summary>
    public (int X, int Y) Get(uint glyph, int index, int glyphCount)
    {
        ReadOnlySpan<byte> table = _table.Span;
        if (table.IsEmpty)
        {
            return (0, 0);
        }

        uint offset;
        if (_lookup == 0)
        {
            // No lookup reads as an empty format 0 one, whose values are all 0.
            if (glyph >= (uint)glyphCount)
            {
                return (0, 0);
            }

            offset = 0;
        }
        else
        {
            int value = AatLookup.ValuePosition(table, _lookup, glyph, glyphCount, 2);
            if (value < 0)
            {
                return (0, 0);
            }

            offset = OpenType.U16(table, value);
        }

        long list = _anchors + offset;
        if (list > int.MaxValue - 8 || (uint)index >= OpenType.U32(table, (int)list))
        {
            return (0, 0);
        }

        long anchor = list + 4 + (index * 4L);
        if (anchor > int.MaxValue - 4)
        {
            return (0, 0);
        }

        return (OpenType.S16(table, (int)anchor), OpenType.S16(table, (int)anchor + 2));
    }

    // Each value an offset from the anchor data to a glyph's list of anchors, all of them in the table.
    private readonly struct AnchorListCheck(uint anchors) : IAatValueCheck
    {
        public bool Check(ref AatSanitizer sanitizer, long value)
        {
            long list = anchors + sanitizer.U16(value);
            return sanitizer.CheckStruct(value, 2) && sanitizer.CheckStruct(list, 4) &&
                sanitizer.CheckArray(list + 4, sanitizer.U32(list), 4);
        }
    }
}
