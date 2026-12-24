namespace CushtyUI.Text.Fonts;

/// <summary>
/// A rearrangement subtable's transitions, RearrangementSubtable::driver_context_t (Follows HarfBuzz 14.1.0's
/// src/hb-aat-layout-morx-table.hh, Old MIT License): marks the first and last glyph of a run and moves up to two
/// glyphs from each end to the other, as the verb says.
/// </summary>
internal struct RearrangementTransitions : IAatTransitions
{
    private const int MarkFirst = 0x8000;
    private const int MarkLast = 0x2000;
    private const int Verb = 0x000F;
    private const int MaxContextLength = 64;

    private int _start;
    private int _end;

    public static bool InPlace => true;

    // Two nibbles per verb, for the start side and the end side: move that many to the other side, 3 for two
    // flipped.
    private static ReadOnlySpan<byte> Moves =>
    [
        0x00, 0x10, 0x01, 0x11, 0x20, 0x30, 0x02, 0x03, 0x12, 0x13, 0x21, 0x31, 0x22, 0x32, 0x23, 0x33,
    ];

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        int flags = machine.Flags[entry];
        if ((flags & MarkFirst) != 0)
        {
            _start = buffer.Index;
        }

        if ((flags & MarkLast) != 0)
        {
            _end = Math.Min(buffer.Index + 1, buffer.Length);
        }

        if ((flags & Verb) == 0 || _start >= _end)
        {
            return;
        }

        int move = Moves[flags & Verb];
        int left = Math.Min(2, move >> 4);
        int right = Math.Min(2, move & 0x0F);
        bool flipLeft = move >> 4 == 3;
        bool flipRight = (move & 0x0F) == 3;
        int length = _end - _start;
        if (length < left + right || length > MaxContextLength)
        {
            return;
        }

        buffer.MergeClusters(_start, Math.Min(buffer.Index + 1, buffer.Length));
        buffer.MergeClusters(_start, _end);
        GlyphInfo[] info = buffer.Info;
        Span<GlyphInfo> saved = stackalloc GlyphInfo[4];
        info.AsSpan(_start, left).CopyTo(saved);
        info.AsSpan(_end - right, right).CopyTo(saved[2..]);
        if (left != right)
        {
            Array.Copy(info, _start + left, info, _start + right, length - left - right);
        }

        saved.Slice(2, right).CopyTo(info.AsSpan(_start));
        saved[..left].CopyTo(info.AsSpan(_end - left));
        if (flipLeft)
        {
            (info[_end - 1], info[_end - 2]) = (info[_end - 2], info[_end - 1]);
        }

        if (flipRight)
        {
            (info[_start], info[_start + 1]) = (info[_start + 1], info[_start]);
        }
    }
}

/// <summary>
/// A contextual subtable's transitions, ContextualSubtable::driver_context_t: substitutes the marked glyph and the
/// current one each by a lookup the entry names.
/// </summary>
internal struct ContextualTransitions(long substitutions) : IAatTransitions
{
    private const int SetMark = 0x8000;
    private const int None = 0xFFFF;

    private bool _markSet;
    private int _mark;

    public static bool InPlace => true;

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        // CoreText applies neither substitution at the end of the text where no mark was set.
        if (buffer.Index == buffer.Length && !_markSet)
        {
            return;
        }

        int markIndex = machine.First[entry];
        if (markIndex != None && _mark < buffer.Length)
        {
            int value = Substitution(ref context, markIndex, buffer.Info[_mark].Codepoint);
            if (value >= 0)
            {
                buffer.UnsafeToBreak(_mark, Math.Min(buffer.Index + 1, buffer.Length));
                context.ReplaceGlyphInPlace(_mark, OpenType.U16(context.Table, value));
            }
        }

        int currentIndex = machine.Second[entry];
        int current = Math.Min(buffer.Index, buffer.Length - 1);
        if (currentIndex != None)
        {
            int value = Substitution(ref context, currentIndex, buffer.Info[current].Codepoint);
            if (value >= 0)
            {
                context.ReplaceGlyphInPlace(current, OpenType.U16(context.Table, value));
            }
        }

        if ((machine.Flags[entry] & SetMark) != 0)
        {
            _markSet = true;
            _mark = buffer.Index;
        }
    }

    // The value position the lookup at list index <paramref name="index"/> gives the glyph, -1 for none.
    private readonly int Substitution(ref AatApplyContext context, int index, uint glyph)
    {
        ReadOnlySpan<byte> table = context.Table;
        long lookup = substitutions + OpenType.U32(table, (int)substitutions + (index * 4));
        if (lookup > int.MaxValue)
        {
            return -1;
        }

        return AatLookup.ValuePosition(table, (int)lookup, glyph, context.Font.GlyphCount, 2);
    }
}

/// <summary>
/// A ligature subtable's transitions, LigatureSubtable::driver_context_t: glyphs pushed as components, then
/// actions that pop them, sum their component values and store ligatures, deleting the components after the first.
/// </summary>
internal struct LigatureTransitions(long actions, long components, long ligatures, int[] positions)
    : IAatTransitions
{
    private const int SetComponent = 0x8000;
    private const int PerformAction = 0x2000;
    private const uint ActionLast = 0x80000000;
    private const uint ActionStore = 0x40000000;
    private const uint ActionOffset = 0x3FFFFFFF;
    private const int MaxContextLength = 64;

    private uint _matchLength;

    public static bool InPlace => false;

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        int flags = machine.Flags[entry];
        if ((flags & SetComponent) != 0)
        {
            // Never the same position twice, where DontAdvance came back to it.
            if (_matchLength != 0 && positions[(_matchLength - 1) % MaxContextLength] == buffer.OutLength)
            {
                _matchLength--;
            }

            positions[_matchLength++ % MaxContextLength] = buffer.OutLength;
        }

        if ((flags & PerformAction) == 0)
        {
            return;
        }

        int end = buffer.OutLength;
        if (_matchLength == 0 || buffer.Index >= buffer.Length)
        {
            return;
        }

        if (Perform(ref context, machine.First[entry]))
        {
            buffer.MoveTo(end);
        }
    }

    // The action list from index <paramref name="actionIndex"/>; false where a move failed and the buffer is left.
    private bool Perform(ref AatApplyContext context, uint actionIndex)
    {
        ShapingBuffer buffer = context.Buffer;
        ReadOnlySpan<byte> table = context.Table;
        AatRange range = context.Range;
        uint cursor = _matchLength;
        long action = actions + ((long)actionIndex * 4);
        uint ligatureIndex = 0;
        uint value;
        do
        {
            if (cursor == 0)
            {
                // The stack ran out: it is cleared.
                _matchLength = 0;
                return true;
            }

            if (!buffer.MoveTo(positions[--cursor % MaxContextLength]))
            {
                return false;
            }

            if (!range.Contains(action, 4))
            {
                return true;
            }

            value = OpenType.U32(table, (int)action);
            uint offset = value & ActionOffset;
            if ((offset & 0x20000000) != 0)
            {
                offset |= 0xC0000000;
            }

            uint componentIndex = buffer.Info[buffer.Index].Codepoint + offset;
            long component = components + ((long)componentIndex * 2);
            if (!range.Contains(component, 2))
            {
                return true;
            }

            ligatureIndex += OpenType.U16(table, (int)component);
            if ((value & (ActionStore | ActionLast)) != 0)
            {
                long ligature = ligatures + ((long)ligatureIndex * 2);
                if (!range.Contains(ligature, 2))
                {
                    return true;
                }

                if (!context.ReplaceGlyph(OpenType.U16(table, (int)ligature)))
                {
                    return false;
                }

                int ligatureEnd = positions[(_matchLength - 1) % MaxContextLength] + 1;
                while (_matchLength - 1 > cursor)
                {
                    if (!buffer.MoveTo(positions[--_matchLength % MaxContextLength]) || !context.DeleteGlyph())
                    {
                        return false;
                    }
                }

                if (!buffer.MoveTo(ligatureEnd))
                {
                    return false;
                }

                buffer.MergeOutClusters(positions[cursor % MaxContextLength], buffer.OutLength);
            }

            action += 4;
        }
        while ((value & ActionLast) == 0);

        return true;
    }
}

/// <summary>
/// An insertion subtable's transitions, InsertionSubtable::driver_context_t: glyphs from the table inserted before
/// or after the marked glyph and the current one.
/// </summary>
internal struct InsertionTransitions(long glyphs) : IAatTransitions
{
    private const int SetMark = 0x8000;
    private const int CurrentInsertBefore = 0x0800;
    private const int MarkedInsertBefore = 0x0400;
    private const int CurrentInsertCount = 0x03E0;
    private const int MarkedInsertCount = 0x001F;
    private const int None = 0xFFFF;

    private int _mark;

    public static bool InPlace => false;

    public void Transition(ref AatApplyContext context, AatStateMachine machine, int entry)
    {
        ShapingBuffer buffer = context.Buffer;
        int flags = machine.Flags[entry];
        int markLocation = buffer.OutLength;
        int markedIndex = machine.Second[entry];
        if (markedIndex != None)
        {
            int count = flags & MarkedInsertCount;
            buffer.MaxOperations -= count;
            if (buffer.MaxOperations <= 0)
            {
                return;
            }

            long start = glyphs + ((long)markedIndex * 2);
            if (!context.Range.Contains(start, count * 2L))
            {
                count = 0;
            }

            bool before = (flags & MarkedInsertBefore) != 0;
            int end = buffer.OutLength;
            if (!buffer.MoveTo(_mark) || !Insert(ref context, start, count, before))
            {
                return;
            }

            if (!buffer.MoveTo(end + count))
            {
                return;
            }

            buffer.UnsafeToBreakFromOutbuffer(_mark, Math.Min(buffer.Index + 1, buffer.Length));
        }

        if ((flags & SetMark) != 0)
        {
            _mark = markLocation;
        }

        int currentIndex = machine.First[entry];
        if (currentIndex != None)
        {
            int count = (flags & CurrentInsertCount) >> 5;
            buffer.MaxOperations -= count;
            if (buffer.MaxOperations <= 0)
            {
                return;
            }

            long start = glyphs + ((long)currentIndex * 2);
            if (!context.Range.Contains(start, count * 2L))
            {
                count = 0;
            }

            bool before = (flags & CurrentInsertBefore) != 0;
            int end = buffer.OutLength;
            if (!Insert(ref context, start, count, before))
            {
                return;
            }

            // DontAdvance leaves the inserted glyphs to be seen next; otherwise the machine goes on after them.
            buffer.MoveTo((flags & AatStateMachine.DontAdvance) != 0 ? end : end + count);
        }
    }

    // The glyph where it stands, unless the glyphs go before it, then the glyphs.
    private static bool Insert(ref AatApplyContext context, long start, int count, bool before)
    {
        ShapingBuffer buffer = context.Buffer;
        bool copy = buffer.Index < buffer.Length && !before;
        if (copy && !buffer.OutputInfo(buffer.Info[buffer.Index]))
        {
            return false;
        }

        if (!context.OutputGlyphs(count, (int)Math.Min(start, int.MaxValue)))
        {
            return false;
        }

        if (copy)
        {
            buffer.SkipGlyph();
        }

        return true;
    }
}
