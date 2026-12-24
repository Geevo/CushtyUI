// Follows FreeType 2.14.3's src/cff/cffload.c, the 64-bit build (FreeType License; David Turner, Robert Wilhelm
// and Werner Lemberg).

using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// A CFF2 font's item variation store as FreeType's cff_vstore_load reads it: the regions' axis ranges and, for
/// each item variation data, the regions it blends. CFF2 has no delta sets, so those aren't read.
/// </summary>
internal sealed class CffVariationStore
{
    /// <summary>The store of a font without one.</summary>
    public static readonly CffVariationStore Empty = new(0, 0, [], []);

    private CffVariationStore(int axisCount, int regionCount, long[] regions, ushort[][] data)
    {
        AxisCount = axisCount;
        RegionCount = regionCount;
        Regions = regions;
        Data = data;
    }

    public int AxisCount { get; }

    public int RegionCount { get; }

    /// <summary>Each region's start, peak and end on each axis in 16.16, a region after another.</summary>
    public long[] Regions { get; }

    /// <summary>The region indices of each item variation data.</summary>
    public ushort[][] Data { get; }

    /// <summary>
    /// cff_vstore_load at <paramref name="offset"/> from the CFF2 table; none for an offset of 0. A range that
    /// doesn't make sense, peaking outside itself or crossing 0, is given a peak of 0 and so counts for nothing.
    /// </summary>
    public static FontError Read(ReadOnlySpan<byte> file, long tableOffset, ulong offset, out CffVariationStore store)
    {
        store = Empty;
        if (offset == 0)
        {
            return FontError.None;
        }

        // The store starts after a 16-bit length FreeType skips.
        var stream = new SfntStream(file, 0);
        if (!stream.Seek(unchecked(tableOffset + (long)offset)) || !stream.Skip(2))
        {
            return FontError.Truncated;
        }

        long storeStart = stream.Position;
        if (!stream.ReadUInt16(out ushort format))
        {
            return FontError.Truncated;
        }

        if (format != 1)
        {
            return FontError.InvalidFileFormat;
        }

        if (!stream.ReadUInt32(out uint regionListOffset) || !stream.ReadUInt16(out ushort dataCount))
        {
            return FontError.Truncated;
        }

        var dataOffsets = new uint[dataCount];
        for (int i = 0; i < dataCount; i++)
        {
            if (!stream.ReadUInt32(out dataOffsets[i]))
            {
                return FontError.Truncated;
            }
        }

        if (!stream.Seek(storeStart + regionListOffset)
            || !stream.ReadUInt16(out ushort axisCount)
            || !stream.ReadUInt16(out ushort regionCount))
        {
            return FontError.Truncated;
        }

        // Every region's ranges must be in the file, or reading them fails part way, as FreeType's does.
        long regionBytes = 6L * axisCount * regionCount;
        if (regionBytes > file.Length - stream.Position)
        {
            return FontError.Truncated;
        }

        var regions = new long[3 * axisCount * regionCount];
        int at = 0;
        for (int i = 0; i < regionCount * axisCount; i++)
        {
            if (!stream.ReadUInt16(out ushort startBits)
                || !stream.ReadUInt16(out ushort peakBits)
                || !stream.ReadUInt16(out ushort endBits))
            {
                return FontError.Truncated;
            }

            int start = (short)startBits;
            int peak = (short)peakBits;
            int end = (short)endBits;
            if ((start < 0 && end > 0) || start > peak || peak > end)
            {
                peak = 0;
            }

            regions[at++] = FromF2Dot14(start);
            regions[at++] = FromF2Dot14(peak);
            regions[at++] = FromF2Dot14(end);
        }

        var data = new ushort[dataCount][];
        for (int i = 0; i < dataCount; i++)
        {
            // Past itemCount and shortDeltaCount, which CFF2 doesn't use.
            if (!stream.Seek(storeStart + dataOffsets[i]) || !stream.Skip(4))
            {
                return FontError.Truncated;
            }

            if (!stream.ReadUInt16(out ushort indexCount))
            {
                return FontError.Truncated;
            }

            var indices = new ushort[indexCount];
            for (int j = 0; j < indexCount; j++)
            {
                if (!stream.ReadUInt16(out indices[j]))
                {
                    return FontError.Truncated;
                }
            }

            data[i] = indices;
        }

        store = new CffVariationStore(axisCount, regionCount, regions, data);
        return FontError.None;
    }

    // FT_fdot14ToFixed: the 2.14 value shifted as unsigned, so a negative one keeps its sign in a long only through
    // the cast FreeType makes.
    private static long FromF2Dot14(int value) => (long)((ulong)(long)value << 2);
}

/// <summary>
/// A subfont's blend vector, FreeType's CFF_BlendRec: the weight of the default and of each region of one item
/// variation data at the font's normalised coordinates, kept until those or the data change.
/// </summary>
internal sealed class CffBlend
{
    private int[] _vector = new int[8];
    private long[] _lastNormalized = new long[4];
    private int _lastNormalizedLength;
    private uint _lastIndex;
    private bool _built;

    /// <summary>How many weights the vector has: the default's and one a region.</summary>
    public int Length { get; private set; }

    /// <summary>Whether a blend has been read in the Private DICT, after which vsindex may not come.</summary>
    public bool Used { get; set; }

    public ReadOnlySpan<int> Vector => _vector.AsSpan(0, Length);

    /// <summary>cff_blend_check_vector: whether the vector was built for other data or coordinates.</summary>
    public bool NeedsBuilding(uint index, ReadOnlySpan<long> normalized)
    {
        return !_built
            || _lastIndex != index
            || _lastNormalizedLength != normalized.Length
            || (normalized.Length != 0 && !normalized.SequenceEqual(_lastNormalized.AsSpan(0, normalized.Length)));
    }

    /// <summary>
    /// cff_blend_build_vector: each region's weight, the product over its axes of how far into its range the
    /// coordinate is; with no coordinates, the default alone. Data or a region past the store's is refused.
    /// </summary>
    public FontError Build(CffVariationStore store, uint index, ReadOnlySpan<long> normalized)
    {
        _built = false;
        if (normalized.Length != 0 && normalized.Length != store.AxisCount)
        {
            return FontError.InvalidFileFormat;
        }

        if (index >= (uint)store.Data.Length)
        {
            return FontError.InvalidFileFormat;
        }

        ushort[] regions = store.Data[index];
        int length = regions.Length + 1;
        if (length > _vector.Length)
        {
            _vector = new int[Math.Max(length, _vector.Length * 2)];
        }

        Length = length;
        _vector[0] = 0x10000;
        for (int master = 1; master < length; master++)
        {
            int region = regions[master - 1];
            if (region >= store.RegionCount)
            {
                return FontError.InvalidFileFormat;
            }

            if (normalized.Length == 0)
            {
                _vector[master] = 0;
                continue;
            }

            _vector[master] = Weight(store, region, normalized);
        }

        _lastIndex = index;
        if (normalized.Length != 0)
        {
            if (normalized.Length > _lastNormalized.Length)
            {
                _lastNormalized = new long[normalized.Length];
            }

            normalized.CopyTo(_lastNormalized);
        }

        _lastNormalizedLength = normalized.Length;
        _built = true;
        return FontError.None;
    }

    // The inner loop of cff_blend_build_vector over one region's axes, in FreeType's FT_Int32 weights.
    private static int Weight(CffVariationStore store, int region, ReadOnlySpan<long> normalized)
    {
        long weight = 0x10000;
        int at = 3 * store.AxisCount * region;
        for (int j = 0; j < normalized.Length; j++, at += 3)
        {
            long start = store.Regions[at];
            long peak = store.Regions[at + 1];
            long end = store.Regions[at + 2];
            long coordinate = normalized[j];
            if (peak == coordinate || peak == 0)
            {
                continue;
            }

            if (coordinate <= start || coordinate >= end)
            {
                return 0;
            }

            // FreeType stores each step in its FT_Int32 vector before the next.
            weight = coordinate < peak
                ? (int)FixedMath.MulDiv(weight, coordinate - start, peak - start)
                : (int)FixedMath.MulDiv(weight, end - coordinate, end - peak);
        }

        return (int)weight;
    }
}
