using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>A chain's feature: the subtable flags a feature setting turns on and off.</summary>
internal readonly record struct MorphFeature(ushort Type, ushort Setting, uint Enable, uint Disable);

/// <summary>One of a chain's subtables, decoded when the table is loaded.</summary>
internal sealed class MorphSubtable
{
    public const int Rearrangement = 0;
    public const int Contextual = 1;
    public const int Ligature = 2;
    public const int Noncontextual = 4;
    public const int Insertion = 5;

    public int Type { get; init; }

    /// <summary>The coverage byte: Vertical, Backwards, AllDirections and Logical.</summary>
    public int Coverage { get; init; }

    public uint Flags { get; init; }

    /// <summary>Where the subtable's own data starts, the state table of all but the noncontextual.</summary>
    public int Body { get; init; }

    public AatStateMachine? Machine { get; init; }

    /// <summary>The glyphs the subtable can start on: where the buffer has none, it is skipped.</summary>
    public AatGlyphSet InitialGlyphs { get; } = new();

    /// <summary>The first table the subtable reads beside its state table, as an offset into morx.</summary>
    public long First { get; init; }

    public long Second { get; init; }

    public long Third { get; init; }
}

/// <summary>A chain of morx: its default flags, its features and its subtables.</summary>
internal sealed class MorphChain
{
    public uint DefaultFlags { get; init; }

    public MorphFeature[] Features { get; init; } = [];

    public MorphSubtable[] Subtables { get; init; } = [];
}

/// <summary>
/// The extended glyph metamorphosis table, morx (Follows HarfBuzz 14.1.0's src/hb-aat-layout-morx-table.hh and
/// src/hb-aat-layout.cc, Old MIT License): chains of rearrangement, contextual, ligature, noncontextual and insertion
/// subtables that substitute glyphs where an OpenType font would have GSUB. Sanitized as HarfBuzz sanitizes it when
/// loaded; a table that fails is not applied at all.
/// </summary>
internal sealed class MorphTable
{
    private const uint Tag = 0x6D6F7278;
    private const uint GdefTag = 0x47444546;
    private const int CoverageVertical = 0x80;
    private const int CoverageBackwards = 0x40;
    private const int CoverageAllDirections = 0x20;
    private const int CoverageLogical = 0x10;
    private const int SubtableHeaderSize = 12;

    private readonly ReadOnlyMemory<byte> _table;

    private MorphTable(ReadOnlyMemory<byte> table, MorphChain[] chains)
    {
        _table = table;
        Chains = chains;
    }

    public static MorphTable Empty { get; } = new(ReadOnlyMemory<byte>.Empty, []);

    public MorphChain[] Chains { get; }

    /// <summary>Whether the font has a morx table HarfBuzz would apply, hb_aat_layout_has_substitution.</summary>
    public bool HasData => !_table.IsEmpty;

    public ReadOnlySpan<byte> Data => _table.Span;

    /// <summary>Loads and sanitizes morx; an empty table where there is none or HarfBuzz would refuse it.</summary>
    public static MorphTable Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int glyphCount,
        int substitutionLength)
    {
        ReadOnlyMemory<byte> table = AatTables.Find(file, directory, Tag);
        if (table.IsEmpty)
        {
            return Empty;
        }

        // A font whose morx is known to be broken where its GSUB works, by the three tables' lengths.
        int definitionsLength = AatTables.Find(file, directory, GdefTag).Length;
        if (table.Length == 19892 && substitutionLength == 2794 && definitionsLength == 340)
        {
            return Empty;
        }

        var sanitizer = new AatSanitizer(table.Span, glyphCount);
        MorphChain[]? chains = Sanitize(ref sanitizer);
        if (chains is null)
        {
            return Empty;
        }

        return new MorphTable(table, chains);
    }

    private static MorphChain[]? Sanitize(ref AatSanitizer sanitizer)
    {
        if (!sanitizer.CheckStruct(0, 2) || sanitizer.U16(0) == 0 || !sanitizer.CheckStruct(4, 4))
        {
            return null;
        }

        uint version = sanitizer.U16(0);
        uint count = sanitizer.U32(4);
        var chains = new List<MorphChain>();
        long chain = 8;
        for (uint i = 0; i < count; i++)
        {
            MorphChain? loaded = SanitizeChain(ref sanitizer, chain, version);
            if (loaded is null)
            {
                return null;
            }

            chains.Add(loaded);
            chain += sanitizer.U32(chain + 4);
        }

        return [.. chains];
    }

    private static MorphChain? SanitizeChain(ref AatSanitizer sanitizer, long chain, uint version)
    {
        uint length = sanitizer.U32(chain + 4);
        if (!sanitizer.CheckStruct(chain + 4, 4) || length < 16 || !sanitizer.CheckRange(chain, length))
        {
            return null;
        }

        uint featureCount = sanitizer.U32(chain + 8);
        uint subtableCount = sanitizer.U32(chain + 12);
        long features = chain + 16;
        if (!sanitizer.CheckArray(features, featureCount, 12))
        {
            return null;
        }

        var featureList = new MorphFeature[featureCount];
        for (int i = 0; i < featureList.Length; i++)
        {
            long feature = features + (i * 12L);
            featureList[i] = new MorphFeature((ushort)sanitizer.U16(feature), (ushort)sanitizer.U16(feature + 2),
                sanitizer.U32(feature + 4), sanitizer.U32(feature + 8));
        }

        var subtables = new List<MorphSubtable>();
        long subtable = features + (featureCount * 12L);
        for (uint i = 0; i < subtableCount; i++)
        {
            MorphSubtable? loaded = SanitizeSubtable(ref sanitizer, subtable);
            if (loaded is null)
            {
                return null;
            }

            subtables.Add(loaded);
            subtable += sanitizer.U32(subtable);
        }

        if (version >= 3 && !AatTables.SanitizeGlyphCoverage(ref sanitizer, subtable, subtableCount))
        {
            return null;
        }

        return new MorphChain
        {
            DefaultFlags = sanitizer.U32(chain),
            Features = featureList,
            Subtables = [.. subtables],
        };
    }

    private static MorphSubtable? SanitizeSubtable(ref AatSanitizer sanitizer, long subtable)
    {
        uint length = sanitizer.U32(subtable);
        if (!sanitizer.CheckStruct(subtable, 4) || length < SubtableHeaderSize ||
            !sanitizer.CheckRange(subtable, length))
        {
            return null;
        }

        uint coverage = sanitizer.U32(subtable + 4);
        int type = (int)(coverage & 0xFF);
        long body = subtable + SubtableHeaderSize;
        if (body > int.MaxValue)
        {
            return null;
        }

        AatStateMachine? machine = null;
        long first = 0;
        long second = 0;
        long third = 0;
        switch (type)
        {
            case MorphSubtable.Rearrangement:
                machine = AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.Rearrangement);
                if (machine is null)
                {
                    return null;
                }

                break;

            case MorphSubtable.Contextual:
                machine = AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.Contextual);
                if (machine is null)
                {
                    return null;
                }

                first = body + sanitizer.U32(body + 16);
                if (!SanitizeSubstitutions(ref sanitizer, machine, body, first))
                {
                    return null;
                }

                break;

            case MorphSubtable.Ligature:
                if (!sanitizer.CheckStruct(body, 28))
                {
                    return null;
                }

                machine = AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.Ligature);
                if (machine is null || sanitizer.U32(body + 16) == 0 || sanitizer.U32(body + 20) == 0 ||
                    sanitizer.U32(body + 24) == 0)
                {
                    return null;
                }

                first = body + sanitizer.U32(body + 16);
                second = body + sanitizer.U32(body + 20);
                third = body + sanitizer.U32(body + 24);
                break;

            case MorphSubtable.Noncontextual:
                if (!AatLookup.Sanitize(ref sanitizer, body, 2))
                {
                    return null;
                }

                break;

            case MorphSubtable.Insertion:
                if (!sanitizer.CheckStruct(body, 20))
                {
                    return null;
                }

                machine = AatStateMachine.Load(ref sanitizer, (int)body, AatMachineKind.Insertion);
                if (machine is null || sanitizer.U32(body + 16) == 0)
                {
                    return null;
                }

                first = body + sanitizer.U32(body + 16);
                break;

            default:
                break;
        }

        var loaded = new MorphSubtable
        {
            Type = type,
            Coverage = (int)(coverage >> 24),
            Flags = sanitizer.U32(subtable + 8),
            Body = (int)body,
            Machine = machine,
            First = first,
            Second = second,
            Third = third,
        };
        if (machine is not null)
        {
            machine.CollectInitialGlyphs(sanitizer.Data, sanitizer.GlyphCount, loaded.InitialGlyphs);
        }
        else if (type == MorphSubtable.Noncontextual)
        {
            AatLookup.CollectGlyphs(sanitizer.Data, (int)body, sanitizer.GlyphCount, loaded.InitialGlyphs);
        }

        return loaded;
    }

    // The contextual subtable's list of lookups, as many as its entries name.
    private static bool SanitizeSubstitutions(ref AatSanitizer sanitizer, AatStateMachine machine, long body,
        long list)
    {
        uint count = 0;
        for (int i = 0; i < machine.First.Length; i++)
        {
            if (machine.First[i] != 0xFFFF)
            {
                count = Math.Max(count, machine.First[i] + 1u);
            }

            if (machine.Second[i] != 0xFFFF)
            {
                count = Math.Max(count, machine.Second[i] + 1u);
            }
        }

        if (!sanitizer.CheckStruct(body + 16, 4) || !sanitizer.CheckArray(list, count, 4))
        {
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            long offset = list + (i * 4L);
            long lookup = list + sanitizer.U32(offset);
            if (!sanitizer.CheckStruct(offset, 4) || !AatLookup.Sanitize(ref sanitizer, lookup, 2))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Applies the chains with their flags by cluster range, mortmorx::apply: the glyphs substituted, inserted and
    /// deleted, deleted ones marked for <see cref="AatLayout.RemoveDeletedGlyphs"/>.
    /// </summary>
    public void Apply(ShapingFont font, ShapingBuffer buffer, AatRangeFlags[][] chainFlags)
    {
        if (!buffer.Successful)
        {
            return;
        }

        var context = new AatApplyContext(font, buffer, _table.Span);
        if (buffer.Length >= 4)
        {
            AatBufferGlyphs glyphs = buffer.AatGlyphs ??= new AatBufferGlyphs();
            glyphs.Reset(buffer);
            context.BufferGlyphs = glyphs;
        }

        for (int i = 0; i < Chains.Length; i++)
        {
            context.Ranges = i < chainFlags.Length ? chainFlags[i] : [];
            ApplyChain(ref context, Chains[i]);
            if (!buffer.Successful)
            {
                return;
            }
        }
    }

    private static void ApplyChain(ref AatApplyContext context, MorphChain chain)
    {
        ShapingBuffer buffer = context.Buffer;
        bool vertical = ShapingBuffer.IsVertical(buffer.Direction);
        bool backward = ShapingBuffer.IsBackward(buffer.Direction);
        foreach (MorphSubtable subtable in chain.Subtables)
        {
            if (!AnyRangeHas(context.Ranges, subtable.Flags))
            {
                continue;
            }

            int coverage = subtable.Coverage;
            if ((coverage & CoverageAllDirections) == 0 && vertical != ((coverage & CoverageVertical) != 0))
            {
                continue;
            }

            context.SubtableFlags = subtable.Flags;
            if (!context.BufferIntersects(subtable.InitialGlyphs))
            {
                continue;
            }

            bool backwards = (coverage & CoverageBackwards) != 0;
            bool reverse = (coverage & CoverageLogical) != 0 ? backwards : backwards != backward;
            if (reverse != context.BufferIsReversed)
            {
                context.ReverseBuffer();
            }

            ApplySubtable(ref context, subtable, buffer);
            if (!buffer.Successful)
            {
                break;
            }
        }

        if (context.BufferIsReversed)
        {
            context.ReverseBuffer();
        }
    }

    private static bool AnyRangeHas(ReadOnlySpan<AatRangeFlags> ranges, uint flags)
    {
        foreach (AatRangeFlags range in ranges)
        {
            if ((range.Flags & flags) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static void ApplySubtable(ref AatApplyContext context, MorphSubtable subtable, ShapingBuffer buffer)
    {
        AatStateMachine? machine = subtable.Machine;
        switch (subtable.Type)
        {
            case MorphSubtable.Rearrangement:
                {
                    var transitions = default(RearrangementTransitions);
                    AatDriver.Drive(ref context, machine!, ref transitions);
                    break;
                }

            case MorphSubtable.Contextual:
                {
                    var transitions = new ContextualTransitions(subtable.First);
                    AatDriver.Drive(ref context, machine!, ref transitions);
                    break;
                }

            case MorphSubtable.Ligature:
                {
                    var transitions = new LigatureTransitions(subtable.First, subtable.Second, subtable.Third,
                        buffer.MatchPositions);
                    AatDriver.Drive(ref context, machine!, ref transitions);
                    break;
                }

            case MorphSubtable.Noncontextual:
                ApplyNoncontextual(ref context, subtable.Body);
                break;

            case MorphSubtable.Insertion:
                {
                    var transitions = new InsertionTransitions(subtable.First);
                    AatDriver.Drive(ref context, machine!, ref transitions);
                    break;
                }

            default:
                break;
        }
    }

    // NoncontextualSubtable::apply: each glyph in a range with the subtable's flags looked up and replaced.
    private static void ApplyNoncontextual(ref AatApplyContext context, int lookup)
    {
        ShapingBuffer buffer = context.Buffer;
        ReadOnlySpan<byte> table = context.Table;
        ReadOnlySpan<AatRangeFlags> ranges = context.Ranges;
        int glyphCount = context.Font.GlyphCount;
        int lastRange = ranges.Length > 1 ? 0 : -1;
        GlyphInfo[] info = buffer.Info;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (lastRange >= 0)
            {
                int range = lastRange;
                uint cluster = info[i].Cluster;
                while (cluster < ranges[range].ClusterFirst)
                {
                    range--;
                }

                while (cluster > ranges[range].ClusterLast)
                {
                    range++;
                }

                lastRange = range;
                if ((ranges[range].Flags & context.SubtableFlags) == 0)
                {
                    continue;
                }
            }

            int value = AatLookup.ValuePosition(table, lookup, info[i].Codepoint, glyphCount, 2);
            if (value >= 0)
            {
                context.ReplaceGlyphInPlace(i, OpenType.U16(table, value));
            }
        }
    }
}
