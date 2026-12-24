using CushtyUI.Text.Fonts.Tables;
using System.Runtime.CompilerServices;
namespace CushtyUI.Text.Fonts;

/// <summary>What a skipping iterator compares each glyph it meets with.</summary>
internal enum MatchKind
{
    /// <summary>No comparison: any glyph the lookup doesn't skip may match.</summary>
    None,

    /// <summary>Any glyph matches.</summary>
    Always,

    /// <summary>The glyph id itself.</summary>
    Glyph,

    /// <summary>The glyph's class in a class definition table.</summary>
    Class,

    /// <summary>Whether a coverage table, at an offset from a subtable, covers the glyph.</summary>
    Coverage,

    /// <summary>Whether a coverage of the chained rule being applied, read with its lookup, covers the glyph.</summary>
    ChainCoverage,
}

/// <summary>
/// Walks the buffer from a glyph to the next or previous one a lookup sees, skipping what its flags ignore,
/// skipping_iterator_t and matcher_t (Follows HarfBuzz 14.1.0's src/hb-ot-layout-gsubgpos.hh, Old MIT License).
/// </summary>
internal struct SkippingIterator
{
    private const int MatchNo = 0;
    private const int MatchYes = 1;
    private const int MatchMaybe = 2;

    public const int SkipNo = 0;
    public const int SkipYes = 1;
    public const int SkipMaybe = 2;

    public const int Matched = 0;
    public const int NotMatched = 1;
    public const int Skipped = 2;

    public int Index;
    public int End;
    public int LookupProps;
    public uint Mask;
    public bool IgnoreZwnj;
    public bool IgnoreZwj;
    public bool IgnoreHidden;
    public bool PerSyllable;
    public byte Syllable;
    public MatchKind Kind;
    public int MatchData;
    public int GlyphData;

    public void Init(ref ApplyContext context, bool contextMatch)
    {
        End = context.Buffer.Length;
        GlyphData = -1;
        Kind = MatchKind.None;
        MatchData = 0;
        LookupProps = context.LookupProps;
        IgnoreZwnj = context.IsPositioning || (contextMatch && context.AutoZwnj);
        IgnoreZwj = contextMatch || context.AutoZwj;
        IgnoreHidden = context.IsPositioning;
        Mask = contextMatch ? uint.MaxValue : context.LookupMask;
        PerSyllable = !context.IsPositioning && context.PerSyllable;
        Syllable = 0;
    }

    public void SetMatch(MatchKind kind, int data, int glyphData)
    {
        Kind = kind;
        MatchData = data;
        GlyphData = glyphData;
    }

    public void Reset(ref ApplyContext context, int start)
    {
        Index = start;
        End = context.Buffer.Length;
        Syllable = context.CurrentSyllable;
    }

    public void ResetBack(ref ApplyContext context, int start)
    {
        Index = start;
        Syllable = context.CurrentSyllable;
    }

    public void ResetFast(int start)
    {
        Index = start;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int MaySkip(ref ApplyContext context, in GlyphInfo info)
    {
        if (!context.CheckGlyphProperty(info, LookupProps))
        {
            return SkipYes;
        }

        if (info.IsDefaultIgnorable && (IgnoreZwnj || !info.IsZwnj) && (IgnoreZwj || !info.IsZwj) &&
            (IgnoreHidden || !info.IsHidden))
        {
            return SkipMaybe;
        }

        return SkipNo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly int MayMatch(ref ApplyContext context, in GlyphInfo info)
    {
        if ((info.Mask & Mask) == 0 || (PerSyllable && Syllable != 0 && Syllable != info.Syllable))
        {
            return MatchNo;
        }

        if (Kind == MatchKind.None)
        {
            return MatchMaybe;
        }

        // A chained rule read with its lookup counts its coverages; any other rule's values are in the font.
        uint value;
        if (Kind == MatchKind.ChainCoverage)
        {
            value = (uint)GlyphData;
        }
        else
        {
            value = GlyphData >= 0 ? OpenType.U16(context.Data, GlyphData) : 0u;
        }

        return context.Matches(Kind, MatchData, info.Codepoint, value) ? MatchYes : MatchNo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int Match(ref ApplyContext context, in GlyphInfo info)
    {
        int skip = MaySkip(ref context, info);
        if (skip == SkipYes)
        {
            return Skipped;
        }

        int match = MayMatch(ref context, info);
        if (match == MatchYes || (match == MatchMaybe && skip == SkipNo))
        {
            return Matched;
        }

        return skip == SkipNo ? NotMatched : Skipped;
    }

    public bool Next(ref ApplyContext context, out int unsafeTo)
    {
        GlyphInfo[] info = context.Buffer.Info;
        int stop = End - 1;
        while (Index < stop)
        {
            Index++;
            switch (Match(ref context, info[Index]))
            {
                case Matched:
                    AdvanceGlyphData();
                    unsafeTo = 0;
                    return true;

                case NotMatched:
                    unsafeTo = Index + 1;
                    return false;
            }
        }

        unsafeTo = End;
        return false;
    }

    public bool Prev(ref ApplyContext context, out int unsafeFrom)
    {
        GlyphInfo[] outInfo = context.Buffer.OutInfo;
        while (Index > 0)
        {
            Index--;
            switch (Match(ref context, outInfo[Index]))
            {
                case Matched:
                    AdvanceGlyphData();
                    unsafeFrom = 0;
                    return true;

                case NotMatched:
                    unsafeFrom = Math.Max(1, Index) - 1;
                    return false;
            }
        }

        unsafeFrom = 0;
        return false;
    }

    // The next value of the rule's array: two bytes on in the font, or the next of a chained rule's coverages.
    private void AdvanceGlyphData()
    {
        if (GlyphData >= 0)
        {
            GlyphData += Kind == MatchKind.ChainCoverage ? 1 : 2;
        }
    }
}

/// <summary>
/// What applying GSUB or GPOS lookups to a buffer needs at hand, hb_ot_apply_context_t (Follows HarfBuzz 14.1.0's
/// src/hb-ot-layout-gsubgpos.hh, Old MIT License): the font's bytes, the buffer, the lookup's mask and flags, and the
/// two skipping iterators, one for a lookup's input and one for its context.
/// </summary>
internal ref struct ApplyContext
{
    public const int MaxNestingLevel = 64;
    public const int MaxContextLength = 64;

    public ReadOnlySpan<byte> Data;
    public ShapingFont Font;
    public ShapingBuffer Buffer;
    public GlyphDefinitions Definitions;

    /// <summary>The cache of the subtable being applied, where it keeps one.</summary>
    public ShapingCache? Cache;

    /// <summary>The subtable being applied, read with its lookup, where it is a chained context of coverages.</summary>
    public ChainCoverages? Chain;
    public LayoutTable? Table;
    public bool IsPositioning;
    public ShapingDirection Direction;
    public bool HasGlyphClasses;
    public uint LookupMask;
    public int LookupIndex;
    public int LookupProps;
    public int NestingLevelLeft;
    public bool AutoZwnj;
    public bool AutoZwj;
    public bool PerSyllable;
    public bool Random;
    public int LastBase;
    public int LastBaseUntil;
    public SkippingIterator Input;
    public SkippingIterator Context;
    public int[] MatchPositions;
    public int MatchStart;

    public ApplyContext(ReadOnlySpan<byte> data, ShapingFont font, ShapingBuffer buffer, bool isPositioning)
    {
        Data = data;
        Font = font;
        Buffer = buffer;
        Definitions = font.Definitions;
        Table = isPositioning ? font.Positioning : font.Substitution;
        IsPositioning = isPositioning;
        Direction = buffer.Direction;
        HasGlyphClasses = font.Definitions.HasGlyphClasses;
        LookupMask = 1;
        LookupIndex = -1;
        LookupProps = 0;
        NestingLevelLeft = MaxNestingLevel;
        AutoZwnj = true;
        AutoZwj = true;
        MatchPositions = buffer.MatchPositions;
        MatchStart = 0;
        LastBase = -1;
        InitIterators();
    }

    public readonly byte CurrentSyllable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Buffer.Index < Buffer.Info.Length ? Buffer.Info[Buffer.Index].Syllable : (byte)0;
    }

    public void InitIterators()
    {
        Input.Init(ref this, false);
        Context.Init(ref this, true);
    }

    /// <summary>
    /// set_lookup_mask: the iterators made again unless <paramref name="initIterators"/> is false, as where the
    /// lookup's props are set next, which makes them.
    /// </summary>
    public void SetLookupMask(uint mask, bool initIterators = true)
    {
        LookupMask = mask;
        LastBase = -1;
        LastBaseUntil = 0;
        if (initIterators)
        {
            InitIterators();
        }
    }

    public void SetLookupProps(int props)
    {
        LookupProps = Definitions.SanitizeLookupProps(props);
        InitIterators();
    }

    /// <summary>check_glyph_property: whether the lookup flags let the lookup see a glyph.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool CheckGlyphProperty(in GlyphInfo info, int matchProps)
    {
        int glyphProps = info.GlyphProps;
        return (glyphProps & matchProps & LookupFlags.IgnoreFlags) == 0 &&
            ((glyphProps & GlyphProperties.Mark) == 0 || MarkVisible(info.Codepoint, glyphProps, matchProps));
    }

    // A mark the flags don't ignore: in the lookup's mark filtering set, or of its mark attachment type.
    private readonly bool MarkVisible(uint glyph, int glyphProps, int matchProps)
    {
        if ((matchProps & LookupFlags.UseMarkFilteringSet) != 0)
        {
            return Definitions.MarkSetCovers(matchProps >>> 16, glyph);
        }

        if ((matchProps & LookupFlags.MarkAttachmentType) != 0)
        {
            return (matchProps & LookupFlags.MarkAttachmentType) == (glyphProps & LookupFlags.MarkAttachmentType);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Matches(MatchKind kind, int data, uint glyph, uint value)
    {
        return kind switch
        {
            MatchKind.Always => true,
            MatchKind.Glyph => glyph == value,
            MatchKind.Class => (uint)OpenType.Class(Data, data, glyph) == value,
            MatchKind.Coverage => OpenType.Coverage(Data, OpenType.Resolve(data, value), glyph) != OpenType.NotCovered,
            MatchKind.ChainCoverage => Chain!.Covers(Data, (int)value, glyph),
            _ => true,
        };
    }

    // HarfBuzz's minimal standard generator, its product taken in 32 bits as HarfBuzz's is, wrapping.
    public readonly uint RandomNumber()
    {
        Buffer.RandomState = unchecked(Buffer.RandomState * 48271u) % 2147483647u;
        return Buffer.RandomState;
    }

    // _set_glyph_class: the glyph's properties after a substitution put it in place of the current one.
    private readonly void SetGlyphClass(uint glyph, int classGuess, bool ligature, bool component)
    {
        Buffer.Digest.Add(glyph);
        ref GlyphInfo current = ref Buffer.Info[Buffer.Index];
        int props = current.GlyphProps | GlyphProperties.Substituted;
        if (ligature)
        {
            props |= GlyphProperties.Ligated;
            props &= ~GlyphProperties.Multiplied;
        }

        if (component)
        {
            props |= GlyphProperties.Multiplied;
        }

        if (HasGlyphClasses)
        {
            props &= GlyphProperties.Preserve;
            current.GlyphProps = (ushort)(props | Definitions.GlyphProps(glyph));
        }
        else if (classGuess != 0)
        {
            props &= GlyphProperties.Preserve;
            current.GlyphProps = (ushort)(props | classGuess);
        }
        else
        {
            current.GlyphProps = (ushort)props;
        }
    }

    public readonly void ReplaceGlyph(uint glyph)
    {
        SetGlyphClass(glyph, 0, false, false);
        Buffer.ReplaceGlyph(glyph);
    }

    public readonly void ReplaceGlyphInPlace(uint glyph)
    {
        SetGlyphClass(glyph, 0, false, false);
        Buffer.Info[Buffer.Index].Codepoint = glyph;
    }

    public readonly void ReplaceGlyphWithLigature(uint glyph, int classGuess)
    {
        SetGlyphClass(glyph, classGuess, true, false);
        Buffer.ReplaceGlyph(glyph);
    }

    public readonly void OutputGlyphForComponent(uint glyph, int classGuess)
    {
        SetGlyphClass(glyph, classGuess, false, true);
        Buffer.OutputGlyph(glyph);
    }

    /// <summary>The match position <paramref name="index"/> of the lookup at this nesting level.</summary>
    public readonly ref int Position(int index) => ref MatchPositions[MatchStart + index];
}
