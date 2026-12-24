namespace CushtyUI.Text.Fonts;

/// <summary>The subtable flags a chain has over a range of clusters, hb_aat_map_t::range_flags_t.</summary>
internal readonly record struct AatRangeFlags(uint Flags, uint ClusterFirst, uint ClusterLast);

/// <summary>
/// What applying an AAT table carries from subtable to subtable, hb_aat_apply_context_t (Follows HarfBuzz 14.1.0's
/// src/hb-aat-layout-common.hh, Old MIT License): the buffer, the chain's flags by cluster range, whether the buffer
/// is reversed, and the glyph edits that mark what morx deletes and give new glyphs their GDEF class.
/// </summary>
internal ref struct AatApplyContext
{
    public AatApplyContext(ShapingFont font, ShapingBuffer buffer, ReadOnlySpan<byte> table)
    {
        Font = font;
        Buffer = buffer;
        Table = table;
        Definitions = font.Definitions;
        HasGlyphClasses = font.Definitions.HasGlyphClasses;
        Range = new AatRange(0, table.Length);
        Ranges = [];
    }

    public ShapingFont Font { get; }

    public ShapingBuffer Buffer { get; }

    /// <summary>The table being applied, which offsets are into.</summary>
    public ReadOnlySpan<byte> Table { get; }

    public GlyphDefinitions Definitions { get; }

    public bool HasGlyphClasses { get; }

    /// <summary>What run-time checks of the table's data allow, the sanitizer's range.</summary>
    public AatRange Range { get; set; }

    /// <summary>The chain's flags by cluster range.</summary>
    public ReadOnlySpan<AatRangeFlags> Ranges { get; set; }

    /// <summary>The flags of the subtable being applied.</summary>
    public uint SubtableFlags { get; set; }

    public bool BufferIsReversed { get; private set; }

    /// <summary>
    /// The glyphs the buffer has held since the table began, where it began with four or more: a subtable is
    /// skipped where none of them can start it. Null where the buffer itself is searched.
    /// </summary>
    public AatBufferGlyphs? BufferGlyphs { get; set; }

    /// <summary>buffer_intersects_machine: whether a glyph of the buffer is one the subtable starts on.</summary>
    public readonly bool BufferIntersects(AatGlyphSet glyphs)
    {
        if (BufferGlyphs is { } seen)
        {
            return seen.Intersects(glyphs);
        }

        ShapingBuffer buffer = Buffer;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (glyphs.Contains(buffer.Info[i].Codepoint))
            {
                return true;
            }
        }

        return false;
    }

    public void ReverseBuffer()
    {
        Buffer.Reverse();
        BufferIsReversed = !BufferIsReversed;
    }

    /// <summary>
    /// Marks the current glyph deleted, _hb_glyph_info_set_aat_deleted, so that it goes once morx is done.
    /// </summary>
    private readonly void MarkDeleted(ref GlyphInfo info)
    {
        Buffer.Scratch |= ScratchFlags.Shaper0;
        info.SetGeneralCategory(GeneralCategories.Format);
        info.UnicodeProps |= UnicodeProperties.AatDeleted | UnicodeProperties.Hidden;
    }

    /// <summary>replace_glyph: the current glyph becomes <paramref name="glyph"/> in the output.</summary>
    public readonly bool ReplaceGlyph(uint glyph)
    {
        ShapingBuffer buffer = Buffer;
        if (buffer.Index < buffer.Length)
        {
            ref GlyphInfo current = ref buffer.Info[buffer.Index];
            if (glyph == AatLookup.DeletedGlyph)
            {
                MarkDeleted(ref current);
            }

            if (HasGlyphClasses)
            {
                current.GlyphProps = (ushort)Definitions.GlyphProps(glyph);
            }
        }
        else if (glyph == AatLookup.DeletedGlyph)
        {
            buffer.Scratch |= ScratchFlags.Shaper0;
        }

        BufferGlyphs?.Add(glyph);
        return buffer.ReplaceGlyph(glyph);
    }

    /// <summary>delete_glyph: the current glyph is marked deleted and output as the deleted glyph.</summary>
    public readonly bool DeleteGlyph()
    {
        ShapingBuffer buffer = Buffer;
        buffer.Scratch |= ScratchFlags.Shaper0;
        if (buffer.Index < buffer.Length)
        {
            MarkDeleted(ref buffer.Info[buffer.Index]);
        }

        return buffer.ReplaceGlyph(AatLookup.DeletedGlyph);
    }

    /// <summary>output_glyphs: glyphs from the table output before the current one.</summary>
    public readonly bool OutputGlyphs(int count, int glyphs)
    {
        ShapingBuffer buffer = Buffer;
        ReadOnlySpan<byte> table = Table;
        for (int i = 0; i < count; i++)
        {
            uint glyph = OpenType.U16(table, glyphs + (i * 2));
            BufferGlyphs?.Add(glyph);
            if (glyph == AatLookup.DeletedGlyph)
            {
                buffer.Scratch |= ScratchFlags.Shaper0;
                if (buffer.Index < buffer.Length)
                {
                    MarkDeleted(ref buffer.Info[buffer.Index]);
                }
            }
            else if (HasGlyphClasses && buffer.Index < buffer.Length)
            {
                buffer.Info[buffer.Index].GlyphProps = (ushort)Definitions.GlyphProps(glyph);
            }

            if (!buffer.OutputGlyph(glyph))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>replace_glyph_inplace: glyph <paramref name="index"/> becomes another where it stands.</summary>
    public readonly void ReplaceGlyphInPlace(int index, uint glyph)
    {
        ref GlyphInfo info = ref Buffer.Info[index];
        info.Codepoint = glyph;
        BufferGlyphs?.Add(glyph);
        if (HasGlyphClasses)
        {
            info.GlyphProps = (ushort)Definitions.GlyphProps(glyph);
        }
    }
}

/// <summary>
/// The glyphs a buffer has held while a table is applied, hb_aat_scratch_t's set: bits over all glyph ids, cleared
/// where they were set.
/// </summary>
internal sealed class AatBufferGlyphs
{
    private readonly ulong[] _bits = new ulong[2048];
    private int _low = int.MaxValue;
    private int _high = -1;

    /// <summary>Starts again with the buffer's glyphs, collect_codepoints.</summary>
    public void Reset(ShapingBuffer buffer)
    {
        if (_high >= _low)
        {
            Array.Clear(_bits, _low, _high - _low + 1);
        }

        _low = int.MaxValue;
        _high = -1;
        for (int i = 0; i < buffer.Length; i++)
        {
            Add(buffer.Info[i].Codepoint);
        }
    }

    public void Add(uint glyph)
    {
        uint word = glyph >> 6;
        if (word >= (uint)_bits.Length)
        {
            return;
        }

        _bits[word] |= 1UL << (int)(glyph & 63);
        _low = Math.Min(_low, (int)word);
        _high = Math.Max(_high, (int)word);
    }

    public bool Intersects(AatGlyphSet glyphs) => glyphs.Intersects(_bits, _low, _high);
}

/// <summary>What a subtable does on each transition of its state machine, the driver_context_t of each type.</summary>
internal interface IAatTransitions
{
    /// <summary>Whether the subtable edits the buffer where it stands rather than through an output.</summary>
    static abstract bool InPlace { get; }

    void Transition(ref AatApplyContext context, AatStateMachine machine, int entry);
}

/// <summary>
/// StateTableDriver::drive (Follows HarfBuzz 14.1.0's src/hb-aat-layout-common.hh, Old MIT License): runs a
/// subtable's state machine along the buffer, marking where it is not safe to break.
/// </summary>
internal static class AatDriver
{
    public static void Drive<TTransitions>(ref AatApplyContext context, AatStateMachine machine,
        ref TTransitions transitions)
        where TTransitions : struct, IAatTransitions
    {
        ShapingBuffer buffer = context.Buffer;
        ReadOnlySpan<byte> table = context.Table;
        if (!TTransitions.InPlace)
        {
            buffer.ClearOutput();
        }

        ReadOnlySpan<AatRangeFlags> ranges = context.Ranges;
        int lastRange = ranges.Length > 1 ? 0 : -1;
        bool[] actionable = machine.Actionable;
        ushort[] newStates = machine.NewState;
        ushort[] flags = machine.Flags;
        bool startSafeAtEnd = !actionable[machine.EntryIndex(AatStateMachine.StartOfText,
            AatStateMachine.EndOfTextClass)];
        int state = AatStateMachine.StartOfText;
        int klass = AatStateMachine.EndOfTextClass;
        bool classKnown = false;
        buffer.Index = 0;
        while (buffer.Successful)
        {
            if (!classKnown)
            {
                klass = ClassAt(machine, buffer, table);
            }

            classKnown = false;
            int entry = machine.EntryIndex(state, klass);
            int nextState = newStates[entry];
            bool advances = (flags[entry] & AatStateMachine.DontAdvance) == 0;
            if (lastRange >= 0)
            {
                int range = lastRange;
                if (buffer.Index < buffer.Length)
                {
                    uint cluster = buffer.Info[buffer.Index].Cluster;
                    while (cluster < ranges[range].ClusterFirst)
                    {
                        range--;
                    }

                    while (cluster > ranges[range].ClusterLast)
                    {
                        range++;
                    }

                    lastRange = range;
                }

                if ((ranges[range].Flags & context.SubtableFlags) == 0)
                {
                    if (buffer.Index == buffer.Length)
                    {
                        break;
                    }

                    state = AatStateMachine.StartOfText;
                    buffer.NextGlyph();
                    continue;
                }
            }
            else if (state == AatStateMachine.StartOfText && nextState == AatStateMachine.StartOfText &&
                startSafeAtEnd && !actionable[entry] && advances)
            {
                // Runs of glyphs that leave the start state as it is, with nothing to do, go fast while their class
                // stays the same.
                int oldClass = klass;
                do
                {
                    transitions.Transition(ref context, machine, entry);
                    if (buffer.Index == buffer.Length || !buffer.Successful)
                    {
                        break;
                    }

                    buffer.NextGlyph();
                    klass = ClassAt(machine, buffer, table);
                }
                while (klass == oldClass);

                if (buffer.Index == buffer.Length || !buffer.Successful)
                {
                    break;
                }

                classKnown = true;
                continue;
            }

            if (!IsSafeToBreak(machine, state, klass, entry) && buffer.BacktrackLength > 0 &&
                buffer.Index < buffer.Length)
            {
                buffer.UnsafeToBreakFromOutbuffer(buffer.BacktrackLength - 1, buffer.Index + 1);
            }

            transitions.Transition(ref context, machine, entry);
            state = nextState;
            if (buffer.Index == buffer.Length)
            {
                break;
            }

            if (advances || buffer.MaxOperations-- <= 0)
            {
                buffer.NextGlyph();
            }
        }

        if (!TTransitions.InPlace)
        {
            buffer.Sync();
        }
    }

    private static int ClassAt(AatStateMachine machine, ShapingBuffer buffer, ReadOnlySpan<byte> table)
    {
        return buffer.Index < buffer.Length
            ? machine.GetClass(table, buffer.Info[buffer.Index].Codepoint)
            : AatStateMachine.EndOfTextClass;
    }

    // Whether breaking before the current glyph would give the same result: no action now, the start state now or
    // after an epsilon move, or the start state would move the same way without acting; and no action at the end of
    // the text in this state.
    private static bool IsSafeToBreak(AatStateMachine machine, int state, int klass, int entry)
    {
        bool[] actionable = machine.Actionable;
        if (actionable[entry] || machine.EndOfTextActionable[state])
        {
            return false;
        }

        if (state == AatStateMachine.StartOfText)
        {
            return true;
        }

        int dontAdvance = machine.Flags[entry] & AatStateMachine.DontAdvance;
        int nextState = machine.NewState[entry];
        if (dontAdvance != 0 && nextState == AatStateMachine.StartOfText)
        {
            return true;
        }

        int wouldBe = machine.EntryIndex(AatStateMachine.StartOfText, klass);
        return !actionable[wouldBe] && nextState == machine.NewState[wouldBe] &&
            dontAdvance == (machine.Flags[wouldBe] & AatStateMachine.DontAdvance);
    }
}
