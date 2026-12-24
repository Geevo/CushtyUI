using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>One kerx subtable, decoded when the table is loaded.</summary>
internal sealed class KerxSubtable
{
    public const uint Vertical = 0x80000000;
    public const uint CrossStream = 0x40000000;
    public const uint Backwards = 0x10000000;

    public int Format { get; init; }

    public uint Coverage { get; init; }

    public uint TupleCount { get; init; }

    public int Start { get; init; }

    /// <summary>What run-time checks of its data may reach: the subtable, or the whole table for the last.</summary>
    public AatRange Range { get; init; }

    public AatStateMachine? Machine { get; init; }

    /// <summary>The glyphs a pair can start with, or a state machine start on.</summary>
    public AatGlyphSet FirstGlyphs { get; } = new();

    /// <summary>The glyphs a pair can end with.</summary>
    public AatGlyphSet SecondGlyphs { get; } = new();

    /// <summary>Format 2's left classes, format 6's row table, format 1's actions, format 4's anchor data.</summary>
    public long First { get; init; }

    /// <summary>Format 2's right class table, format 6's column table.</summary>
    public long Second { get; init; }

    /// <summary>The kerning values of formats 2 and 6.</summary>
    public long Values { get; init; }

    /// <summary>Format 6's tuple values.</summary>
    public long Vector { get; init; }

    /// <summary>Format 0's pair count, format 4's action type, format 6's flags.</summary>
    public uint Count { get; init; }

    public bool IsCrossStream => (Coverage & CrossStream) != 0;
}

/// <summary>
/// The extended kerning table, kerx (Follows HarfBuzz 14.1.0's src/hb-aat-layout-kerx-table.hh and src/hb-kern.hh,
/// Old MIT License): kerning by pairs (format 0), class pairs (2) and index arrays (6), and state machines that kern
/// a stack of glyphs (1) or attach marks by anchors (4). Sanitized as HarfBuzz sanitizes it when loaded.
/// </summary>
internal sealed class ExtendedKerning
{
    private const uint Tag = 0x6B657278;
    private const int HeaderSize = 12;
    private const uint ValuesAreLong = 1;

    private readonly ReadOnlyMemory<byte> _table;

    private ExtendedKerning(ReadOnlyMemory<byte> table, KerxSubtable[] subtables)
    {
        _table = table;
        Subtables = subtables;
    }

    public static ExtendedKerning Empty { get; } = new(ReadOnlyMemory<byte>.Empty, []);

    public KerxSubtable[] Subtables { get; }

    /// <summary>Whether the font has a kerx table HarfBuzz would apply, hb_aat_layout_has_positioning.</summary>
    public bool HasData => !_table.IsEmpty;

    public ReadOnlySpan<byte> Data => _table.Span;

    public static ExtendedKerning Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount)
    {
        ReadOnlyMemory<byte> table = AatTables.Find(file, directory, Tag);
        if (table.IsEmpty)
        {
            return Empty;
        }

        var sanitizer = new AatSanitizer(table.Span, glyphCount);
        KerxSubtable[]? subtables = Sanitize(ref sanitizer);
        return subtables is null ? Empty : new ExtendedKerning(table, subtables);
    }

    private static KerxSubtable[]? Sanitize(ref AatSanitizer sanitizer)
    {
        uint version = sanitizer.U16(0);
        if (!sanitizer.CheckStruct(0, 2) || version < 2 || !sanitizer.CheckStruct(4, 4))
        {
            return null;
        }

        long tableEnd = sanitizer.End;
        uint count = sanitizer.U32(4);
        var subtables = new List<KerxSubtable>();
        long subtable = 8;
        for (uint i = 0; i < count; i++)
        {
            if (!sanitizer.CheckStruct(subtable, HeaderSize))
            {
                return null;
            }

            // The last subtable's length is not trusted: it may run to the end of the table.
            if (i == count - 1)
            {
                sanitizer.ResetObject(tableEnd);
            }
            else
            {
                sanitizer.SetObject(subtable, sanitizer.U32(subtable), tableEnd);
            }

            var range = new AatRange(sanitizer.Start, sanitizer.End);
            KerxSubtable? loaded = SanitizeSubtable(ref sanitizer, subtable, range);
            sanitizer.ResetObject(tableEnd);
            if (loaded is null)
            {
                return null;
            }

            subtables.Add(loaded);
            subtable += sanitizer.U32(subtable);
        }

        if (version >= 3 && !AatTables.SanitizeGlyphCoverage(ref sanitizer, subtable, count))
        {
            return null;
        }

        return [.. subtables];
    }

    private static KerxSubtable? SanitizeSubtable(ref AatSanitizer sanitizer, long subtable, AatRange range)
    {
        uint length = sanitizer.U32(subtable);
        if (!sanitizer.CheckStruct(subtable, HeaderSize) || length < HeaderSize ||
            !sanitizer.CheckRange(subtable, length))
        {
            return null;
        }

        uint coverage = sanitizer.U32(subtable + 4);
        uint tupleCount = sanitizer.U32(subtable + 8);
        int format = (int)(coverage & 0xFF);
        int start = (int)subtable;
        long body = subtable + HeaderSize;
        ReadOnlySpan<byte> data = sanitizer.Data;
        int glyphCount = sanitizer.GlyphCount;
        KerxSubtable loaded;
        switch (format)
        {
            case 0:
                {
                    uint pairs = sanitizer.U32(body);
                    if (!sanitizer.CheckStruct(body, 16) || !sanitizer.CheckArray(body + 16, pairs, 6))
                    {
                        return null;
                    }

                    loaded = new KerxSubtable
                    {
                        Format = format,
                        Coverage = coverage,
                        TupleCount = tupleCount,
                        Start = start,
                        Range = range,
                        Count = pairs,
                    };
                    for (uint i = 0; i < pairs; i++)
                    {
                        int pair = (int)(body + 16 + (i * 6));
                        loaded.FirstGlyphs.Add(OpenType.U16(data, pair));
                        loaded.SecondGlyphs.Add(OpenType.U16(data, pair + 2));
                    }

                    break;
                }

            case 1:
                {
                    AatStateMachine? machine = sanitizer.CheckStruct(subtable, HeaderSize + 20)
                        ? AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.KerningStack)
                        : null;
                    if (machine is null)
                    {
                        return null;
                    }

                    loaded = new KerxSubtable
                    {
                        Format = format,
                        Coverage = coverage,
                        TupleCount = tupleCount,
                        Start = start,
                        Range = range,
                        Machine = machine,
                        First = body + sanitizer.U32(body + 16),
                    };
                    machine.CollectInitialGlyphs(data, glyphCount, loaded.FirstGlyphs);
                    break;
                }

            case 2:
                {
                    long left = subtable + sanitizer.U32(subtable + 16);
                    long right = subtable + sanitizer.U32(subtable + 20);
                    uint values = sanitizer.U32(subtable + 24);
                    if (!sanitizer.CheckStruct(subtable, HeaderSize + 16) || !sanitizer.CheckStruct(subtable + 16, 4) ||
                        !AatLookup.Sanitize(ref sanitizer, left, 2) || !sanitizer.CheckStruct(subtable + 20, 4) ||
                        !AatLookup.Sanitize(ref sanitizer, right, 2) || !sanitizer.CheckRange(subtable, values))
                    {
                        return null;
                    }

                    loaded = new KerxSubtable
                    {
                        Format = format,
                        Coverage = coverage,
                        TupleCount = tupleCount,
                        Start = start,
                        Range = range,
                        First = left,
                        Second = right,
                        Values = subtable + values,
                    };
                    AatLookup.CollectGlyphs(data, (int)left, glyphCount, loaded.FirstGlyphs);
                    AatLookup.CollectGlyphs(data, (int)right, glyphCount, loaded.SecondGlyphs);
                    break;
                }

            case 4:
                {
                    AatStateMachine? machine = sanitizer.CheckStruct(subtable, HeaderSize + 20)
                        ? AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.KerningAnchors)
                        : null;
                    if (machine is null)
                    {
                        return null;
                    }

                    uint flags = sanitizer.U32(body + 16);
                    loaded = new KerxSubtable
                    {
                        Format = format,
                        Coverage = coverage,
                        TupleCount = tupleCount,
                        Start = start,
                        Range = range,
                        Machine = machine,
                        First = body + (flags & 0x00FFFFFF),
                        Count = flags >> 30,
                    };
                    machine.CollectInitialGlyphs(data, glyphCount, loaded.FirstGlyphs);
                    break;
                }

            case 6:
                {
                    uint flags = sanitizer.U32(body);
                    uint valueSize = (flags & ValuesAreLong) != 0 ? 4u : 2u;
                    long rows = subtable + sanitizer.U32(body + 8);
                    long columns = subtable + sanitizer.U32(body + 12);
                    uint values = sanitizer.U32(body + 16);
                    uint vector = sanitizer.U32(body + 20);
                    if (!sanitizer.CheckStruct(subtable, HeaderSize + 24) || !sanitizer.CheckStruct(body + 8, 4) ||
                        !AatLookup.Sanitize(ref sanitizer, rows, valueSize) || !sanitizer.CheckStruct(body + 12, 4) ||
                        !AatLookup.Sanitize(ref sanitizer, columns, valueSize) ||
                        !sanitizer.CheckRange(subtable, values) ||
                        (tupleCount != 0 && !sanitizer.CheckRange(subtable, vector)))
                    {
                        return null;
                    }

                    loaded = new KerxSubtable
                    {
                        Format = format,
                        Coverage = coverage,
                        TupleCount = tupleCount,
                        Start = start,
                        Range = range,
                        First = rows,
                        Second = columns,
                        Values = subtable + values,
                        Vector = subtable + vector,
                        Count = flags,
                    };
                    AatLookup.CollectGlyphs(data, (int)rows, glyphCount, loaded.FirstGlyphs);
                    AatLookup.CollectGlyphs(data, (int)columns, glyphCount, loaded.SecondGlyphs);
                    break;
                }

            default:
                loaded = new KerxSubtable
                {
                    Format = format,
                    Coverage = coverage,
                    TupleCount = tupleCount,
                    Start = start,
                    Range = range,
                };
                break;
        }

        return loaded;
    }

    /// <summary>
    /// Applies the subtables that suit the buffer's direction, KerxTable::apply: pairs kerned, glyphs kerned from a
    /// stack, marks attached by anchors.
    /// </summary>
    public void Apply(ShapePlan plan, ShapingFont font, ShapingBuffer buffer, AnchorTable anchors)
    {
        var context = new AatApplyContext(font, buffer, _table.Span);
        if (buffer.Length >= 4)
        {
            AatBufferGlyphs glyphs = buffer.AatGlyphs ??= new AatBufferGlyphs();
            glyphs.Reset(buffer);
            context.BufferGlyphs = glyphs;
        }

        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        bool backward = ShapingBuffer.IsBackward(buffer.Direction);
        bool seenCrossStream = false;
        foreach (KerxSubtable subtable in Subtables)
        {
            if (horizontal != ((subtable.Coverage & KerxSubtable.Vertical) == 0) ||
                !context.BufferIntersects(subtable.FirstGlyphs))
            {
                continue;
            }

            bool reverse = ((subtable.Coverage & KerxSubtable.Backwards) != 0) != backward;
            if (!seenCrossStream && subtable.IsCrossStream)
            {
                // All glyphs attached in a chain, with no flag that attachments need resolving: the chain alone
                // needs none.
                seenCrossStream = true;
                short chain = ShapingBuffer.IsForward(buffer.Direction) ? (short)-1 : (short)1;
                GlyphPosition[] positions = buffer.Pos;
                for (int i = 0; i < buffer.Length; i++)
                {
                    positions[i].AttachType = AttachTypes.Cursive;
                    positions[i].AttachChain = chain;
                }
            }

            if (reverse != context.BufferIsReversed)
            {
                context.ReverseBuffer();
            }

            context.Range = subtable.Range;
            ApplySubtable(ref context, plan, subtable, anchors);
        }

        if (context.BufferIsReversed)
        {
            context.ReverseBuffer();
        }
    }

    private static void ApplySubtable(ref AatApplyContext context, ShapePlan plan, KerxSubtable subtable,
        AnchorTable anchors)
    {
        switch (subtable.Format)
        {
            case 0:
            case 2:
            case 6:
                if (plan.RequestedKerning && (subtable.Coverage & KerxSubtable.Backwards) == 0)
                {
                    KernPairs(ref context, plan.KernMask, subtable);
                }

                break;

            case 1:
                if (plan.RequestedKerning || subtable.IsCrossStream)
                {
                    var transitions = new KerningStackTransitions(subtable, plan.KernMask,
                        context.Buffer.MatchPositions);
                    AatDriver.Drive(ref context, subtable.Machine!, ref transitions);
                }

                break;

            case 4:
                {
                    var transitions = new KerningAnchorTransitions(subtable, anchors);
                    AatDriver.Drive(ref context, subtable.Machine!, ref transitions);
                    break;
                }

            default:
                break;
        }
    }

    // hb_kern_machine_t::kern: each pair of glyphs the kern mask is on, marks skipped.
    private static void KernPairs(ref AatApplyContext context, uint kernMask, KerxSubtable subtable)
    {
        ShapingBuffer buffer = context.Buffer;
        ShapingFont font = context.Font;
        ReadOnlySpan<byte> table = context.Table;
        var apply = new ApplyContext(table, font, buffer, isPositioning: true);
        apply.SetLookupMask(kernMask);
        apply.SetLookupProps(LookupFlags.IgnoreMarks);
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        bool crossStream = subtable.IsCrossStream;
        int count = buffer.Length;
        GlyphInfo[] info = buffer.Info;
        GlyphPosition[] positions = buffer.Pos;
        int index = 0;
        while (index < count)
        {
            if ((info[index].Mask & kernMask) == 0)
            {
                index++;
                continue;
            }

            apply.Input.ResetFast(index);
            if (!apply.Input.Next(ref apply, out _))
            {
                index++;
                continue;
            }

            int first = index;
            int second = apply.Input.Index;
            uint left = info[first].Codepoint;
            uint right = info[second].Codepoint;
            int kern = subtable.FirstGlyphs.Contains(left) && subtable.SecondGlyphs.Contains(right)
                ? Kerning(ref context, subtable, left, right)
                : 0;
            if (kern != 0)
            {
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

            index = apply.Input.Index;
        }
    }

    // get_kerning of formats 0, 2 and 6.
    private static int Kerning(ref AatApplyContext context, KerxSubtable subtable, uint left, uint right)
    {
        ReadOnlySpan<byte> table = context.Table;
        int glyphCount = context.Font.GlyphCount;
        switch (subtable.Format)
        {
            case 0:
                {
                    int value = PairValue(table, subtable.Start + HeaderSize + 16, subtable.Count, left, right);
                    return TupleKern(ref context, value, subtable.TupleCount, subtable.Start);
                }

            case 2:
                {
                    uint leftClass = AatLookup.TryGetValue(table, (int)subtable.First, left, glyphCount, 2,
                        out uint found) ? found : 0;
                    uint rightClass = AatLookup.TryGetValue(table, (int)subtable.Second, right, glyphCount, 2,
                        out found) ? found : 0;
                    long value = subtable.Values + ((long)(leftClass + rightClass) * 2);
                    if (!context.Range.Contains(value, 2))
                    {
                        return 0;
                    }

                    int kern = OpenType.S16(table, (int)value);
                    return TupleKern(ref context, kern, subtable.TupleCount, subtable.Start);
                }

            case 6:
                {
                    bool isLong = (subtable.Count & ValuesAreLong) != 0;
                    int size = isLong ? 4 : 2;
                    uint row = AatLookup.ValueOrZero(table, (int)subtable.First, left, glyphCount, size);
                    uint column = AatLookup.ValueOrZero(table, (int)subtable.Second, right, glyphCount, size);
                    uint offset = row + column;
                    if (isLong && (offset < row || offset > uint.MaxValue / 4))
                    {
                        return 0;
                    }

                    long value = subtable.Values + (offset * size);
                    if (!context.Range.Contains(value, size))
                    {
                        return 0;
                    }

                    int kern = isLong ? (int)OpenType.U32(table, (int)value) : OpenType.S16(table, (int)value);
                    return TupleKern(ref context, kern, subtable.TupleCount, subtable.Vector);
                }

            default:
                return 0;
        }
    }

    // KerxSubTableFormat0's pairs searched for the pair, 0 where it is not there.
    private static int PairValue(ReadOnlySpan<byte> table, int pairs, uint count, uint left, uint right)
    {
        // The pair as one number, left glyph above right, as the pairs are sorted; a glyph past 16 bits is in none.
        if ((left | right) > 0xFFFF)
        {
            return 0;
        }

        uint key = (left << 16) | right;
        int min = 0;
        int max = (int)Math.Min(count, int.MaxValue) - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int pair = pairs + (middle * 6);
            uint pairKey = OpenType.U32(table, pair);
            if (key < pairKey)
            {
                max = middle - 1;
            }
            else if (key > pairKey)
            {
                min = middle + 1;
            }
            else
            {
                return OpenType.S16(table, pair + 4);
            }
        }

        return 0;
    }

    // kerxTupleKern: with tuples, the value is the offset of the first from the base.
    private static int TupleKern(ref AatApplyContext context, int value, uint tupleCount, long baseOffset)
    {
        if (tupleCount == 0)
        {
            return value;
        }

        long position = baseOffset + (uint)value;
        if (!context.Range.Contains(position, tupleCount * 2L))
        {
            return 0;
        }

        return OpenType.S16(context.Table, (int)position);
    }
}

/// <summary>
/// A format 1 kerx subtable's transitions, KerxSubTableFormat1::driver_context_t: glyphs pushed on a stack of
/// eight, then kerned by a list of values popped against them.
/// </summary>
internal struct KerningStackTransitions(KerxSubtable subtable, uint kernMask, int[] stack) : IAatTransitions
{
    private const int Push = 0x8000;
    private const int Reset = 0x2000;
    private const int StackSize = 8;

    private int _depth;

    public static bool InPlace => true;

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        int flags = machine.Flags[entry];
        if ((flags & Reset) != 0)
        {
            _depth = 0;
        }

        if ((flags & Push) != 0)
        {
            if (_depth < StackSize)
            {
                stack[_depth++] = buffer.Index;
            }
            else
            {
                _depth = 0;
            }
        }

        int actionIndex = machine.First[entry];
        if (actionIndex == 0xFFFF || _depth == 0)
        {
            return;
        }

        uint tupleCount = Math.Max(1u, subtable.TupleCount);
        long actions = subtable.First + ((actionIndex / 2) * 2L);
        ulong length = (ulong)_depth * tupleCount;
        if (length > uint.MaxValue || length * 2 > uint.MaxValue || !context.Range.Contains(actions, (long)length * 2))
        {
            _depth = 0;
            return;
        }

        ReadOnlySpan<byte> table = context.Table;
        ShapingFont font = context.Font;
        bool horizontal = ShapingBuffer.IsHorizontal(buffer.Direction);
        bool crossStream = subtable.IsCrossStream;
        bool last = false;
        while (!last && _depth > 0)
        {
            int index = stack[--_depth];
            int value = OpenType.S16(table, (int)actions);
            actions += tupleCount * 2L;
            if (index >= buffer.Length)
            {
                continue;
            }

            // The list ends at an odd value.
            last = (value & 1) != 0;
            value &= ~1;
            ref GlyphPosition position = ref buffer.Pos[index];
            if (crossStream)
            {
                if (value == -0x8000)
                {
                    position.AttachType = 0;
                    position.AttachChain = 0;
                    if (horizontal)
                    {
                        position.YOffset = 0;
                    }
                    else
                    {
                        position.XOffset = 0;
                    }
                }
                else if (position.AttachType != 0)
                {
                    if (horizontal)
                    {
                        position.YOffset += font.ScaleUnitsY(value);
                    }
                    else
                    {
                        position.XOffset += font.ScaleUnitsX(value);
                    }

                    buffer.Scratch |= ScratchFlags.HasGposAttachment;
                }
            }
            else if ((buffer.Info[index].Mask & kernMask) != 0)
            {
                if (horizontal)
                {
                    int scaled = font.ScaleUnitsX(value);
                    position.XAdvance += scaled;
                    position.XOffset += scaled;
                }
                else
                {
                    position.YAdvance += font.ScaleUnitsY(value);
                    position.YOffset += font.ScaleUnitsY(value);
                }
            }
        }
    }
}

/// <summary>
/// A format 4 kerx subtable's transitions, KerxSubTableFormat4::driver_context_t: a mark attached to the marked
/// glyph by anchor points from ankr, or by coordinates in the subtable.
/// </summary>
internal struct KerningAnchorTransitions(KerxSubtable subtable, AnchorTable anchors) : IAatTransitions
{
    private const int Mark = 0x8000;
    private const uint ControlPoints = 0;
    private const uint AnchorPoints = 1;
    private const uint Coordinates = 2;

    private bool _markSet;
    private int _mark;

    public static bool InPlace => true;

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        int actionIndex = machine.First[entry];
        if (_markSet && actionIndex != 0xFFFF && buffer.Index < buffer.Length && !Attach(ref context, actionIndex))
        {
            return;
        }

        if ((machine.Flags[entry] & Mark) != 0)
        {
            _markSet = true;
            _mark = buffer.Index;
        }
    }

    // The current glyph attached to the mark; false where the action stops the transition short.
    private readonly bool Attach(ref AatApplyContext context, int actionIndex)
    {
        ShapingBuffer buffer = context.Buffer;
        ShapingFont font = context.Font;
        ReadOnlySpan<byte> table = context.Table;
        ref GlyphPosition position = ref buffer.Pos[buffer.Index];
        switch (subtable.Count)
        {
            case ControlPoints:
                // The points of glyph outlines, which the reference's font functions do not give: the action is
                // checked and does nothing.
                return false;

            case AnchorPoints:
                {
                    long action = subtable.First + (actionIndex * 4L);
                    if (!context.Range.Contains(action, 4))
                    {
                        return false;
                    }

                    (int markX, int markY) = anchors.Get(buffer.Info[_mark].Codepoint, OpenType.U16(table, (int)action),
                        font.GlyphCount);
                    (int currentX, int currentY) = anchors.Get(buffer.Info[buffer.Index].Codepoint,
                        OpenType.U16(table, (int)action + 2), font.GlyphCount);
                    position.XOffset = font.ScaleUnitsX(markX) - font.ScaleUnitsX(currentX);
                    position.YOffset = font.ScaleUnitsY(markY) - font.ScaleUnitsY(currentY);
                    break;
                }

            case Coordinates:
                {
                    long action = subtable.First + (actionIndex * 8L);
                    if (!context.Range.Contains(action, 8))
                    {
                        return false;
                    }

                    int at = (int)action;
                    position.XOffset = font.ScaleUnitsX(OpenType.S16(table, at)) -
                        font.ScaleUnitsX(OpenType.S16(table, at + 4));
                    position.YOffset = font.ScaleUnitsY(OpenType.S16(table, at + 2)) -
                        font.ScaleUnitsY(OpenType.S16(table, at + 6));
                    break;
                }

            default:
                break;
        }

        int chain = _mark - buffer.Index;
        position.AttachType = AttachTypes.Mark;
        position.AttachChain = (short)(context.BufferIsReversed ? -chain : chain);
        buffer.Scratch |= ScratchFlags.HasGposAttachment;
        return true;
    }
}
