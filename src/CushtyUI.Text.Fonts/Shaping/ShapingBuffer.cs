using CushtyUI.Text.Fonts.Tables;
using System.Text;
using System.Runtime.CompilerServices;

namespace CushtyUI.Text.Fonts;

/// <summary>Which way text runs, as HarfBuzz's hb_direction_t.</summary>
public enum ShapingDirection
{
    /// <summary>Not set: worked out from the script.</summary>
    Invalid = 0,

    /// <summary>Left to right.</summary>
    LeftToRight = 4,

    /// <summary>Right to left.</summary>
    RightToLeft = 5,

    /// <summary>Top to bottom.</summary>
    TopToBottom = 6,

    /// <summary>Bottom to top.</summary>
    BottomToTop = 7,
}

/// <summary>
/// Text in, glyphs out: the characters to shape and, after <see cref="TextShaper.Shape"/>, the glyphs with their
/// clusters and positions, as HarfBuzz's hb_buffer_t (Follows HarfBuzz 14.1.0's src/hb-buffer.hh and
/// src/hb-buffer.cc, Old MIT License). A buffer is reused from one run to the next without allocating once it is
/// large enough.
/// </summary>
public sealed class ShapingBuffer
{
    private const int ContextLength = 5;
    private const int MaxLengthFactor = 256;
    private const int MaxLengthMinimum = 65536;
    private const int MaxOperationsFactor = 4096;
    private const int MaxOperationsMinimum = 65536;

    internal GlyphInfo[] Info = new GlyphInfo[32];
    internal GlyphInfo[] OutInfo;
    internal GlyphPosition[] Pos = new GlyphPosition[32];
    private GlyphInfo[] _spare = new GlyphInfo[32];

    internal int Length;
    internal int OutLength;
    internal int Index;
    internal bool HaveOutput;
    internal bool HavePositions;
    internal bool Successful = true;
    internal int MaxOperations;
    internal int MaxLength;
    internal uint SerialCounter;
    internal uint RandomState = 1;
    internal uint Scratch;
    internal bool ContentIsGlyphs;
    internal GlyphDigest Digest;
    internal readonly int[] MatchPositions =
        new int[(ApplyContext.MaxNestingLevel + 1) * ApplyContext.MaxContextLength];

    // The categories a syllable machine reads and the glyph each starts at, kept from one run to the next.
    internal byte[] MachineCategories = new byte[32];
    internal int[] MachineGlyphs = new int[33];

    // The glyphs an AAT table has seen in the buffer, made the first time one is applied to a long enough run.
    internal AatBufferGlyphs? AatGlyphs;

    internal readonly uint[] PreContext = new uint[ContextLength];
    internal readonly uint[] PostContext = new uint[ContextLength];
    internal int PreContextLength;
    internal int PostContextLength;

    /// <summary>Makes an empty buffer.</summary>
    public ShapingBuffer()
    {
        OutInfo = Info;
    }

    /// <summary>Which way the text runs; <see cref="ShapingDirection.Invalid"/> to take it from the script.</summary>
    public ShapingDirection Direction { get; set; }

    /// <summary>The script as an ISO 15924 tag such as 0x4C61746E for Latn; 0 to take it from the text.</summary>
    public uint Script { get; set; }

    /// <summary>
    /// The OpenType language system tag to shape for, such as 0x54524B20 for 'TRK '; 0 for the default.
    /// </summary>
    public uint Language { get; set; }

    /// <summary>Whether the text begins a paragraph, HarfBuzz's HB_BUFFER_FLAG_BOT.</summary>
    public bool BeginningOfText { get; set; }

    /// <summary>Whether the text ends a paragraph, HarfBuzz's HB_BUFFER_FLAG_EOT.</summary>
    public bool EndOfText { get; set; }

    /// <summary>
    /// Whether a default ignorable left after shaping that shares its cluster with a glyph drawn (a variation selector
    /// after a base the font has no variant for, a joiner inside an emoji sequence the font doesn't join) is taken out,
    /// rather than drawn as the font's space with no advance. One in a cluster of its own (a zero width space) keeps
    /// its glyph, so every cluster still has one. Not a HarfBuzz flag: its REMOVE_DEFAULT_IGNORABLES takes out all.
    /// </summary>
    public bool RemoveJoinedIgnorables { get; set; }

    /// <summary>The number of glyphs, or of characters before shaping.</summary>
    public int Count => Length;

    /// <summary>The glyph index of glyph <paramref name="index"/> after shaping.</summary>
    public uint Glyph(int index) => Info[index].Codepoint;

    /// <summary>
    /// The cluster, the first character's index in the text added, of glyph <paramref name="index"/>.
    /// </summary>
    public int Cluster(int index) => (int)Info[index].Cluster;

    /// <summary>The flags of glyph <paramref name="index"/>: 1 unsafe to break, 2 unsafe to concatenate.</summary>
    public int Flags(int index) => (int)(Info[index].Mask & GlyphFlags.Defined);

    /// <summary>How far the pen moves across after glyph <paramref name="index"/>, in the font's scale.</summary>
    public int XAdvance(int index) => Pos[index].XAdvance;

    /// <summary>How far the pen moves up after glyph <paramref name="index"/>, in the font's scale.</summary>
    public int YAdvance(int index) => Pos[index].YAdvance;

    /// <summary>How far glyph <paramref name="index"/> is drawn across from the pen.</summary>
    public int XOffset(int index) => Pos[index].XOffset;

    /// <summary>How far glyph <paramref name="index"/> is drawn up from the pen.</summary>
    public int YOffset(int index) => Pos[index].YOffset;

    /// <summary>Empties the buffer and forgets its direction, script and language.</summary>
    public void Clear()
    {
        Direction = ShapingDirection.Invalid;
        Script = 0;
        Language = 0;
        BeginningOfText = false;
        EndOfText = false;
        RemoveJoinedIgnorables = false;
        Length = 0;
        OutLength = 0;
        Index = 0;
        HaveOutput = false;
        HavePositions = false;
        Successful = true;
        OutInfo = Info;
        ContentIsGlyphs = false;
        PreContextLength = 0;
        PostContextLength = 0;
        SerialCounter = 0;
        RandomState = 1;
        Scratch = 0;
    }

    /// <summary>
    /// Adds UTF-16 text, each character's cluster its index in <paramref name="text"/>, as hb_buffer_add_utf16 with
    /// the whole of it as the item; a lone surrogate becomes U+FFFD.
    /// </summary>
    public void AddUtf16(ReadOnlySpan<char> text)
    {
        AddUtf16(text, 0, text.Length);
    }

    /// <summary>
    /// Adds the item <paramref name="start"/>..+<paramref name="count"/> of <paramref name="text"/>, the text either
    /// side kept as context for the shapers that look at it, as hb_buffer_add_utf16.
    /// </summary>
    public void AddUtf16(ReadOnlySpan<char> text, int start, int count)
    {
        if (Length == 0 && start > 0)
        {
            PreContextLength = 0;
            int at = start;
            while (at > 0 && PreContextLength < ContextLength)
            {
                uint code = PreviousCodepoint(text, ref at);
                PreContext[PreContextLength++] = code;
            }
        }

        int position = start;
        int end = start + count;
        while (position < end)
        {
            int cluster = position;
            uint code = NextCodepoint(text, ref position, end);
            Add(code, (uint)cluster);
        }

        PostContextLength = 0;
        int after = end;
        while (after < text.Length && PostContextLength < ContextLength)
        {
            PostContext[PostContextLength++] = NextCodepoint(text, ref after, text.Length);
        }
    }

    /// <summary>Adds one character with its cluster, as hb_buffer_add.</summary>
    public void Add(uint codepoint, uint cluster)
    {
        Ensure(Length + 1);
        Info[Length] = new GlyphInfo { Codepoint = codepoint, Cluster = cluster };
        Pos[Length] = default;
        Length++;
    }

    /// <summary>
    /// Takes the script from the first character that has one and the direction from the script, as
    /// hb_buffer_guess_segment_properties does; the language is left as it is.
    /// </summary>
    public void GuessSegmentProperties()
    {
        if (Script == 0)
        {
            for (int i = 0; i < Length; i++)
            {
                uint script = Unicode.UnicodeCharacter.Script(Info[i].Codepoint);
                if (script != Unicode.UnicodeCharacter.ScriptCommon &&
                    script != Unicode.UnicodeCharacter.ScriptInherited &&
                    script != Unicode.UnicodeCharacter.ScriptUnknown)
                {
                    Script = script;
                    break;
                }
            }
        }

        if (Direction == ShapingDirection.Invalid)
        {
            Direction = ScriptDirections.Horizontal(Script);
            if (Direction == ShapingDirection.Invalid)
            {
                Direction = ShapingDirection.LeftToRight;
            }
        }
    }

    internal static bool IsHorizontal(ShapingDirection direction) => ((int)direction & ~1) == 4;

    internal static bool IsVertical(ShapingDirection direction) => ((int)direction & ~1) == 6;

    internal static bool IsForward(ShapingDirection direction) => ((int)direction & ~2) == 4;

    internal static bool IsBackward(ShapingDirection direction) => ((int)direction & ~2) == 5;

    internal static ShapingDirection Reverse(ShapingDirection direction) => (ShapingDirection)((int)direction ^ 1);

    internal ref GlyphInfo Current => ref Info[Index];

    internal ref GlyphInfo Previous => ref OutInfo[OutLength - 1];

    internal int BacktrackLength => HaveOutput ? OutLength : Index;

    internal int LookaheadLength => Length - Index;

    internal uint NextSerial() => SerialCounter++;

    // hb_buffer_t::enter: the limits on growth and work a run of this length is given.
    internal void Enter()
    {
        SerialCounter = 0;
        Scratch = 0;
        long length = Length;
        MaxLength = (int)Math.Clamp(length * MaxLengthFactor, MaxLengthMinimum, 0x3FFFFFFF);
        MaxOperations = (int)Math.Clamp(length * MaxOperationsFactor, MaxOperationsMinimum, 0x1FFFFFFF);
    }

    internal void Leave()
    {
        MaxLength = 0x3FFFFFFF;
        MaxOperations = 0x1FFFFFFF;
        SerialCounter = 0;
    }

    internal bool Ensure(int size)
    {
        return size < Info.Length || Enlarge(size);
    }

    private bool Enlarge(int size)
    {
        if (MaxLength != 0 && size > MaxLength)
        {
            Successful = false;
            return false;
        }

        int allocated = Info.Length;
        while (allocated <= size)
        {
            allocated += (allocated >> 1) + 32;
        }

        bool separate = !ReferenceEquals(OutInfo, Info);
        Array.Resize(ref Info, allocated);
        Array.Resize(ref _spare, allocated);
        Array.Resize(ref Pos, allocated);
        OutInfo = separate ? _spare : Info;
        return true;
    }

    internal void ClearOutput()
    {
        HaveOutput = true;
        HavePositions = false;
        Index = 0;
        OutLength = 0;
        OutInfo = Info;
    }

    internal void ClearPositions()
    {
        HaveOutput = false;
        HavePositions = true;
        OutLength = 0;
        OutInfo = Info;
        Array.Clear(Pos, 0, Length);
    }

    internal bool Sync()
    {
        bool result = false;
        if (Successful && NextGlyphs(Length - Index))
        {
            if (!ReferenceEquals(OutInfo, Info))
            {
                _spare = Info;
                Info = OutInfo;
            }

            Length = OutLength;
            result = true;
        }

        HaveOutput = false;
        OutLength = 0;
        OutInfo = Info;
        Index = 0;
        return result;
    }

    internal bool MakeRoomFor(int numberIn, int numberOut)
    {
        if (!Ensure(OutLength + numberOut))
        {
            return false;
        }

        if (ReferenceEquals(OutInfo, Info) && OutLength + numberOut > Index + numberIn)
        {
            OutInfo = _spare;
            Array.Copy(Info, OutInfo, OutLength);
        }

        return true;
    }

    internal bool ShiftForward(int count)
    {
        if (!Ensure(Length + count))
        {
            return false;
        }

        MaxOperations -= Length - Index;
        if (MaxOperations < 0)
        {
            Successful = false;
            return false;
        }

        Array.Copy(Info, Index, Info, Index + count, Length - Index);
        if (Index + count > Length)
        {
            Array.Clear(Info, Length, Index + count - Length);
        }

        Length += count;
        Index += count;
        return true;
    }

    internal bool MoveTo(int target)
    {
        if (!HaveOutput)
        {
            Index = target;
            return true;
        }

        if (!Successful)
        {
            return false;
        }

        if (OutLength < target)
        {
            int count = target - OutLength;
            if (!MakeRoomFor(count, count))
            {
                return false;
            }

            Array.Copy(Info, Index, OutInfo, OutLength, count);
            Index += count;
            OutLength += count;
        }
        else if (OutLength > target)
        {
            int count = OutLength - target;
            if (Index < count && !ShiftForward(count - Index))
            {
                return false;
            }

            Index -= count;
            OutLength -= count;
            Array.Copy(OutInfo, OutLength, Info, Index, count);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool NextGlyph()
    {
        if (HaveOutput)
        {
            if (!ReferenceEquals(OutInfo, Info) || OutLength != Index)
            {
                if (!Ensure(OutLength + 1))
                {
                    return false;
                }

                OutInfo[OutLength] = Info[Index];
            }

            OutLength++;
        }

        Index++;
        return true;
    }

    internal bool NextGlyphs(int count)
    {
        if (HaveOutput)
        {
            if (!ReferenceEquals(OutInfo, Info) || OutLength != Index)
            {
                if (!Ensure(OutLength + count))
                {
                    return false;
                }

                Array.Copy(Info, Index, OutInfo, OutLength, count);
            }

            OutLength += count;
        }

        Index += count;
        return true;
    }

    internal void SkipGlyph() => Index++;

    internal bool ReplaceGlyphs(int numberIn, int numberOut, ReadOnlySpan<uint> glyphs)
    {
        if (!MakeRoomFor(numberIn, numberOut))
        {
            return false;
        }

        MergeClusters(Index, Index + numberIn);
        GlyphInfo original = Index < Length ? Info[Index] : OutInfo[Math.Max(OutLength - 1, 0)];
        for (int i = 0; i < numberOut; i++)
        {
            GlyphInfo glyph = original;
            glyph.Codepoint = glyphs[i];
            OutInfo[OutLength + i] = glyph;
        }

        Index += numberIn;
        OutLength += numberOut;
        return true;
    }

    internal bool ReplaceGlyph(uint glyph)
    {
        if (!MakeRoomFor(1, 1))
        {
            return false;
        }

        GlyphInfo info = Index < Length ? Info[Index] : OutInfo[Math.Max(OutLength - 1, 0)];
        info.Codepoint = glyph;
        OutInfo[OutLength] = info;
        Index++;
        OutLength++;
        return true;
    }

    internal bool OutputGlyph(uint glyph)
    {
        if (!MakeRoomFor(0, 1))
        {
            return false;
        }

        GlyphInfo info = Index < Length ? Info[Index] : OutInfo[Math.Max(OutLength - 1, 0)];
        info.Codepoint = glyph;
        OutInfo[OutLength] = info;
        OutLength++;
        return true;
    }

    internal bool OutputInfo(in GlyphInfo info)
    {
        if (!MakeRoomFor(0, 1))
        {
            return false;
        }

        OutInfo[OutLength] = info;
        OutLength++;
        return true;
    }

    internal void UpdateDigest()
    {
        Digest = default;
        for (int i = 0; i < Length; i++)
        {
            Digest.Add(Info[i].Codepoint);
        }
    }

    internal void ResetMasks(uint mask)
    {
        for (int i = 0; i < Length; i++)
        {
            Info[i].Mask = mask;
        }
    }

    internal void SetMasks(uint value, uint mask, uint clusterStart, uint clusterEnd)
    {
        if (mask == 0)
        {
            return;
        }

        uint notMask = ~mask;
        value &= mask;
        MaxOperations -= Length;
        if (MaxOperations < 0)
        {
            Successful = false;
        }

        for (int i = 0; i < Length; i++)
        {
            uint cluster = Info[i].Cluster;
            if (clusterStart <= cluster && cluster < clusterEnd)
            {
                Info[i].Mask = (Info[i].Mask & notMask) | value;
            }
        }
    }

    internal void MergeClusters(int start, int end)
    {
        if (end - start < 2)
        {
            return;
        }

        MergeClustersImpl(start, end);
    }

    private void MergeClustersImpl(int start, int end)
    {
        MaxOperations -= end - start;
        if (MaxOperations < 0)
        {
            Successful = false;
        }

        GlyphInfo[] info = Info;
        uint cluster = info[start].Cluster;
        for (int i = start + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, info[i].Cluster);
        }

        if (cluster != info[end - 1].Cluster)
        {
            while (end < Length && info[end - 1].Cluster == info[end].Cluster)
            {
                end++;
            }
        }

        if (cluster != info[start].Cluster)
        {
            while (Index < start && info[start - 1].Cluster == info[start].Cluster)
            {
                start--;
            }
        }

        if (Index == start && info[start].Cluster != cluster)
        {
            for (int i = OutLength; i > 0 && OutInfo[i - 1].Cluster == info[start].Cluster; i--)
            {
                SetCluster(ref OutInfo[i - 1], cluster, 0);
            }
        }

        for (int i = start; i < end; i++)
        {
            SetCluster(ref info[i], cluster, 0);
        }
    }

    internal void MergeOutClusters(int start, int end)
    {
        if (end - start < 2)
        {
            return;
        }

        MaxOperations -= end - start;
        if (MaxOperations < 0)
        {
            Successful = false;
        }

        GlyphInfo[] outInfo = OutInfo;
        uint cluster = outInfo[start].Cluster;
        for (int i = start + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, outInfo[i].Cluster);
        }

        while (start > 0 && outInfo[start - 1].Cluster == outInfo[start].Cluster)
        {
            start--;
        }

        while (end < OutLength && outInfo[end - 1].Cluster == outInfo[end].Cluster)
        {
            end++;
        }

        if (end == OutLength)
        {
            for (int i = Index; i < Length && Info[i].Cluster == outInfo[end - 1].Cluster; i++)
            {
                SetCluster(ref Info[i], cluster, 0);
            }
        }

        for (int i = start; i < end; i++)
        {
            SetCluster(ref outInfo[i], cluster, 0);
        }
    }

    internal static void SetCluster(ref GlyphInfo info, uint cluster, uint mask)
    {
        if (info.Cluster != cluster)
        {
            info.Mask = (info.Mask & ~GlyphFlags.Defined) | (mask & GlyphFlags.Defined);
        }

        info.Cluster = cluster;
    }

    internal void DeleteGlyph()
    {
        uint cluster = Info[Index].Cluster;
        bool survives = (Index + 1 < Length && cluster == Info[Index + 1].Cluster) ||
            (OutLength > 0 && cluster == OutInfo[OutLength - 1].Cluster);
        if (!survives)
        {
            if (OutLength > 0)
            {
                if (cluster < OutInfo[OutLength - 1].Cluster)
                {
                    uint mask = Info[Index].Mask;
                    uint oldCluster = OutInfo[OutLength - 1].Cluster;
                    for (int i = OutLength; i > 0 && OutInfo[i - 1].Cluster == oldCluster; i--)
                    {
                        SetCluster(ref OutInfo[i - 1], cluster, mask);
                    }
                }
            }
            else if (Index + 1 < Length)
            {
                MergeClusters(Index, Index + 2);
            }
        }

        SkipGlyph();
    }

    // delete_glyphs_inplace with _hb_glyph_info_is_default_ignorable as the filter.
    internal void DeleteDefaultIgnorablesInPlace() => DeleteGlyphsInPlace(aatDeleted: false);

    /// <summary>
    /// delete_glyphs_inplace: removes the default ignorables, or with <paramref name="aatDeleted"/> the glyphs morx
    /// deleted, merging their clusters into their neighbours'.
    /// </summary>
    internal void DeleteGlyphsInPlace(bool aatDeleted)
    {
        int kept = 0;
        int count = Length;
        for (int i = 0; i < count; i++)
        {
            if (aatDeleted ? Info[i].IsAatDeleted : Info[i].IsDefaultIgnorable)
            {
                uint cluster = Info[i].Cluster;
                if (i + 1 < count && cluster == Info[i + 1].Cluster)
                {
                    continue;
                }

                if (kept > 0)
                {
                    if (cluster < Info[kept - 1].Cluster)
                    {
                        uint mask = Info[i].Mask;
                        uint oldCluster = Info[kept - 1].Cluster;
                        for (int earlier = kept; earlier > 0 && Info[earlier - 1].Cluster == oldCluster; earlier--)
                        {
                            SetCluster(ref Info[earlier - 1], cluster, mask);
                        }
                    }

                    continue;
                }

                if (i + 1 < count)
                {
                    MergeClusters(i, i + 2);
                }

                continue;
            }

            if (kept != i)
            {
                Info[kept] = Info[i];
                Pos[kept] = Pos[i];
            }

            kept++;
        }

        Length = kept;
    }

    // The default ignorables that share their cluster with a glyph kept before them or a glyph drawn after them (a
    // run right to left has its base after), taken out; see RemoveJoinedIgnorables.
    internal void DeleteJoinedIgnorables()
    {
        int kept = 0;
        int count = Length;
        for (int i = 0; i < count; i++)
        {
            uint cluster = Info[i].Cluster;
            bool joined = (kept > 0 && Info[kept - 1].Cluster == cluster)
                || (i + 1 < count && Info[i + 1].Cluster == cluster && !Info[i + 1].IsDefaultIgnorable);
            if (Info[i].IsDefaultIgnorable && joined)
            {
                continue;
            }

            if (kept != i)
            {
                Info[kept] = Info[i];
                Pos[kept] = Pos[i];
            }

            kept++;
        }

        Length = kept;
    }

    internal void ReverseRange(int start, int end)
    {
        Array.Reverse(Info, start, end - start);
        if (HavePositions)
        {
            Array.Reverse(Pos, start, end - start);
        }
    }

    internal void Reverse() => ReverseRange(0, Length);

    // reverse_groups with the grapheme grouping, _hb_ot_layout_reverse_graphemes.
    internal void ReverseGraphemes()
    {
        if (Length == 0)
        {
            return;
        }

        int start = 0;
        int at;
        for (at = 1; at < Length; at++)
        {
            if (!Info[at].IsContinuation)
            {
                ReverseRange(start, at);
                start = at;
            }
        }

        ReverseRange(start, at);
        Reverse();
    }

    internal void ReverseClusters()
    {
        if (Length == 0)
        {
            return;
        }

        int start = 0;
        int at;
        for (at = 1; at < Length; at++)
        {
            if (Info[at - 1].Cluster != Info[at].Cluster)
            {
                ReverseRange(start, at);
                start = at;
            }
        }

        ReverseRange(start, at);
        Reverse();
    }

    internal void UnsafeToBreak(int start, int end)
    {
        SetGlyphFlags(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, start, end, true, false);
    }

    internal void UnsafeToBreakFromOutbuffer(int start, int end)
    {
        SetGlyphFlags(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, start, end, true, true);
    }

    internal void UnsafeToBreakAll()
    {
        SetGlyphFlagsUnbounded(GlyphFlags.UnsafeToBreak | GlyphFlags.UnsafeToConcat, 0);
    }

    // _set_glyph_flags with end given; the unbounded form, end = -1, is UnsafeToBreakAll.
    private void SetGlyphFlags(uint mask, int start, int end, bool interior, bool fromOutBuffer)
    {
        if ((uint)(end - start) > 255)
        {
            return;
        }

        end = Math.Min(end, Length);
        if (interior && !fromOutBuffer && end - start < 2)
        {
            return;
        }

        SetGlyphFlagsImpl(mask, start, end, interior, fromOutBuffer);
    }

    private void SetGlyphFlagsUnbounded(uint mask, int start)
    {
        int end = Length;
        if (end - start < 2)
        {
            return;
        }

        SetGlyphFlagsImpl(mask, start, end, true, false);
    }

    private void SetGlyphFlagsImpl(uint mask, int start, int end, bool interior, bool fromOutBuffer)
    {
        if (!fromOutBuffer || !HaveOutput)
        {
            if (!interior)
            {
                for (int i = start; i < end; i++)
                {
                    Info[i].Mask |= mask;
                }
            }
            else
            {
                uint cluster = FindMinCluster(Info, start, end, uint.MaxValue);
                SetInfosGlyphFlags(Info, start, end, cluster, mask);
            }
        }
        else if (!interior)
        {
            for (int i = start; i < OutLength; i++)
            {
                OutInfo[i].Mask |= mask;
            }

            for (int i = Index; i < end; i++)
            {
                Info[i].Mask |= mask;
            }
        }
        else
        {
            uint cluster = FindMinCluster(Info, Index, end, uint.MaxValue);
            cluster = FindMinCluster(OutInfo, start, OutLength, cluster);
            SetInfosGlyphFlags(OutInfo, start, OutLength, cluster, mask);
            SetInfosGlyphFlags(Info, Index, end, cluster, mask);
        }
    }

    private void SetInfosGlyphFlags(GlyphInfo[] infos, int start, int end, uint cluster, uint mask)
    {
        if (start >= end)
        {
            return;
        }

        MaxOperations -= end - start;
        if (MaxOperations < 0)
        {
            Successful = false;
        }

        uint clusterFirst = infos[start].Cluster;
        uint clusterLast = infos[end - 1].Cluster;
        if (cluster != clusterFirst && cluster != clusterLast)
        {
            for (int i = start; i < end; i++)
            {
                if (cluster != infos[i].Cluster)
                {
                    infos[i].Mask |= mask;
                }
            }

            return;
        }

        if (cluster == clusterFirst)
        {
            for (int i = end; start < i && infos[i - 1].Cluster != clusterFirst; i--)
            {
                infos[i - 1].Mask |= mask;
            }
        }
        else
        {
            for (int i = start; i < end && infos[i].Cluster != clusterLast; i++)
            {
                infos[i].Mask |= mask;
            }
        }
    }

    private static uint FindMinCluster(GlyphInfo[] infos, int start, int end, uint cluster)
    {
        if (start >= end)
        {
            return cluster;
        }

        return Math.Min(cluster, Math.Min(infos[start].Cluster, infos[end - 1].Cluster));
    }

    // sort: an insertion sort by the modified combining class, merging the clusters of what moves.
    internal void SortByCombiningClass(int start, int end)
    {
        for (int i = start + 1; i < end; i++)
        {
            int target = i;
            int combiningClass = Info[i].ModifiedCombiningClass;
            while (target > start && Info[target - 1].ModifiedCombiningClass > combiningClass)
            {
                target--;
            }

            if (i == target)
            {
                continue;
            }

            MergeClusters(target, i + 1);
            GlyphInfo moved = Info[i];
            Array.Copy(Info, target, Info, target + 1, i - target);
            Info[target] = moved;
        }
    }

    private static uint NextCodepoint(ReadOnlySpan<char> text, ref int position, int end)
    {
        char first = text[position++];
        if (char.IsHighSurrogate(first) && position < end && char.IsLowSurrogate(text[position]))
        {
            return (uint)char.ConvertToUtf32(first, text[position++]);
        }

        return char.IsSurrogate(first) ? 0xFFFDu : first;
    }

    private static uint PreviousCodepoint(ReadOnlySpan<char> text, ref int position)
    {
        char last = text[--position];
        if (char.IsLowSurrogate(last) && position > 0 && char.IsHighSurrogate(text[position - 1]))
        {
            position--;
            return (uint)char.ConvertToUtf32(text[position], last);
        }

        return char.IsSurrogate(last) ? 0xFFFDu : last;
    }

    /// <summary>The glyphs as HarfBuzz's hb_buffer_serialize writes them, for tests and debugging.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        for (int i = 0; i < Length; i++)
        {
            if (i > 0)
            {
                text.Append('|');
            }

            text.Append(Info[i].Codepoint).Append('=').Append(Info[i].Cluster);
            if (HavePositions)
            {
                GlyphPosition position = Pos[i];
                if (position.XOffset != 0 || position.YOffset != 0)
                {
                    text.Append('@').Append(position.XOffset).Append(',').Append(position.YOffset);
                }

                text.Append('+').Append(position.XAdvance);
                if (position.YAdvance != 0)
                {
                    text.Append(',').Append(position.YAdvance);
                }
            }
        }

        return text.ToString();
    }
}

/// <summary>The direction each script is written in, hb_script_get_horizontal_direction.</summary>
internal static class ScriptDirections
{
    private static ReadOnlySpan<uint> RightToLeft =>
    [
        0x41726162, 0x48656272, 0x53797263, 0x54686161, 0x43707274, 0x4B686172, 0x50686E78, 0x4E6B6F6F,
        0x4C796469, 0x41767374, 0x41726D69, 0x50686C69, 0x50727469, 0x53617262, 0x4F726B68, 0x53616D72,
        0x4D616E64, 0x4D657263, 0x4D65726F, 0x4D616E69, 0x4D656E64, 0x4E626174, 0x4E617262, 0x50616C6D,
        0x50686C70, 0x48617472, 0x41646C6D, 0x526F6867, 0x536F676F, 0x536F6764, 0x456C796D, 0x43687273,
        0x59657A69, 0x4F756772, 0x47617261, 0x53696474,
    ];

    private static ReadOnlySpan<uint> EitherWay => [0x48756E67, 0x4974616C, 0x52756E72, 0x54666E67];

    public static ShapingDirection Horizontal(uint script)
    {
        if (RightToLeft.Contains(script))
        {
            return ShapingDirection.RightToLeft;
        }

        return EitherWay.Contains(script)
            ? ShapingDirection.Invalid
            : ShapingDirection.LeftToRight;
    }
}
