using CushtyUI.Text.Fonts.Tables;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Reads the structures GSUB, GPOS and GDEF share, as HarfBuzz reads them (Follows HarfBuzz 14.1.0's
/// src/hb-ot-layout-common.hh and src/hb-open-type.hh, Old MIT License). Positions are offsets into the whole font
/// file; a null offset leads to <see cref="Null"/>, past the end of any file, where every read gives 0 as HarfBuzz's
/// Null objects do, and a read past the end of the file gives 0 rather than throwing.
/// </summary>
internal static class OpenType
{
    /// <summary>Where a null offset leads: every field there reads as 0.</summary>
    public const int Null = 0x40000000;

    /// <summary>What a coverage table gives for a glyph it doesn't cover.</summary>
    public const int NotCovered = -1;

    public const uint GsubTag = 0x47535542;
    public const uint GposTag = 0x47504F53;
    public const uint GdefTag = 0x47444546;

    public static ushort U16(in ReadOnlySpan<byte> data, int at)
    {
        return at >= 0 && at < data.Length - 1 ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : (ushort)0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short S16(ReadOnlySpan<byte> data, int at) => (short)U16(data, at);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U32(ReadOnlySpan<byte> data, int at)
    {
        return at >= 0 && at <= data.Length - 4 ? BinaryPrimitives.ReadUInt32BigEndian(data.Slice(at, 4)) : 0u;
    }

    public static uint U24(ReadOnlySpan<byte> data, int at)
    {
        return at >= 0 && at <= data.Length - 3
            ? ((uint)data[at] << 16) | ((uint)data[at + 1] << 8) | data[at + 2]
            : 0u;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte U8(ReadOnlySpan<byte> data, int at)
    {
        return at >= 0 && at < data.Length ? data[at] : (byte)0;
    }

    /// <summary>
    /// The position a 16-bit offset at <paramref name="field"/> leads to from <paramref name="origin"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Offset16(ReadOnlySpan<byte> data, int origin, int field)
    {
        return Resolve(origin, U16(data, field));
    }

    /// <summary>
    /// The position a 32-bit offset at <paramref name="field"/> leads to from <paramref name="origin"/>.
    /// </summary>
    public static int Offset32(ReadOnlySpan<byte> data, int origin, int field)
    {
        return Resolve(origin, U32(data, field));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Resolve(int origin, uint offset)
    {
        if (offset == 0 || origin >= Null || offset >= Null)
        {
            return Null;
        }

        return origin + (int)offset;
    }

    /// <summary>A coverage table's index for a glyph, <see cref="NotCovered"/> where it has none.</summary>
    public static int Coverage(ReadOnlySpan<byte> data, int table, uint glyph)
    {
        return CoverageTable.Read(data, table).Index(data, glyph);
    }

    /// <summary>A class definition table's class for a glyph, 0 where it gives none.</summary>
    public static int Class(ReadOnlySpan<byte> data, int table, uint glyph)
    {
        switch (U16(data, table))
        {
            case 1:
                {
                    uint start = U16(data, table + 2);
                    uint count = U16(data, table + 4);
                    uint index = unchecked(glyph - start);
                    return index < count ? U16(data, table + 6 + (int)(index * 2)) : 0;
                }

            case 2:
                {
                    int count = U16(data, table + 2);
                    int range = SearchRanges(data, table + 4, count, glyph);
                    return range < 0 ? 0 : U16(data, range + 4);
                }

            default:
                return 0;
        }
    }

    /// <summary>hb_bsearch over sorted 16-bit glyph ids: the index found, or -1.</summary>
    public static int SearchGlyphs(ReadOnlySpan<byte> data, int array, int count, uint glyph)
    {
        if (array < 0 || count < 0 || array + (count * 2L) > data.Length)
        {
            return SearchGlyphsPastEnd(data, array, count, glyph);
        }

        ReadOnlySpan<ushort> glyphs = MemoryMarshal.Cast<byte, ushort>(data.Slice(array, count * 2));
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            uint value = BigEndian(glyphs[middle]);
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
                return middle;
            }
        }

        return -1;
    }

    // The same search over an array that runs past the end of the data, where each value there reads as 0.
    private static int SearchGlyphsPastEnd(ReadOnlySpan<byte> data, int array, int count, uint glyph)
    {
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            uint value = U16(data, array + (middle * 2));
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
                return middle;
            }
        }

        return -1;
    }

    /// <summary>
    /// hb_bsearch over 6-byte ranges, first, last and a value: the position of the range found, or -1.
    /// </summary>
    public static int SearchRanges(ReadOnlySpan<byte> data, int array, int count, uint glyph)
    {
        if (array < 0 || count < 0 || array + (count * 6L) > data.Length)
        {
            return SearchRangesPastEnd(data, array, count, glyph);
        }

        ReadOnlySpan<ushort> ranges = MemoryMarshal.Cast<byte, ushort>(data.Slice(array, count * 6));
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            if (glyph < BigEndian(ranges[middle * 3]))
            {
                max = middle - 1;
            }
            else if (glyph > BigEndian(ranges[(middle * 3) + 1]))
            {
                min = middle + 1;
            }
            else
            {
                return array + (middle * 6);
            }
        }

        return -1;
    }

    private static int SearchRangesPastEnd(ReadOnlySpan<byte> data, int array, int count, uint glyph)
    {
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int at = array + (middle * 6);
            if (glyph < U16(data, at))
            {
                max = middle - 1;
            }
            else if (glyph > U16(data, at + 2))
            {
                min = middle + 1;
            }
            else
            {
                return at;
            }
        }

        return -1;
    }

    /// <summary>A 16-bit value as the font stores it, big-endian, in the machine's order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort BigEndian(ushort stored)
    {
        return BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(stored) : stored;
    }

    /// <summary>
    /// hb_bsearch over records of <paramref name="size"/> bytes keyed by a 32-bit tag: the index, or -1.
    /// </summary>
    public static int SearchTags(ReadOnlySpan<byte> data, int array, int count, int size, uint tag)
    {
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            uint value = U32(data, array + (middle * size));
            if (tag < value)
            {
                max = middle - 1;
            }
            else if (tag > value)
            {
                min = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    /// <summary>Adds what a coverage table covers to a digest.</summary>
    public static void AddCoverage(ReadOnlySpan<byte> data, int table, ref GlyphDigest digest)
    {
        switch (U16(data, table))
        {
            case 1:
                {
                    int count = U16(data, table + 2);
                    for (int i = 0; i < count; i++)
                    {
                        digest.Add(U16(data, table + 4 + (i * 2)));
                    }

                    break;
                }

            case 2:
                {
                    int count = U16(data, table + 2);
                    for (int i = 0; i < count; i++)
                    {
                        int at = table + 4 + (i * 6);
                        digest.AddRange(U16(data, at), U16(data, at + 2));
                    }

                    break;
                }
        }
    }

    /// <summary>
    /// A device or variation table's delta, Device::get_x_delta and get_y_delta: a hinting device by the ppem, a
    /// variation index through GDEF's store where the font varies.
    /// </summary>
    public static int DeviceDelta(ReadOnlySpan<byte> data, int table, ShapingFont font, bool vertical)
    {
        int format = U16(data, table + 4);
        switch (format)
        {
            case 1:
            case 2:
            case 3:
                {
                    int ppem = vertical ? font.YPpem : font.XPpem;
                    int scale = vertical ? font.YScale : font.XScale;
                    return HintingDelta(data, table, format, ppem, scale);
                }

            case 0x8000:
                {
                    if (!font.HasNonzeroCoordinates)
                    {
                        return 0;
                    }

                    uint index = (uint)((U16(data, table) << 16) | U16(data, table + 2));
                    float delta = font.Definitions.VariationDelta(index, font.Coordinates);
                    return vertical ? font.ScaleUnitsFloatY(delta) : font.ScaleUnitsFloatX(delta);
                }

            default:
                return 0;
        }
    }

    private static int HintingDelta(ReadOnlySpan<byte> data, int table, int format, int ppem, int scale)
    {
        if (ppem == 0)
        {
            return 0;
        }

        int startSize = U16(data, table);
        int endSize = U16(data, table + 2);
        if (ppem < startSize || ppem > endSize)
        {
            return 0;
        }

        int step = ppem - startSize;
        uint word = U16(data, table + 6 + ((step >> (4 - format)) * 2));
        uint bits = word >> (16 - ((((step & ((1 << (4 - format)) - 1)) + 1)) << format));
        uint mask = 0xFFFFu >> (16 - (1 << format));
        int pixels = (int)(bits & mask);
        if ((uint)pixels >= ((mask + 1) >> 1))
        {
            pixels -= (int)(mask + 1);
        }

        if (pixels == 0)
        {
            return 0;
        }

        return (int)(pixels * (long)scale / ppem);
    }
}

/// <summary>
/// A coverage table's header, read once: its format, its count of glyphs or ranges and where they begin, so a glyph
/// is looked up with only the search left to do, as HarfBuzz's accelerators keep a subtable's coverage at hand.
/// </summary>
internal readonly struct CoverageTable(int format, int count, int array)
{
    public static CoverageTable Read(ReadOnlySpan<byte> data, int table)
    {
        return new CoverageTable(OpenType.U16(data, table), OpenType.U16(data, table + 2), table + 4);
    }

    /// <summary>
    /// The coverage index of <paramref name="glyph"/>, <see cref="OpenType.NotCovered"/> where it has none.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Index(ReadOnlySpan<byte> data, uint glyph)
    {
        switch (format)
        {
            case 1:
                return OpenType.SearchGlyphs(data, array, count, glyph);

            case 2:
                {
                    int range = OpenType.SearchRanges(data, array, count, glyph);
                    if (range < 0)
                    {
                        return OpenType.NotCovered;
                    }

                    return OpenType.U16(data, range + 4) + (int)(glyph - OpenType.U16(data, range));
                }

            default:
                return OpenType.NotCovered;
        }
    }
}

/// <summary>
/// A cheap test of whether a set of glyphs may hold one, hb_set_digest_t's idea: three 64-bit masks of the glyph
/// shifted three ways. It only says no where the glyph is surely absent, so it skips work and never changes a result.
/// </summary>
internal struct GlyphDigest
{
    private ulong _low;
    private ulong _middle;
    private ulong _high;

    public static GlyphDigest Full => new() { _low = ulong.MaxValue, _middle = ulong.MaxValue, _high = ulong.MaxValue };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(uint glyph)
    {
        _low |= 1UL << (int)(glyph & 63);
        _middle |= 1UL << (int)((glyph >> 4) & 63);
        _high |= 1UL << (int)((glyph >> 6) & 63);
    }

    public void AddRange(uint first, uint last)
    {
        _low |= RangeMask(first, last, 0);
        _middle |= RangeMask(first, last, 4);
        _high |= RangeMask(first, last, 6);
    }

    public void Union(in GlyphDigest other)
    {
        _low |= other._low;
        _middle |= other._middle;
        _high |= other._high;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool MayHave(uint glyph)
    {
        return (_low & (1UL << (int)(glyph & 63))) != 0 &&
            (_middle & (1UL << (int)((glyph >> 4) & 63))) != 0 &&
            (_high & (1UL << (int)((glyph >> 6) & 63))) != 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool MayIntersect(in GlyphDigest other)
    {
        return (_low & other._low) != 0 && (_middle & other._middle) != 0 && (_high & other._high) != 0;
    }

    private static ulong RangeMask(uint first, uint last, int shift)
    {
        if (last < first)
        {
            return 0;
        }

        uint low = first >> shift;
        uint high = last >> shift;
        if (high - low >= 63)
        {
            return ulong.MaxValue;
        }

        ulong mask = 0;
        for (uint value = low; value <= high; value++)
        {
            mask |= 1UL << (int)(value & 63);
        }

        return mask;
    }
}

/// <summary>
/// A lookup's subtable as its lookup reads it: where it is, its kind, the glyphs it may begin at and the coverage it
/// checks the current glyph against first, a glyph it doesn't cover being one it leaves alone.
/// </summary>
internal readonly struct LookupSubtable(
    int offset, byte type, GlyphDigest digest, CoverageTable coverage, ChainCoverages? chain)
{
    /// <summary>Where the subtable is, past any extension.</summary>
    public readonly int Offset = offset;

    /// <summary>The subtable's lookup type, the extension's own where it has one; 0 for none to apply.</summary>
    public readonly byte Type = type;

    public readonly GlyphDigest Digest = digest;

    public readonly CoverageTable Coverage = coverage;

    /// <summary>The subtable read ahead where it is a chained context of coverages; null for others.</summary>
    public readonly ChainCoverages? Chain = chain;
}

/// <summary>One lookup of GSUB or GPOS, its subtables found through any extension and its flags.</summary>
internal sealed class LayoutLookup(
    LookupSubtable[] subtables, int props, bool reverse, GlyphDigest digest, bool isPositioning)
{
    /// <summary>The subtables, in order.</summary>
    public LookupSubtable[] Subtables { get; } = subtables;

    /// <summary>The lookup flag with the mark filtering set in its high 16 bits, Lookup::get_props.</summary>
    public int Props { get; } = props;

    /// <summary>Whether the lookup is GSUB's reverse chaining kind, applied from the end.</summary>
    public bool IsReverse { get; } = reverse;

    /// <summary>The glyphs the lookup may begin at.</summary>
    public GlyphDigest Digest { get; } = digest;

    // As HarfBuzz gives the first 8 subtables of a lookup their own caches, made when first applied.
    private const int CachedSubtables = 8;

    private readonly ShapingCache?[] _caches = new ShapingCache?[Math.Min(subtables.Length, CachedSubtables)];

    // A bit for each of the first subtables that keeps a cache, GPOS's pair adjustment and GSUB's ligatures.
    private readonly int _cached = CachedKinds(subtables, isPositioning);

    /// <summary>The cache of subtable <paramref name="index"/> where its kind keeps one; null for others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ShapingCache? Cache(int index)
    {
        bool keepsOne = (uint)index < CachedSubtables && ((_cached >> index) & 1) != 0;
        return keepsOne ? _caches[index] ??= new ShapingCache(3) : null;
    }

    private static int CachedKinds(LookupSubtable[] subtables, bool isPositioning)
    {
        int cacheType = isPositioning ? 2 : 4;
        int cached = 0;
        for (int i = 0; i < Math.Min(subtables.Length, CachedSubtables); i++)
        {
            if (subtables[i].Type == cacheType)
            {
                cached |= 1 << i;
            }
        }

        return cached;
    }
}

/// <summary>
/// Last answers by glyph, as HarfBuzz's hb_cache_t keeps them: in each part, by a glyph's low byte, its other bits
/// over the answer. A cache changes no result, only how often a table is searched. A subtable's has a part for its
/// coverage and for its first and second class definitions, as hb_ot_layout_mapping_cache_t.
/// </summary>
internal sealed class ShapingCache
{
    public const int Coverage = 0;
    public const int FirstClass = 256;
    public const int SecondClass = 512;

    private const uint Empty = uint.MaxValue;

    private readonly uint[] _entries;

    public ShapingCache(int parts)
    {
        _entries = new uint[parts * 256];
        Array.Fill(_entries, Empty);
    }

    /// <summary>The answer for <paramref name="glyph"/> in the part starting at <paramref name="part"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(int part, uint glyph, out int value)
    {
        uint entry = _entries[part + (int)(glyph & 0xFF)];
        value = (int)(entry & 0xFFFF);
        return entry != Empty && entry >> 16 == glyph >> 8;
    }

    /// <summary>Keeps an answer from 0 to 0xFFFE for a glyph under 65536; any other is not kept.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int part, uint glyph, int value)
    {
        if (glyph <= 0xFFFF && (uint)value < 0xFFFF)
        {
            _entries[part + (int)(glyph & 0xFF)] = ((glyph >> 8) << 16) | (uint)value;
        }
    }

    /// <summary>A coverage index through the cache, <see cref="OpenType.NotCovered"/> kept as 0xFFFE.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Covered(ReadOnlySpan<byte> data, in CoverageTable coverage, uint glyph)
    {
        if (TryGet(Coverage, glyph, out int value))
        {
            return value == 0xFFFE ? OpenType.NotCovered : value;
        }

        return CoveredMiss(data, coverage, glyph);
    }

    // A coverage index the cache doesn't have: searched for, and kept.
    private int CoveredMiss(ReadOnlySpan<byte> data, in CoverageTable coverage, uint glyph)
    {
        int index = coverage.Index(data, glyph);
        if (index == OpenType.NotCovered)
        {
            Set(Coverage, glyph, 0xFFFE);
        }
        else if (index < 0xFFFE)
        {
            Set(Coverage, glyph, index);
        }

        return index;
    }

    /// <summary>A class through the cache, in the part of the first or second class definition.</summary>
    public int Class(ReadOnlySpan<byte> data, int part, int table, uint glyph)
    {
        if (TryGet(part, glyph, out int value))
        {
            return value;
        }

        int glyphClass = OpenType.Class(data, table, glyph);
        Set(part, glyph, glyphClass);
        return glyphClass;
    }
}

/// <summary>
/// A GSUB or GPOS table: its scripts, features and lookups, with feature variations, read as HarfBuzz's GSUBGPOS
/// (Follows HarfBuzz 14.1.0's src/hb-ot-layout-gsubgpos.hh and src/hb-ot-layout.cc, Old MIT License).
/// </summary>
internal sealed class LayoutTable
{
    public const int NoIndex = 0xFFFF;
    public const uint NoVariations = 0xFFFFFFFF;

    private readonly int _scriptList;
    private readonly int _featureList;
    private readonly int _lookupList;
    private readonly int _featureVariations;
    private readonly bool _isPositioning;
    private readonly LayoutLookup?[] _lookups;
    private readonly ReadOnlyMemory<byte> _table;

    // The subtables the lookups may still read, as HarfBuzz's sanitizer allows 64 operations a byte: a damaged
    // table whose lookups overlap can't make more than a few for each byte it has. A real font reads a fraction.
    private long _subtablesLeft;

    private LayoutTable(ReadOnlyMemory<byte> memory, int table, int length, bool isPositioning)
    {
        _table = memory;
        ReadOnlySpan<byte> data = memory.Span;
        Offset = table;
        TableLength = length;
        _isPositioning = isPositioning;
        int major = OpenType.U16(data, table);
        int minor = OpenType.U16(data, table + 2);
        _scriptList = OpenType.Offset16(data, table, table + 4);
        _featureList = OpenType.Offset16(data, table, table + 6);
        _lookupList = OpenType.Offset16(data, table, table + 8);
        _featureVariations = major == 1 && minor >= 1 ? OpenType.Offset32(data, table, table + 10) : OpenType.Null;
        LookupCount = OpenType.U16(data, _lookupList);
        _lookups = new LayoutLookup?[LookupCount];
        _subtablesLeft = 32L * length;
    }

    public int Offset { get; }

    public int TableLength { get; }

    public int LookupCount { get; }

    public bool HasData => Offset != OpenType.Null;

    /// <summary>
    /// The table with tag <paramref name="tag"/>, or an empty one where the font has none fit to read.
    /// </summary>
    /// <summary>
    /// Reads GSUB or GPOS. Positions are offsets into the table alone, so that what an offset leads past its end
    /// reads as 0, as HarfBuzz's sanitizer makes it, and not as the bytes of the tables after it.
    /// </summary>
    public static LayoutTable Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, uint tag)
    {
        ReadOnlySpan<byte> data = file.Span;
        if (directory is not null && directory.TryFind(tag, out SfntTable found) && found.Length >= 10 &&
            found.Offset + found.Length <= data.Length && OpenType.U16(data, (int)found.Offset) == 1)
        {
            ReadOnlyMemory<byte> table = file.Slice((int)found.Offset, (int)found.Length);
            return new LayoutTable(table, 0, (int)found.Length, tag == OpenType.GposTag);
        }

        return new LayoutTable(ReadOnlyMemory<byte>.Empty, OpenType.Null, 0, tag == OpenType.GposTag);
    }

    /// <summary>A table made in memory, as the Arabic fallback's lookups are.</summary>
    public static LayoutTable FromData(ReadOnlyMemory<byte> table, bool isPositioning)
    {
        return new LayoutTable(table, 0, table.Length, isPositioning);
    }

    /// <summary>The table's bytes, which its positions are offsets into.</summary>
    public ReadOnlySpan<byte> Data => _table.Span;

    public int ScriptCount(ReadOnlySpan<byte> data) => OpenType.U16(data, _scriptList);

    /// <summary>The index of script <paramref name="tag"/>, -1 where there is none.</summary>
    public int FindScript(ReadOnlySpan<byte> data, uint tag)
    {
        return OpenType.SearchTags(data, _scriptList + 2, OpenType.U16(data, _scriptList), 6, tag);
    }

    public int Script(ReadOnlySpan<byte> data, int index)
    {
        if ((uint)index >= OpenType.U16(data, _scriptList))
        {
            return OpenType.Null;
        }

        return OpenType.Offset16(data, _scriptList, _scriptList + 2 + (index * 6) + 4);
    }

    /// <summary>The index of language system <paramref name="tag"/> in a script, -1 where there is none.</summary>
    public static int FindLanguage(ReadOnlySpan<byte> data, int script, uint tag)
    {
        return OpenType.SearchTags(data, script + 4, OpenType.U16(data, script + 2), 6, tag);
    }

    /// <summary>A language system of a script, the default one for <see cref="NoIndex"/>.</summary>
    public static int LanguageSystem(ReadOnlySpan<byte> data, int script, int index)
    {
        if (index == NoIndex)
        {
            return OpenType.Offset16(data, script, script);
        }

        if ((uint)index >= OpenType.U16(data, script + 2))
        {
            return OpenType.Null;
        }

        return OpenType.Offset16(data, script, script + 4 + (index * 6) + 4);
    }

    /// <summary>A language system's required feature, <see cref="NoIndex"/> where it has none.</summary>
    public static int RequiredFeature(ReadOnlySpan<byte> data, int languageSystem)
    {
        return languageSystem == OpenType.Null ? NoIndex : OpenType.U16(data, languageSystem + 2);
    }

    public static int FeatureIndexCount(ReadOnlySpan<byte> data, int languageSystem)
    {
        return OpenType.U16(data, languageSystem + 4);
    }

    public static int FeatureIndex(ReadOnlySpan<byte> data, int languageSystem, int index)
    {
        return OpenType.U16(data, languageSystem + 6 + (index * 2));
    }

    public int FeatureCount(ReadOnlySpan<byte> data) => OpenType.U16(data, _featureList);

    public uint FeatureTag(ReadOnlySpan<byte> data, int index)
    {
        if ((uint)index >= OpenType.U16(data, _featureList))
        {
            return 0;
        }

        return OpenType.U32(data, _featureList + 2 + (index * 6));
    }

    private int Feature(ReadOnlySpan<byte> data, int index)
    {
        if ((uint)index >= OpenType.U16(data, _featureList))
        {
            return OpenType.Null;
        }

        return OpenType.Offset16(data, _featureList, _featureList + 2 + (index * 6) + 4);
    }

    /// <summary>
    /// The feature at <paramref name="index"/> as feature variations <paramref name="variations"/> replace it,
    /// GSUBGPOS::get_feature_variation.
    /// </summary>
    public int FeatureWithVariations(ReadOnlySpan<byte> data, int index, uint variations)
    {
        if (variations != NoVariations && _featureVariations != OpenType.Null)
        {
            uint recordCount = OpenType.U32(data, _featureVariations + 4);
            if (variations < recordCount)
            {
                int record = _featureVariations + 8 + ((int)variations * 8);
                int substitution = OpenType.Offset32(data, _featureVariations, record + 4);
                int count = OpenType.U16(data, substitution + 4);
                for (int i = 0; i < count; i++)
                {
                    int at = substitution + 6 + (i * 6);
                    if (OpenType.U16(data, at) == index)
                    {
                        return OpenType.Offset32(data, substitution, at + 2);
                    }
                }
            }
        }

        return Feature(data, index);
    }

    public static int LookupIndexCount(ReadOnlySpan<byte> data, int feature) => OpenType.U16(data, feature + 2);

    public static int LookupIndex(ReadOnlySpan<byte> data, int feature, int index) =>
        OpenType.U16(data, feature + 4 + (index * 2));

    /// <summary>The first feature variation record whose conditions hold, FeatureVariations::find_index.</summary>
    public uint FindVariations(ReadOnlySpan<byte> data, ReadOnlySpan<int> coordinates, GlyphDefinitions definitions)
    {
        if (_featureVariations == OpenType.Null)
        {
            return NoVariations;
        }

        uint count = OpenType.U32(data, _featureVariations + 4);
        for (uint i = 0; i < count; i++)
        {
            int record = _featureVariations + 8 + ((int)i * 8);
            int conditions = OpenType.Offset32(data, _featureVariations, record);
            if (ConditionSetHolds(data, conditions, coordinates, definitions))
            {
                return i;
            }
        }

        return NoVariations;
    }

    private static bool ConditionSetHolds(ReadOnlySpan<byte> data, int set, ReadOnlySpan<int> coordinates,
        GlyphDefinitions definitions)
    {
        int count = OpenType.U16(data, set);
        for (int i = 0; i < count; i++)
        {
            int condition = OpenType.Offset32(data, set, set + 2 + (i * 4));
            if (!ConditionHolds(data, condition, coordinates, definitions, 64))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ConditionHolds(ReadOnlySpan<byte> data, int condition, ReadOnlySpan<int> coordinates,
        GlyphDefinitions definitions, int depth)
    {
        if (depth == 0)
        {
            return false;
        }

        switch (OpenType.U16(data, condition))
        {
            case 1:
                {
                    int axis = OpenType.U16(data, condition + 2);
                    int coordinate = axis < coordinates.Length ? coordinates[axis] : 0;
                    return OpenType.S16(data, condition + 4) <= coordinate &&
                        coordinate <= OpenType.S16(data, condition + 6);
                }

            case 2:
                {
                    float value = OpenType.S16(data, condition + 2);
                    value += definitions.VariationDelta(OpenType.U32(data, condition + 4), coordinates);
                    return value > 0;
                }

            case 3:
                {
                    int count = OpenType.U8(data, condition + 2);
                    for (int i = 0; i < count; i++)
                    {
                        int inner = OpenType.Resolve(condition, OpenType.U24(data, condition + 3 + (i * 3)));
                        if (!ConditionHolds(data, inner, coordinates, definitions, depth - 1))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 4:
                {
                    int count = OpenType.U8(data, condition + 2);
                    for (int i = 0; i < count; i++)
                    {
                        int inner = OpenType.Resolve(condition, OpenType.U24(data, condition + 3 + (i * 3)));
                        if (ConditionHolds(data, inner, coordinates, definitions, depth - 1))
                        {
                            return true;
                        }
                    }

                    return false;
                }

            case 5:
                {
                    int inner = OpenType.Resolve(condition, OpenType.U24(data, condition + 2));
                    return !ConditionHolds(data, inner, coordinates, definitions, depth - 1);
                }

            default:
                return false;
        }
    }

    /// <summary>Lookup <paramref name="index"/>, read the first time it is asked for.</summary>
    public LayoutLookup? Lookup(ReadOnlySpan<byte> data, int index)
    {
        if ((uint)index >= (uint)_lookups.Length)
        {
            return null;
        }

        return _lookups[index] ??= ReadLookup(data, index);
    }

    private LayoutLookup ReadLookup(ReadOnlySpan<byte> data, int index)
    {
        int lookup = OpenType.Offset16(data, _lookupList, _lookupList + 2 + (index * 2));
        int type = OpenType.U16(data, lookup);
        int flag = OpenType.U16(data, lookup + 2);
        int count = OpenType.U16(data, lookup + 4);
        int markSet = (flag & LookupFlags.UseMarkFilteringSet) != 0 ? 2 : 0;

        // A lookup whose subtable offsets run past the table's end is read as no lookup, as HarfBuzz's sanitizer
        // makes it, rather than as thousands of subtables at offset 0.
        if (lookup + 6 + (count * 2) + markSet > Offset + TableLength || count > _subtablesLeft)
        {
            return new LayoutLookup([], 0, false, default, _isPositioning);
        }

        _subtablesLeft -= count;
        if (markSet != 0)
        {
            flag += OpenType.U16(data, lookup + 6 + (count * 2)) << 16;
        }

        int extensionType = _isPositioning ? 9 : 7;
        int chainType = _isPositioning ? 8 : 6;
        var subtables = new LookupSubtable[count];
        var digest = default(GlyphDigest);
        for (int i = 0; i < count; i++)
        {
            int subtable = OpenType.Offset16(data, lookup, lookup + 6 + (i * 2));
            int subtableType = type;
            if (type == extensionType)
            {
                subtableType = OpenType.U16(data, subtable) == 1 ? OpenType.U16(data, subtable + 2) : 0;
                subtable = OpenType.Offset32(data, subtable, subtable + 4);
                if (subtableType == extensionType)
                {
                    subtableType = 0;
                }
            }

            int coverage = PrimaryCoverage(data, subtable, subtableType);
            var subtableDigest = default(GlyphDigest);
            if (coverage != OpenType.Null)
            {
                OpenType.AddCoverage(data, coverage, ref subtableDigest);
            }

            ChainCoverages? chain = null;
            if (subtableType == chainType && OpenType.U16(data, subtable) == 3)
            {
                chain = ChainCoverages.Read(data, subtable);
            }

            subtables[i] = new LookupSubtable(subtable, (byte)subtableType, subtableDigest,
                CoverageTable.Read(data, coverage), chain);
            digest.Union(subtableDigest);
        }

        bool reverse = !_isPositioning && count > 0 && subtables[0].Type == 8;
        return new LayoutLookup(subtables, flag, reverse, digest, _isPositioning);
    }

    // The coverage every subtable checks the current glyph against first, the one its digest is made from.
    private int PrimaryCoverage(ReadOnlySpan<byte> data, int subtable, int type)
    {
        int format = OpenType.U16(data, subtable);
        bool context = _isPositioning ? type == 7 : type == 5;
        bool chained = _isPositioning ? type == 8 : type == 6;
        if (context && format == 3)
        {
            return OpenType.Offset16(data, subtable, subtable + 6);
        }

        if (chained && format == 3)
        {
            int backtrack = OpenType.U16(data, subtable + 2);
            return OpenType.Offset16(data, subtable, subtable + 6 + (backtrack * 2));
        }

        if (type == 0 || type > 8)
        {
            return OpenType.Null;
        }

        return OpenType.Offset16(data, subtable, subtable + 2);
    }
}

/// <summary>The bits of a lookup's flag, LookupFlag.</summary>
internal static class LookupFlags
{
    public const int RightToLeft = 0x0001;
    public const int IgnoreBaseGlyphs = 0x0002;
    public const int IgnoreLigatures = 0x0004;
    public const int IgnoreMarks = 0x0008;
    public const int IgnoreFlags = 0x000E;
    public const int UseMarkFilteringSet = 0x0010;
    public const int MarkAttachmentType = 0xFF00;
}

/// <summary>
/// GDEF: glyph classes, mark attachment classes, mark glyph sets and the variation store GSUB's and GPOS's
/// variations come from, read as HarfBuzz's GDEF accelerator (Follows HarfBuzz 14.1.0's
/// src/OT/Layout/GDEF/GDEF.hh and src/hb-ot-layout.cc, Old MIT License), with its list of fonts whose GDEF is
/// set aside.
/// </summary>
internal sealed class GlyphDefinitions
{
    private static ReadOnlySpan<int> Blocklist =>
    [
        442, 2874, 42038, 430, 2874, 40662, 442, 2874, 39116, 430, 2874, 39374, 490, 3046, 41638,
        478, 3046, 41902, 898, 12554, 46470, 910, 12566, 47732, 928, 23298, 59332, 940, 23310, 60732,
        964, 23836, 60072, 976, 23832, 61456, 994, 24474, 60336, 1006, 24470, 61740, 1006, 24576, 61346,
        1018, 24572, 62828, 1006, 24576, 61352, 1018, 24572, 62834, 832, 7324, 47162, 844, 7302, 45474,
        180, 13054, 7254, 192, 12638, 7254, 192, 12690, 7254, 188, 248, 3852, 188, 264, 3426,
        1058, 47032, 11818, 1046, 47030, 12600, 1058, 71796, 16770, 1046, 71790, 17862, 1046, 71788, 17112,
        1058, 71794, 17514, 1330, 109904, 57938, 1330, 109904, 58972, 1004, 59092, 14836, 588, 5078, 14418,
        588, 5078, 14238, 894, 17162, 33960, 894, 17154, 34472, 816, 7868, 17052, 816, 7868, 17138,
    ];

    private readonly int _glyphClasses;
    private readonly int _markAttachClasses;
    private readonly int _markGlyphSets;
    private readonly int _markGlyphSetCount;
    private readonly ItemVariationStore? _store;
    private readonly ReadOnlyMemory<byte> _table;

    // GDEF's accelerator: the last glyphs' properties, in a cache of one part, and the glyphs each mark filtering
    // set may cover.
    private const int PropertiesPart = 0;
    private readonly ShapingCache _properties = new(1);
    private readonly GlyphDigest[] _markSetDigests;

    private GlyphDefinitions(ReadOnlyMemory<byte> table, int axisCount)
    {
        _table = table;
        ReadOnlySpan<byte> data = table.Span;
        int start = table.IsEmpty ? OpenType.Null : 0;
        uint version = OpenType.U32(data, start);
        _glyphClasses = OpenType.Offset16(data, start, start + 4);
        _markAttachClasses = OpenType.Offset16(data, start, start + 10);
        _markGlyphSets = version >= 0x00010002u ? OpenType.Offset16(data, start, start + 12) : OpenType.Null;
        _markGlyphSetCount = OpenType.U16(data, _markGlyphSets) == 1 ? OpenType.U16(data, _markGlyphSets + 2) : 0;
        _markSetDigests = new GlyphDigest[_markGlyphSetCount];
        for (int set = 0; set < _markGlyphSetCount; set++)
        {
            int coverage = OpenType.Offset32(data, _markGlyphSets, _markGlyphSets + 4 + (set * 4));
            OpenType.AddCoverage(data, coverage, ref _markSetDigests[set]);
        }

        int store = version >= 0x00010003u ? OpenType.Offset32(data, start, start + 14) : OpenType.Null;
        if (store != OpenType.Null)
        {
            var loaded = new ItemVariationStore();
            if (loaded.Load(data, store, axisCount) == FontError.None)
            {
                _store = loaded;
            }
        }

        HasGlyphClasses = _glyphClasses != OpenType.Null;
    }

    /// <summary>Whether GDEF classifies glyphs, has_glyph_classes.</summary>
    public bool HasGlyphClasses { get; }

    public static GlyphDefinitions Load(ReadOnlyMemory<byte> file, SfntDirectory? directory, int axisCount,
        int substitutionLength, int positioningLength)
    {
        ReadOnlySpan<byte> data = file.Span;
        if (directory is not null && directory.TryFind(OpenType.GdefTag, out SfntTable found) &&
            found.Length >= 12 && found.Offset + found.Length <= data.Length &&
            OpenType.U16(data, (int)found.Offset) == 1 &&
            !IsBlocklisted((int)found.Length, substitutionLength, positioningLength))
        {
            return new GlyphDefinitions(file.Slice((int)found.Offset, (int)found.Length), axisCount);
        }

        return new GlyphDefinitions(ReadOnlyMemory<byte>.Empty, axisCount);
    }

    private static bool IsBlocklisted(int length, int substitutionLength, int positioningLength)
    {
        ReadOnlySpan<int> list = Blocklist;
        for (int i = 0; i + 2 < list.Length; i += 3)
        {
            if (list[i] == length && list[i + 1] == substitutionLength && list[i + 2] == positioningLength)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A glyph's class and mark attachment class as glyph properties, GDEF::get_glyph_props.</summary>
    public int GlyphProps(uint glyph)
    {
        if (_properties.TryGet(PropertiesPart, glyph, out int cached))
        {
            return cached;
        }

        ReadOnlySpan<byte> data = _table.Span;
        int properties = OpenType.Class(data, _glyphClasses, glyph) switch
        {
            1 => GlyphProperties.BaseGlyph,
            2 => GlyphProperties.Ligature,
            3 => GlyphProperties.Mark | (OpenType.Class(data, _markAttachClasses, glyph) << 8),
            _ => 0,
        };
        if (!_table.IsEmpty)
        {
            _properties.Set(PropertiesPart, glyph, properties);
        }

        return properties;
    }

    /// <summary>Clears a mark filtering set past the sets GDEF has, sanitize_lookup_props.</summary>
    public int SanitizeLookupProps(int props)
    {
        if ((props & LookupFlags.UseMarkFilteringSet) != 0 && (props >>> 16) >= _markGlyphSetCount)
        {
            props &= ~LookupFlags.UseMarkFilteringSet;
        }

        return props;
    }

    public bool MarkSetCovers(int set, uint glyph)
    {
        ReadOnlySpan<byte> data = _table.Span;
        if ((uint)set >= (uint)_markGlyphSetCount || !_markSetDigests[set].MayHave(glyph))
        {
            return false;
        }

        int coverage = OpenType.Offset32(data, _markGlyphSets, _markGlyphSets + 4 + (set * 4));
        return OpenType.Coverage(data, coverage, glyph) != OpenType.NotCovered;
    }

    /// <summary>A delta from GDEF's variation store at a variation index, 0 for none or past the store.</summary>
    public float VariationDelta(uint index, ReadOnlySpan<int> coordinates)
    {
        ReadOnlySpan<byte> data = _table.Span;
        if (_store is null || index == 0xFFFFFFFFu)
        {
            return 0f;
        }

        return _store.GetDeltaFloat(data, (int)(index >> 16), (int)(index & 0xFFFF), coordinates);
    }
}
