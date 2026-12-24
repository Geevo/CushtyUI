namespace CushtyUI.Text.Fonts;

/// <summary>Which subtable a state machine drives, which decides what of its entries is an action.</summary>
internal enum AatMachineKind
{
    Rearrangement,
    Contextual,
    Ligature,
    Insertion,
    KerningStack,
    KerningAnchors,
}

/// <summary>
/// An extended state table, StateTable&lt;ExtendedTypes&gt; (Follows HarfBuzz 14.1.0's
/// src/hb-aat-layout-common.hh, Old MIT License), decoded when the table is loaded: each glyph's class, the state
/// array and the entries with what each does, so that driving it reads arrays rather than the table.
/// </summary>
internal sealed class AatStateMachine
{
    public const int StartOfText = 0;
    public const int EndOfTextClass = 0;
    public const int OutOfBoundsClass = 1;
    public const int DeletedGlyphClass = 2;
    public const int DontAdvance = 0x4000;

    // A class table spanning more glyphs than this, or more than a few times its own size, is searched in the
    // table each time rather than kept as an array.
    private const int DenseClassLimit = 4096;

    private readonly int _classTable;
    private readonly int _glyphCount;
    private readonly ushort[] _classes;
    private readonly uint _classFirst;
    private readonly bool _classesComplete;
    private readonly ushort[] _states;

    private AatStateMachine(int classCount, int classTable, int glyphCount, ushort[] classes, uint classFirst,
        bool complete, ushort[] states, int entryCount)
    {
        ClassCount = classCount;
        _classTable = classTable;
        _glyphCount = glyphCount;
        _classes = classes;
        _classFirst = classFirst;
        _classesComplete = complete;
        _states = states;
        NewState = new ushort[entryCount];
        Flags = new ushort[entryCount];
        First = new ushort[entryCount];
        Second = new ushort[entryCount];
        Actionable = new bool[entryCount];
        Initiable = new bool[entryCount];
        StateCount = classCount == 0 ? 0 : states.Length / classCount;
        EndOfTextActionable = new bool[StateCount];
    }

    public int ClassCount { get; }

    public int StateCount { get; }

    /// <summary>Each entry's next state.</summary>
    public ushort[] NewState { get; }

    public ushort[] Flags { get; }

    /// <summary>An entry's first 16 bits of data: mark substitution, ligature action, insertion and so on.</summary>
    public ushort[] First { get; }

    /// <summary>An entry's second 16 bits of data, where its subtable has them.</summary>
    public ushort[] Second { get; }

    /// <summary>is_actionable: whether the entry acts.</summary>
    public bool[] Actionable { get; }

    /// <summary>is_action_initiable: whether the entry starts something a later one acts on.</summary>
    public bool[] Initiable { get; }

    /// <summary>Whether each state acts at the end of the text.</summary>
    public bool[] EndOfTextActionable { get; }

    /// <summary>
    /// Sanitizes the state table at <paramref name="table"/> as HarfBuzz does and decodes it; null where the
    /// sanitizer would fail it.
    /// </summary>
    public static AatStateMachine? Load(ref AatSanitizer sanitizer, int table, AatMachineKind kind)
    {
        int dataSize = kind switch
        {
            AatMachineKind.Rearrangement => 0,
            AatMachineKind.Contextual or AatMachineKind.Insertion => 4,
            _ => 2,
        };
        uint entrySize = 4 + (uint)dataSize;
        if (!sanitizer.CheckStruct(table, 16))
        {
            return null;
        }

        uint classCount = sanitizer.U32(table);
        long classTable = table + sanitizer.U32(table + 4);
        long states = table + sanitizer.U32(table + 8);
        long entries = table + sanitizer.U32(table + 12);
        if (classCount < 4 || !AatLookup.Sanitize(ref sanitizer, classTable, 2))
        {
            return null;
        }

        if (classCount > uint.MaxValue / 2)
        {
            return null;
        }

        uint rowStride = classCount * 2;
        int maxState = 0;
        uint entryCount = 0;
        int statePosition = 0;
        uint entry = 0;
        ReadOnlySpan<byte> data = sanitizer.Data;
        while (statePosition <= maxState)
        {
            if (!sanitizer.CheckArray(states, (uint)maxState + 1, rowStride) ||
                !sanitizer.Spend(maxState - statePosition + 1))
            {
                return null;
            }

            ulong stop = ((ulong)maxState + 1) * classCount;
            if (stop > uint.MaxValue)
            {
                return null;
            }

            for (ulong cell = (ulong)statePosition * classCount; cell < stop; cell++)
            {
                entryCount = Math.Max(entryCount, sanitizer.U16(states + (long)(cell * 2)) + 1u);
            }

            statePosition = maxState + 1;
            if (!sanitizer.CheckArray(entries, entryCount, entrySize) || !sanitizer.Spend(entryCount - entry))
            {
                return null;
            }

            for (uint i = entry; i < entryCount; i++)
            {
                maxState = Math.Max(maxState, (int)sanitizer.U16(entries + ((long)i * entrySize)));
            }

            entry = entryCount;
        }

        int rows = statePosition;
        var stateArray = new ushort[rows * (int)classCount];
        for (int cell = 0; cell < stateArray.Length; cell++)
        {
            stateArray[cell] = (ushort)sanitizer.U16(states + cell * 2L);
        }

        (ushort[] classes, uint first, bool complete) = DecodeClasses(data, (int)classTable, sanitizer.GlyphCount,
            (int)classCount);
        var machine = new AatStateMachine((int)classCount, (int)classTable, sanitizer.GlyphCount, classes, first,
            complete, stateArray, (int)entryCount);
        machine.DecodeEntries(data, entries, entrySize, kind);
        return machine;
    }

    private void DecodeEntries(ReadOnlySpan<byte> data, long entries, uint entrySize, AatMachineKind kind)
    {
        for (int i = 0; i < NewState.Length; i++)
        {
            int at = (int)(entries + (i * entrySize));
            NewState[i] = OpenType.U16(data, at);
            Flags[i] = OpenType.U16(data, at + 2);
            First[i] = entrySize > 4 ? OpenType.U16(data, at + 4) : (ushort)0;
            Second[i] = entrySize > 6 ? OpenType.U16(data, at + 6) : (ushort)0;
            int flags = Flags[i];
            (Actionable[i], Initiable[i]) = kind switch
            {
                AatMachineKind.Rearrangement => ((flags & 0x000F) != 0, (flags & 0x8000) != 0),
                AatMachineKind.Contextual => (First[i] != 0xFFFF || Second[i] != 0xFFFF, (flags & 0x8000) != 0),
                AatMachineKind.Ligature => ((flags & 0x2000) != 0, (flags & 0x8000) != 0),
                AatMachineKind.Insertion => ((flags & 0x03FF) != 0 && (First[i] != 0xFFFF || Second[i] != 0xFFFF),
                    (flags & 0x8000) != 0),
                _ => (First[i] != 0xFFFF, (flags & 0x8000) != 0),
            };
        }

        for (int state = 0; state < StateCount; state++)
        {
            EndOfTextActionable[state] = Actionable[EntryIndex(state, EndOfTextClass)];
        }
    }

    // The class table as an array over the glyphs it can answer for, each value as get_entry takes it: one past
    // the classes is out of bounds. Where that would be too large the table is searched each time.
    private static (ushort[] Classes, uint First, bool Complete) DecodeClasses(ReadOnlySpan<byte> data, int lookup,
        int glyphCount, int classCount)
    {
        (uint first, uint last, int size) = LookupBounds(data, lookup, glyphCount);
        if (first > last)
        {
            return ([], 0, true);
        }

        long span = (long)last - first + 1;
        if (span > Math.Max(DenseClassLimit, size * 8L))
        {
            return ([], 0, false);
        }

        var classes = new ushort[span];
        for (uint glyph = first; glyph <= last; glyph++)
        {
            uint value = AatLookup.TryGetValue(data, lookup, glyph, glyphCount, 2, out uint found)
                ? found
                : OutOfBoundsClass;
            classes[glyph - first] = (ushort)(value < (uint)classCount ? value : OutOfBoundsClass);
        }

        return (classes, first, true);
    }

    // The glyphs a lookup can have a value for, and how many bytes it takes: no glyph is outside these.
    private static (uint First, uint Last, int Size) LookupBounds(ReadOnlySpan<byte> data, int lookup,
        int glyphCount)
    {
        switch (OpenType.U16(data, lookup))
        {
            case 0:
                return glyphCount == 0 ? (1u, 0u, 0) : (0u, (uint)glyphCount - 1, glyphCount * 2);

            case 2:
            case 4:
            case 6:
                {
                    bool segments = OpenType.U16(data, lookup) != 6;
                    int unitSize = OpenType.U16(data, lookup + 2);
                    int count = OpenType.U16(data, lookup + 4);
                    uint first = uint.MaxValue;
                    uint last = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int unit = lookup + 12 + i * unitSize;
                        uint high = OpenType.U16(data, unit);
                        uint low = segments ? OpenType.U16(data, unit + 2) : high;
                        if (low <= high)
                        {
                            first = Math.Min(first, low);
                            last = Math.Max(last, high);
                        }
                    }

                    return (first, last, count * unitSize);
                }

            case 8:
                {
                    uint first = OpenType.U16(data, lookup + 2);
                    uint count = OpenType.U16(data, lookup + 4);
                    return count == 0 ? (1, 0, 0) : (first, first + count - 1, (int)count * 2);
                }

            default:
                return (1, 0, 0);
        }
    }

    /// <summary>get_class: a glyph's class, its value checked against the classes as get_entry checks it.</summary>
    public int GetClass(ReadOnlySpan<byte> table, uint glyph)
    {
        if (glyph == AatLookup.DeletedGlyph)
        {
            return DeletedGlyphClass;
        }

        uint index = glyph - _classFirst;
        if (index < (uint)_classes.Length)
        {
            return _classes[index];
        }

        return _classesComplete ? OutOfBoundsClass : SearchClass(table, glyph);
    }

    private int SearchClass(ReadOnlySpan<byte> table, uint glyph)
    {
        if (!AatLookup.TryGetValue(table, _classTable, glyph, _glyphCount, 2, out uint value))
        {
            return OutOfBoundsClass;
        }

        return value < (uint)ClassCount ? (int)value : OutOfBoundsClass;
    }

    /// <summary>get_entry: the entry for a state and class.</summary>
    public int EntryIndex(int state, int klass) => _states[(state * ClassCount) + klass];

    /// <summary>
    /// collect_initial_glyphs: the glyphs that can start something from the start state, where the subtable is
    /// worth applying at all.
    /// </summary>
    public void CollectInitialGlyphs(ReadOnlySpan<byte> table, int glyphCount, AatGlyphSet glyphs)
    {
        if (ClassCount > 512)
        {
            AatLookup.CollectGlyphs(table, _classTable, glyphCount, glyphs);
            return;
        }

        Span<ulong> page = stackalloc ulong[8];
        for (int klass = 0; klass < ClassCount; klass++)
        {
            int entry = EntryIndex(StartOfText, klass);
            if (NewState[entry] == StartOfText && !Initiable[entry] && !Actionable[entry])
            {
                continue;
            }

            page[klass >> 6] |= 1UL << (klass & 63);
        }

        if ((page[0] & (1UL << DeletedGlyphClass)) != 0)
        {
            glyphs.Add(AatLookup.DeletedGlyph);
        }

        AatLookup.CollectGlyphsFiltered(table, _classTable, glyphCount, page, glyphs);
    }
}
