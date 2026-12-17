using GpuCs.Text.Fonts.Tables;
namespace GpuCs.Text.Fonts;

/// <summary>
/// GPOS's subtables applied at the current glyph (Follows HarfBuzz 14.1.0's src/OT/Layout/GPOS/*.hh, Old MIT
/// License): single and pair adjustment, cursive attachment, mark to base, mark to ligature and mark to mark, with
/// the contextual ones shared with GSUB. Anchors of format 2 take their coordinates, as HarfBuzz's own font
/// functions do, having no contour points to give.
/// </summary>
internal static class PositioningLookups
{
    private const int XPlacement = 0x0001;
    private const int YPlacement = 0x0002;
    private const int XAdvance = 0x0004;
    private const int YAdvance = 0x0008;
    private const int XPlacementDevice = 0x0010;
    private const int YPlacementDevice = 0x0020;
    private const int XAdvanceDevice = 0x0040;
    private const int YAdvanceDevice = 0x0080;
    private const int Devices = 0x00F0;

    public static bool Apply(ref ApplyContext context, int type, int subtable)
    {
        return type switch
        {
            1 => Single(ref context, subtable),
            2 => Pair(ref context, subtable),
            3 => Cursive(ref context, subtable),
            4 => MarkToBase(ref context, subtable),
            5 => MarkToLigature(ref context, subtable),
            6 => MarkToMark(ref context, subtable),
            7 => ContextLookups.Context(ref context, subtable),
            8 => ContextLookups.ChainContext(ref context, subtable),
            _ => false,
        };
    }

    /// <summary>The number of 16-bit values a value record of <paramref name="format"/> has.</summary>
    private static int ValueLength(int format) => System.Numerics.BitOperations.PopCount((uint)format & 0xFF);

    // ValueFormat::apply_value: whether any value it read was not 0.
    private static bool ApplyValue(ref ApplyContext context, int format, int origin, int values,
        ref GlyphPosition position)
    {
        bool worked = false;
        if (format == 0)
        {
            return false;
        }

        ReadOnlySpan<byte> data = context.Data;
        ShapingFont font = context.Font;
        bool horizontal = ShapingBuffer.IsHorizontal(context.Direction);
        if ((format & XPlacement) != 0)
        {
            position.XOffset += font.EmScaleX(ReadShort(data, ref values, ref worked));
        }

        if ((format & YPlacement) != 0)
        {
            position.YOffset += font.EmScaleY(ReadShort(data, ref values, ref worked));
        }

        if ((format & XAdvance) != 0)
        {
            int value = ReadShort(data, ref values, ref worked);
            if (horizontal)
            {
                position.XAdvance += font.EmScaleX(value);
            }
        }

        if ((format & YAdvance) != 0)
        {
            int value = ReadShort(data, ref values, ref worked);
            if (!horizontal)
            {
                position.YAdvance -= font.EmScaleY(value);
            }
        }

        if ((format & Devices) != 0)
        {
            worked |= ApplyDevices(ref context, format, origin, values, ref position);
        }

        return worked;
    }

    // The device and variation adjustments that follow a value record's values, read from values on.
    private static bool ApplyDevices(ref ApplyContext context, int format, int origin, int values,
        ref GlyphPosition position)
    {
        bool worked = false;
        ReadOnlySpan<byte> data = context.Data;
        ShapingFont font = context.Font;
        bool horizontal = ShapingBuffer.IsHorizontal(context.Direction);
        bool useX = font.XPpem != 0 || font.HasNonzeroCoordinates;
        bool useY = font.YPpem != 0 || font.HasNonzeroCoordinates;
        if (!useX && !useY)
        {
            return worked;
        }

        if ((format & XPlacementDevice) != 0)
        {
            int device = ReadDevice(data, origin, ref values, ref worked);
            if (useX)
            {
                position.XOffset += OpenType.DeviceDelta(data, device, font, vertical: false);
            }
        }

        if ((format & YPlacementDevice) != 0)
        {
            int device = ReadDevice(data, origin, ref values, ref worked);
            if (useY)
            {
                position.YOffset += OpenType.DeviceDelta(data, device, font, vertical: true);
            }
        }

        if ((format & XAdvanceDevice) != 0)
        {
            int device = ReadDevice(data, origin, ref values, ref worked);
            if (horizontal && useX)
            {
                position.XAdvance += OpenType.DeviceDelta(data, device, font, vertical: false);
            }
        }

        if ((format & YAdvanceDevice) != 0)
        {
            int device = ReadDevice(data, origin, ref values, ref worked);
            if (!horizontal && useY)
            {
                position.YAdvance -= OpenType.DeviceDelta(data, device, font, vertical: true);
            }
        }

        return worked;
    }

    private static int ReadShort(ReadOnlySpan<byte> data, ref int values, ref bool worked)
    {
        short value = OpenType.S16(data, values);
        values += 2;
        worked |= value != 0;
        return value;
    }

    private static int ReadDevice(ReadOnlySpan<byte> data, int origin, ref int values, ref bool worked)
    {
        ushort offset = OpenType.U16(data, values);
        values += 2;
        worked |= offset != 0;
        return OpenType.Resolve(origin, offset);
    }

    private static bool Single(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        int index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        int format = OpenType.U16(data, subtable + 4);
        switch (OpenType.U16(data, subtable))
        {
            case 1:
                ApplyValue(ref context, format, subtable, subtable + 6, ref buffer.Pos[buffer.Index]);
                break;

            case 2:
                if (index >= OpenType.U16(data, subtable + 6))
                {
                    return false;
                }

                ApplyValue(ref context, format, subtable, subtable + 8 + (index * ValueLength(format) * 2),
                    ref buffer.Pos[buffer.Index]);
                break;

            default:
                return false;
        }

        buffer.Index++;
        return true;
    }

    private static bool Pair(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        int format = OpenType.U16(data, subtable);
        if (format is not (1 or 2))
        {
            return false;
        }

        int coverage = OpenType.Offset16(data, subtable, subtable + 2);
        uint glyph = buffer.Info[buffer.Index].Codepoint;
        int index = context.Cache is { } cache
            ? cache.Covered(data, coverage, glyph)
            : OpenType.Coverage(data, coverage, glyph);
        if (index == OpenType.NotCovered)
        {
            return false;
        }

        context.Input.ResetFast(buffer.Index);
        if (!context.Input.Next(ref context, out _))
        {
            return false;
        }

        int format1 = OpenType.U16(data, subtable + 4);
        int format2 = OpenType.U16(data, subtable + 6);
        int length1 = ValueLength(format1);
        int length2 = ValueLength(format2);
        int second = context.Input.Index;
        return format == 1
            ? PairSet(ref context, subtable, index, format1, format2, length1, length2, second)
            : PairClasses(ref context, subtable, format1, format2, length1, length2, second);
    }

    private static bool PairSet(ref ApplyContext context, int subtable, int index, int format1, int format2,
        int length1, int length2, int position)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        int set = LayoutApply.OffsetAt(data, subtable, subtable + 8, index);
        int recordSize = 2 + ((length1 + length2) * 2);
        int count = OpenType.U16(data, set);
        uint glyph = buffer.Info[position].Codepoint;
        int min = 0;
        int max = count - 1;
        int record = -1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int at = set + 2 + (middle * recordSize);
            uint value = OpenType.U16(data, at);
            if (glyph < value)
            {
                max = middle - 1;
            }
            else if (glyph > value)
            {
                min = middle + 1;
            }
            else
            {
                record = at;
                break;
            }
        }

        if (record < 0)
        {
            return false;
        }

        bool appliedFirst = length1 != 0 &&
            ApplyValue(ref context, format1, set, record + 2, ref buffer.Pos[buffer.Index]);
        bool appliedSecond = length2 != 0 &&
            ApplyValue(ref context, format2, set, record + 2 + (length1 * 2), ref buffer.Pos[position]);
        if (appliedFirst || appliedSecond)
        {
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }

        if (length2 != 0)
        {
            position++;
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }

        buffer.Index = position;
        return true;
    }

    private static bool PairClasses(ref ApplyContext context, int subtable, int format1, int format2, int length1,
        int length2, int position)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        int classes1 = OpenType.Offset16(data, subtable, subtable + 8);
        int classes2 = OpenType.Offset16(data, subtable, subtable + 10);
        int class1Count = OpenType.U16(data, subtable + 12);
        int class2Count = OpenType.U16(data, subtable + 14);
        uint first = buffer.Info[buffer.Index].Codepoint;
        uint second = buffer.Info[position].Codepoint;
        int class1;
        int class2;
        if (context.Cache is { } cache)
        {
            class1 = cache.Class(data, ShapingCache.FirstClass, classes1, first);
            class2 = cache.Class(data, ShapingCache.SecondClass, classes2, second);
        }
        else
        {
            class1 = OpenType.Class(data, classes1, first);
            class2 = OpenType.Class(data, classes2, second);
        }

        if (class1 >= class1Count || class2 >= class2Count)
        {
            return false;
        }

        int recordLength = length1 + length2;
        int values = subtable + 16 + (recordLength * ((class1 * class2Count) + class2) * 2);
        bool appliedFirst = length1 != 0 &&
            ApplyValue(ref context, format1, subtable, values, ref buffer.Pos[buffer.Index]);
        bool appliedSecond = length2 != 0 &&
            ApplyValue(ref context, format2, subtable, values + (length1 * 2), ref buffer.Pos[position]);
        if (appliedFirst || appliedSecond)
        {
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }

        if (length2 != 0)
        {
            position++;
            buffer.UnsafeToBreak(buffer.Index, position + 1);
        }

        buffer.Index = position;
        return true;
    }

    /// <summary>An anchor's point in the font's scale, before rounding, Anchor::get_anchor.</summary>
    private static (float X, float Y) Anchor(ref ApplyContext context, int anchor)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingFont font = context.Font;
        int format = OpenType.U16(data, anchor);
        if (format is < 1 or > 3)
        {
            return (0f, 0f);
        }

        float x = font.EmFloatScaleX(OpenType.S16(data, anchor + 2));
        float y = font.EmFloatScaleY(OpenType.S16(data, anchor + 4));
        if (format == 3)
        {
            if (font.XPpem != 0 || font.HasNonzeroCoordinates)
            {
                x += OpenType.DeviceDelta(data, OpenType.Offset16(data, anchor, anchor + 6), font, vertical: false);
            }

            if (font.YPpem != 0 || font.HasNonzeroCoordinates)
            {
                y += OpenType.DeviceDelta(data, OpenType.Offset16(data, anchor, anchor + 8), font, vertical: true);
            }
        }

        return (x, y);
    }

    // HarfBuzz's roundf, _hb_roundf: half rounds up, floor(x + 0.5).
    private static int Round(float value) => (int)MathF.Floor(value + 0.5f);

    private static bool Cursive(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int coverage = OpenType.Offset16(data, subtable, subtable + 2);
        int recordCount = OpenType.U16(data, subtable + 4);
        int thisIndex = OpenType.Coverage(data, coverage, buffer.Info[buffer.Index].Codepoint);
        int thisEntry = EntryExit(data, subtable, recordCount, thisIndex, exit: false);
        if (thisEntry == OpenType.Null)
        {
            return false;
        }

        context.Input.ResetFast(buffer.Index);
        if (!context.Input.Prev(ref context, out _))
        {
            return false;
        }

        int previousIndex = OpenType.Coverage(data, coverage, buffer.Info[context.Input.Index].Codepoint);
        int previousExit = EntryExit(data, subtable, recordCount, previousIndex, exit: true);
        if (previousExit == OpenType.Null)
        {
            return false;
        }

        int i = context.Input.Index;
        int j = buffer.Index;
        buffer.UnsafeToBreak(i, j + 1);
        (float exitX, float exitY) = Anchor(ref context, previousExit);
        (float entryX, float entryY) = Anchor(ref context, thisEntry);
        GlyphPosition[] positions = buffer.Pos;
        int shift;
        switch (context.Direction)
        {
            case ShapingDirection.LeftToRight:
                positions[i].XAdvance = Round(exitX) + positions[i].XOffset;
                shift = Round(entryX) + positions[j].XOffset;
                positions[j].XAdvance -= shift;
                positions[j].XOffset -= shift;
                break;

            case ShapingDirection.RightToLeft:
                shift = Round(exitX) + positions[i].XOffset;
                positions[i].XAdvance -= shift;
                positions[i].XOffset -= shift;
                positions[j].XAdvance = Round(entryX) + positions[j].XOffset;
                break;

            case ShapingDirection.TopToBottom:
                positions[i].YAdvance = Round(exitY) + positions[i].YOffset;
                shift = Round(entryY) + positions[j].YOffset;
                positions[j].YAdvance -= shift;
                positions[j].YOffset -= shift;
                break;

            case ShapingDirection.BottomToTop:
                shift = Round(exitY) + positions[i].YOffset;
                positions[i].YAdvance -= shift;
                positions[i].YOffset -= shift;
                positions[j].YAdvance = Round(entryY);
                break;
        }

        int child = i;
        int parent = j;
        int xOffset = Round(entryX - exitX);
        int yOffset = Round(entryY - exitY);
        if ((context.LookupProps & LookupFlags.RightToLeft) == 0)
        {
            (child, parent) = (parent, child);
            xOffset = -xOffset;
            yOffset = -yOffset;
        }

        bool horizontal = ShapingBuffer.IsHorizontal(context.Direction);
        ReverseCursiveMinorOffset(positions, buffer.Length, child, horizontal, parent);
        int chain = parent - child;
        if (chain != (short)chain)
        {
            positions[child].AttachChain = 0;
            buffer.Index++;
            return true;
        }

        positions[child].AttachChain = (short)chain;
        positions[child].AttachType = AttachTypes.Cursive;
        buffer.Scratch |= ScratchFlags.HasGposAttachment;
        if (horizontal)
        {
            positions[child].YOffset = yOffset;
        }
        else
        {
            positions[child].XOffset = xOffset;
        }

        if (positions[parent].AttachChain == -positions[child].AttachChain)
        {
            positions[parent].AttachChain = 0;
            if (horizontal)
            {
                positions[parent].YOffset = 0;
            }
            else
            {
                positions[parent].XOffset = 0;
            }
        }

        buffer.Index++;
        return true;
    }

    // The entry or exit anchor of a covered glyph, null for none or for one not covered.
    private static int EntryExit(ReadOnlySpan<byte> data, int subtable, int recordCount, int index, bool exit)
    {
        if ((uint)index >= (uint)recordCount)
        {
            return OpenType.Null;
        }

        int field = subtable + 6 + (index * 4) + (exit ? 2 : 0);
        return OpenType.Offset16(data, subtable, field);
    }

    private static void ReverseCursiveMinorOffset(GlyphPosition[] positions, int length, int i, bool horizontal,
        int newParent)
    {
        int chain = positions[i].AttachChain;
        int type = positions[i].AttachType;
        if (chain == 0 || (type & AttachTypes.Cursive) == 0)
        {
            return;
        }

        positions[i].AttachChain = 0;
        int j = i + chain;
        if ((uint)j >= (uint)length || j == newParent)
        {
            return;
        }

        int reversed = -chain;
        if (reversed != (short)reversed)
        {
            return;
        }

        ReverseCursiveMinorOffset(positions, length, j, horizontal, newParent);
        if (horizontal)
        {
            positions[j].YOffset = -positions[i].YOffset;
        }
        else
        {
            positions[j].XOffset = -positions[i].XOffset;
        }

        positions[j].AttachChain = (short)reversed;
        positions[j].AttachType = (byte)type;
    }

    // MarkBasePosFormat1::accept: a glyph a multiple substitution made is a base only where it begins its group.
    private static bool AcceptBase(ShapingBuffer buffer, int index)
    {
        GlyphInfo[] info = buffer.Info;
        return !info[index].Multiplied || info[index].LigComp == 0 || index == 0 || info[index - 1].IsMark ||
            !info[index - 1].Multiplied || info[index].LigId != info[index - 1].LigId ||
            info[index].LigComp != info[index - 1].LigComp + 1;
    }

    // The base a mark attaches to, found back from the mark with marks ignored, cached as HarfBuzz caches it.
    private static int FindBase(ref ApplyContext context, int subtable, bool checkAccept)
    {
        ShapingBuffer buffer = context.Buffer;
        ReadOnlySpan<byte> data = context.Data;
        context.Input.LookupProps = LookupFlags.IgnoreMarks;
        if (context.LastBaseUntil > buffer.Index)
        {
            context.LastBaseUntil = 0;
            context.LastBase = -1;
        }

        int baseCoverage = OpenType.Offset16(data, subtable, subtable + 4);
        for (int j = buffer.Index; j > context.LastBaseUntil; j--)
        {
            int match = context.Input.Match(ref context, buffer.Info[j - 1]);
            if (match == SkippingIterator.Matched && checkAccept && !AcceptBase(buffer, j - 1) &&
                OpenType.Coverage(data, baseCoverage, buffer.Info[j - 1].Codepoint) == OpenType.NotCovered)
            {
                match = SkippingIterator.Skipped;
            }

            if (match == SkippingIterator.Matched)
            {
                context.LastBase = j - 1;
                break;
            }
        }

        context.LastBaseUntil = buffer.Index;
        return context.LastBase;
    }

    private static bool MarkToBase(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int markIndex = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (markIndex == OpenType.NotCovered)
        {
            return false;
        }

        int baseAt = FindBase(ref context, subtable, checkAccept: true);
        if (baseAt == -1)
        {
            return false;
        }

        int baseIndex = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 4),
            buffer.Info[baseAt].Codepoint);
        if (baseIndex == OpenType.NotCovered)
        {
            return false;
        }

        int classCount = OpenType.U16(data, subtable + 6);
        int markArray = OpenType.Offset16(data, subtable, subtable + 8);
        int baseArray = OpenType.Offset16(data, subtable, subtable + 10);
        return MarkArrayApply(ref context, markArray, markIndex, baseIndex, baseArray, classCount, baseAt);
    }

    private static bool MarkToLigature(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int markIndex = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (markIndex == OpenType.NotCovered)
        {
            return false;
        }

        int ligatureAt = FindBase(ref context, subtable, checkAccept: false);
        if (ligatureAt == -1)
        {
            return false;
        }

        int ligatureIndex = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 4),
            buffer.Info[ligatureAt].Codepoint);
        if (ligatureIndex == OpenType.NotCovered)
        {
            return false;
        }

        int ligatureArray = OpenType.Offset16(data, subtable, subtable + 10);
        int attach = LayoutApply.OffsetAt(data, ligatureArray, ligatureArray, ligatureIndex);
        int componentCount = OpenType.U16(data, attach);
        if (componentCount == 0)
        {
            return false;
        }

        GlyphInfo mark = buffer.Info[buffer.Index];
        int ligatureId = buffer.Info[ligatureAt].LigId;
        int markId = mark.LigId;
        int markComponent = mark.LigComp;
        int componentIndex = ligatureId != 0 && ligatureId == markId && markComponent > 0
            ? Math.Min(componentCount, markComponent) - 1
            : componentCount - 1;
        int classCount = OpenType.U16(data, subtable + 6);
        int markArray = OpenType.Offset16(data, subtable, subtable + 8);
        return MarkArrayApply(ref context, markArray, markIndex, componentIndex, attach, classCount, ligatureAt);
    }

    private static bool MarkToMark(ref ApplyContext context, int subtable)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        if (OpenType.U16(data, subtable) != 1)
        {
            return false;
        }

        int mark1Index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 2),
            buffer.Info[buffer.Index].Codepoint);
        if (mark1Index == OpenType.NotCovered)
        {
            return false;
        }

        context.Input.ResetFast(buffer.Index);
        context.Input.LookupProps = context.LookupProps & ~LookupFlags.IgnoreFlags;
        if (!context.Input.Prev(ref context, out _))
        {
            return false;
        }

        int j = context.Input.Index;
        if (!buffer.Info[j].IsMark)
        {
            return false;
        }

        GlyphInfo current = buffer.Info[buffer.Index];
        int id1 = current.LigId;
        int id2 = buffer.Info[j].LigId;
        int component1 = current.LigComp;
        int component2 = buffer.Info[j].LigComp;
        bool good = id1 == id2
            ? id1 == 0 || component1 == component2
            : (id1 > 0 && component1 == 0) || (id2 > 0 && component2 == 0);
        if (!good)
        {
            return false;
        }

        int mark2Index = OpenType.Coverage(data, OpenType.Offset16(data, subtable, subtable + 4),
            buffer.Info[j].Codepoint);
        if (mark2Index == OpenType.NotCovered)
        {
            return false;
        }

        int classCount = OpenType.U16(data, subtable + 6);
        int mark1Array = OpenType.Offset16(data, subtable, subtable + 8);
        int mark2Array = OpenType.Offset16(data, subtable, subtable + 10);
        return MarkArrayApply(ref context, mark1Array, mark1Index, mark2Index, mark2Array, classCount, j);
    }

    // MarkArray::apply: the mark placed so its anchor meets the anchor of the glyph it attaches to.
    private static bool MarkArrayApply(ref ApplyContext context, int markArray, int markIndex, int glyphIndex,
        int anchors, int classCount, int glyphPosition)
    {
        ReadOnlySpan<byte> data = context.Data;
        ShapingBuffer buffer = context.Buffer;
        int markClass = 0;
        int markAnchor = OpenType.Null;
        if ((uint)markIndex < OpenType.U16(data, markArray))
        {
            int record = markArray + 2 + (markIndex * 4);
            markClass = OpenType.U16(data, record);
            markAnchor = OpenType.Offset16(data, markArray, record + 2);
        }

        int rows = OpenType.U16(data, anchors);
        if ((uint)glyphIndex >= (uint)rows || (uint)markClass >= (uint)classCount)
        {
            return false;
        }

        ushort glyphAnchorOffset = OpenType.U16(data, anchors + 2 + (((glyphIndex * classCount) + markClass) * 2));
        if (glyphAnchorOffset == 0)
        {
            return false;
        }

        int glyphAnchor = OpenType.Resolve(anchors, glyphAnchorOffset);
        buffer.UnsafeToBreak(glyphPosition, buffer.Index + 1);
        (float markX, float markY) = Anchor(ref context, markAnchor);
        (float baseX, float baseY) = Anchor(ref context, glyphAnchor);
        ref GlyphPosition position = ref buffer.Pos[buffer.Index];
        int chain = glyphPosition - buffer.Index;
        if (chain != (short)chain)
        {
            position.AttachChain = 0;
            buffer.Index++;
            return true;
        }

        position.AttachChain = (short)chain;
        position.AttachType = AttachTypes.Mark;
        position.XOffset = Round(baseX - markX);
        position.YOffset = Round(baseY - markY);
        buffer.Scratch |= ScratchFlags.HasGposAttachment;
        buffer.Index++;
        return true;
    }

    /// <summary>
    /// position_finish_offsets: each attached glyph's offset made relative to the pen, through the chain of what
    /// it attaches to.
    /// </summary>
    public static void FinishOffsets(ShapingBuffer buffer)
    {
        if ((buffer.Scratch & ScratchFlags.HasGposAttachment) == 0)
        {
            return;
        }

        GlyphPosition[] positions = buffer.Pos;
        int length = buffer.Length;
        ShapingDirection direction = buffer.Direction;
        if (ShapingBuffer.IsForward(direction))
        {
            for (int i = 0; i < length; i++)
            {
                if (positions[i].AttachChain != 0)
                {
                    PropagateAttachmentOffsets(positions, length, i, direction, ApplyContext.MaxNestingLevel);
                }
            }
        }
        else
        {
            for (int i = length - 1; i >= 0; i--)
            {
                if (positions[i].AttachChain != 0)
                {
                    PropagateAttachmentOffsets(positions, length, i, direction, ApplyContext.MaxNestingLevel);
                }
            }
        }
    }

    private static void PropagateAttachmentOffsets(GlyphPosition[] positions, int length, int i,
        ShapingDirection direction, int nestingLevel)
    {
        int chain = positions[i].AttachChain;
        int type = positions[i].AttachType;
        positions[i].AttachChain = 0;
        int j = i + chain;
        if ((uint)j >= (uint)length || nestingLevel == 0)
        {
            return;
        }

        if (positions[j].AttachChain != 0)
        {
            PropagateAttachmentOffsets(positions, length, j, direction, nestingLevel - 1);
        }

        if ((type & AttachTypes.Cursive) != 0)
        {
            if (ShapingBuffer.IsHorizontal(direction))
            {
                positions[i].YOffset += positions[j].YOffset;
            }
            else
            {
                positions[i].XOffset += positions[j].XOffset;
            }

            return;
        }

        positions[i].XOffset += positions[j].XOffset;
        positions[i].YOffset += positions[j].YOffset;
        bool forward = ShapingBuffer.IsForward(direction);
        if (j < i)
        {
            if (forward)
            {
                for (int k = j; k < i; k++)
                {
                    positions[i].XOffset -= positions[k].XAdvance;
                    positions[i].YOffset -= positions[k].YAdvance;
                }
            }
            else
            {
                for (int k = j + 1; k < i + 1; k++)
                {
                    positions[i].XOffset += positions[k].XAdvance;
                    positions[i].YOffset += positions[k].YAdvance;
                }
            }
        }
        else if (forward)
        {
            for (int k = i; k < j; k++)
            {
                positions[i].XOffset += positions[k].XAdvance;
                positions[i].YOffset += positions[k].YAdvance;
            }
        }
        else
        {
            for (int k = i + 1; k < j + 1; k++)
            {
                positions[i].XOffset -= positions[k].XAdvance;
                positions[i].YOffset -= positions[k].YAdvance;
            }
        }
    }
}
