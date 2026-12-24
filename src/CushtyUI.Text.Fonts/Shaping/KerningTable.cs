using CushtyUI.Text.Fonts.Tables;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// The legacy kern table, applied where GPOS doesn't kern (Follows HarfBuzz 14.1.0's src/hb-ot-kern-table.hh,
/// src/hb-aat-layout-kerx-table.hh and src/hb-kern.hh, Old MIT License): OpenType's version 0 and Apple's version 1
/// tables, their pair (format 0), class (format 2) and indexed class (format 3) subtables. Apple's state machine
/// subtables (format 1) are counted but not applied.
/// </summary>
internal sealed class KerningTable
{
    private readonly int _table;
    private readonly int _end;
    private readonly bool _apple;
    private readonly int _count;
    private readonly List<ulong[]> _firstGlyphs = [];

    private KerningTable(int table, int end, bool apple, int count)
    {
        _table = table;
        _end = end;
        _apple = apple;
        _count = count;
    }

    /// <summary>Whether the font has a kern table HarfBuzz would read, hb_ot_layout_has_kerning.</summary>
    public bool HasData => _count >= 0 && _table != OpenType.Null;

    /// <summary>Whether a subtable is a state machine, hb_ot_layout_has_machine_kerning.</summary>
    public bool HasStateMachine { get; private set; }

    /// <summary>Whether a subtable kerns across the line, hb_ot_layout_has_cross_kerning.</summary>
    public bool HasCrossStream { get; private set; }

    public static KerningTable Load(ReadOnlySpan<byte> data, SfntDirectory? directory)
    {
        if (directory is null || !directory.TryFind(SfntTag.Kerning, out SfntTable found) || found.Length < 4 ||
            found.Offset + found.Length > data.Length)
        {
            return new KerningTable(OpenType.Null, 0, false, -1);
        }

        int table = (int)found.Offset;
        int end = table + (int)found.Length;
        int major = OpenType.U16(data, table);
        if (OpenType.U32(data, table) == 0 && major == 0 && OpenType.U16(data, table + 2) == 0)
        {
            return new KerningTable(OpenType.Null, 0, false, -1);
        }

        bool apple = major == 1;
        if (major != 0 && !apple)
        {
            return new KerningTable(OpenType.Null, 0, false, -1);
        }

        int count = apple ? (int)Math.Min(OpenType.U32(data, table + 4), int.MaxValue) : OpenType.U16(data, table + 2);
        var kerning = new KerningTable(table, end, apple, count);
        if (!kerning.Validate(data))
        {
            return new KerningTable(OpenType.Null, 0, false, -1);
        }

        return kerning;
    }

    private int HeaderSize => _apple ? 8 : 6;

    private int First => _table + (_apple ? 8 : 4);

    private int SubtableLength(ReadOnlySpan<byte> data, int subtable)
    {
        return _apple ? (int)Math.Min(OpenType.U32(data, subtable), int.MaxValue) : OpenType.U16(data, subtable + 2);
    }

    private int Format(ReadOnlySpan<byte> data, int subtable)
    {
        return _apple ? OpenType.U8(data, subtable + 5) : OpenType.U8(data, subtable + 4);
    }

    private int Coverage(ReadOnlySpan<byte> data, int subtable)
    {
        return _apple ? OpenType.U8(data, subtable + 4) : OpenType.U8(data, subtable + 5);
    }

    private bool IsCrossStream(int coverage) => (coverage & (_apple ? 0x40 : 0x04)) != 0;

    private bool IsHorizontal(int coverage) => _apple ? (coverage & 0x80) == 0 : (coverage & 0x01) != 0;

    private bool IsVariation(int coverage) => _apple && (coverage & 0x20) != 0;

    // The sanitizer's checks that drop the whole table: each subtable's header and length in the table, the last
    // one's length ignored, and a pair subtable's pairs within it.
    private bool Validate(ReadOnlySpan<byte> data)
    {
        int subtable = First;
        for (int i = 0; i < _count; i++)
        {
            if (subtable + HeaderSize > _end)
            {
                return false;
            }

            int length = SubtableLength(data, subtable);
            bool last = i == _count - 1;
            if (length < HeaderSize || (!last && subtable + (long)length > _end))
            {
                return false;
            }

            int format = Format(data, subtable);
            ulong[] firstGlyphs = [];
            if (format == 0)
            {
                int pairs = OpenType.U16(data, subtable + HeaderSize);
                if (subtable + HeaderSize + 8 + (pairs * 6L) > _end)
                {
                    return false;
                }

                firstGlyphs = new ulong[1024];
                for (int pair = 0; pair < pairs; pair++)
                {
                    int left = OpenType.U16(data, subtable + HeaderSize + 8 + (pair * 6));
                    firstGlyphs[left >> 6] |= 1UL << (left & 63);
                }
            }

            _firstGlyphs.Add(firstGlyphs);

            HasStateMachine |= format == 1;
            HasCrossStream |= IsCrossStream(Coverage(data, subtable));
            subtable += length;
        }

        return true;
    }

    /// <summary>Kerns the buffer by each subtable in the direction it runs, KerxTable::apply for kern.</summary>
    public void Apply(ReadOnlySpan<byte> data, ShapingFont font, ShapingBuffer buffer, uint kernMask,
        bool requestedKerning)
    {
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        bool seenCrossStream = false;
        bool reversed = false;
        int subtable = First;
        for (int i = 0; i < _count; i++)
        {
            int coverage = Coverage(data, subtable);
            int length = SubtableLength(data, subtable);
            if (!IsVariation(coverage) && horizontal == IsHorizontal(coverage))
            {
                bool crossStream = IsCrossStream(coverage);
                if (!seenCrossStream && crossStream)
                {
                    seenCrossStream = true;
                    short chain = (short)(ShapingBuffer.IsForward(buffer.Direction) ? -1 : 1);
                    for (int glyph = 0; glyph < buffer.Length; glyph++)
                    {
                        buffer.Pos[glyph].AttachType = AttachTypes.Cursive;
                        buffer.Pos[glyph].AttachChain = chain;
                    }
                }

                int format = Format(data, subtable);
                if (Intersects(data, i, subtable, format, buffer))
                {
                    if (ShapingBuffer.IsBackward(buffer.Direction) != reversed)
                    {
                        buffer.Reverse();
                        reversed = !reversed;
                    }

                    if (requestedKerning && format is 0 or 2 or 3)
                    {
                        Kern(data, font, buffer, kernMask, subtable, format, crossStream);
                    }
                }
            }

            subtable += length;
        }

        if (reversed)
        {
            buffer.Reverse();
        }
    }

    // buffer_intersects_machine: whether any glyph is one a subtable kerns from.
    private bool Intersects(ReadOnlySpan<byte> data, int number, int subtable, int format, ShapingBuffer buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            if (IsFirst(data, number, subtable, format, buffer.Info[i].Codepoint))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsFirst(ReadOnlySpan<byte> data, int number, int subtable, int format, uint glyph)
    {
        switch (format)
        {
            case 0:
                {
                    ulong[] firstGlyphs = _firstGlyphs[number];
                    return glyph < 65536 && (firstGlyphs[(int)(glyph >> 6)] & (1UL << (int)(glyph & 63))) != 0;
                }

            case 2:
                {
                    int classes = OpenType.Resolve(subtable, OpenType.U16(data, subtable + HeaderSize + 2));
                    return InClassTable(data, classes, glyph);
                }

            default:
                return OpenType.U16(data, subtable + HeaderSize) != 0;
        }
    }

    private static bool InClassTable(ReadOnlySpan<byte> data, int table, uint glyph)
    {
        uint index = unchecked(glyph - OpenType.U16(data, table));
        return index < OpenType.U16(data, table + 2) && OpenType.U16(data, table + 4 + (int)(index * 2)) != 1;
    }

    // hb_kern_machine_t::kern: each pair of glyphs the kern mask is on, marks skipped.
    private void Kern(ReadOnlySpan<byte> data, ShapingFont font, ShapingBuffer buffer, uint kernMask, int subtable,
        int format, bool crossStream)
    {
        var context = new ApplyContext(data, font, buffer, isPositioning: true);
        context.SetLookupMask(kernMask);
        context.SetLookupProps(LookupFlags.IgnoreMarks);
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        int count = buffer.Length;
        int index = 0;
        while (index < count)
        {
            if ((buffer.Info[index].Mask & kernMask) == 0)
            {
                index++;
                continue;
            }

            context.Input.ResetFast(index);
            if (!context.Input.Next(ref context, out _))
            {
                index++;
                continue;
            }

            int first = index;
            int second = context.Input.Index;
            int kern = Kerning(data, subtable, format, buffer.Info[first].Codepoint, buffer.Info[second].Codepoint,
                font.GlyphCount);
            if (kern != 0)
            {
                Adjust(font, buffer, first, second, kern, horizontal, crossStream);
            }

            index = context.Input.Index;
        }
    }

    private static void Adjust(ShapingFont font, ShapingBuffer buffer, int first, int second, int kern,
        bool horizontal, bool crossStream)
    {
        Span<GlyphPosition> positions = buffer.Pos;
        int scaled = horizontal ? font.ScaleUnitsX(kern) : font.ScaleUnitsY(kern);
        if (crossStream)
        {
            if (horizontal)
            {
                positions[second].YOffset = scaled;
            }
            else
            {
                positions[second].XOffset = scaled;
            }

            buffer.Scratch |= ScratchFlags.HasGposAttachment;
        }
        else
        {
            int half = scaled >> 1;
            int rest = scaled - half;
            if (horizontal)
            {
                positions[first].XAdvance += half;
                positions[second].XAdvance += rest;
                positions[second].XOffset += rest;
            }
            else
            {
                positions[first].YAdvance += half;
                positions[second].YAdvance += rest;
                positions[second].YOffset += rest;
            }
        }

        buffer.UnsafeToBreak(first, second + 1);
    }

    private int Kerning(ReadOnlySpan<byte> data, int subtable, int format, uint left, uint right, int glyphCount)
    {
        switch (format)
        {
            case 0:
                {
                    int count = OpenType.U16(data, subtable + HeaderSize);
                    int pairs = subtable + HeaderSize + 8;
                    uint key = (left << 16) | right;
                    int min = 0;
                    int max = count - 1;
                    while (min <= max)
                    {
                        int middle = (int)(((uint)min + (uint)max) / 2);
                        uint value = OpenType.U32(data, pairs + (middle * 6));
                        if (key < value)
                        {
                            max = middle - 1;
                        }
                        else if (key > value)
                        {
                            min = middle + 1;
                        }
                        else
                        {
                            return OpenType.S16(data, pairs + (middle * 6) + 4);
                        }
                    }

                    return 0;
                }

            case 2:
                {
                    int leftTable = OpenType.Resolve(subtable, OpenType.U16(data, subtable + HeaderSize + 2));
                    int rightTable = OpenType.Resolve(subtable, OpenType.U16(data, subtable + HeaderSize + 4));
                    int array = OpenType.U16(data, subtable + HeaderSize + 6);
                    if (!InClassTable(data, leftTable, left) || !InClassTable(data, rightTable, right))
                    {
                        return 0;
                    }

                    uint leftClass = ClassOf(data, leftTable, left);
                    uint rightClass = ClassOf(data, rightTable, right);
                    uint offset = leftClass + rightClass;
                    if (offset < (uint)array)
                    {
                        return 0;
                    }

                    long at = subtable + array + ((offset - (uint)array) / 2 * 2L);
                    return at + 2 <= _end ? OpenType.S16(data, (int)at) : 0;
                }

            case 3:
                {
                    int header = subtable + HeaderSize;
                    int glyphs = OpenType.U16(data, header);
                    int valueCount = OpenType.U8(data, header + 2);
                    int leftCount = OpenType.U8(data, header + 3);
                    int rightCount = OpenType.U8(data, header + 4);
                    int values = header + 6;
                    int leftClasses = values + (valueCount * 2);
                    int rightClasses = leftClasses + glyphs;
                    int indexes = rightClasses + glyphs;
                    int leftClass = left < (uint)glyphs ? OpenType.U8(data, leftClasses + (int)left) : 0;
                    int rightClass = right < (uint)glyphs ? OpenType.U8(data, rightClasses + (int)right) : 0;
                    if (leftClass >= leftCount || rightClass >= rightCount)
                    {
                        return 0;
                    }

                    int index = OpenType.U8(data, indexes + (leftClass * rightCount) + rightClass);
                    return index < valueCount ? OpenType.S16(data, values + (index * 2)) : 0;
                }

            default:
                return 0;
        }
    }

    private static uint ClassOf(ReadOnlySpan<byte> data, int table, uint glyph)
    {
        uint index = unchecked(glyph - OpenType.U16(data, table));
        return index < OpenType.U16(data, table + 2) ? OpenType.U16(data, table + 4 + (int)(index * 2)) : 0u;
    }
}
