namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// An item variation store, as avar 2 and HVAR keep one: the regions of the design space each master covers and,
/// per item, a delta for each region. Read as FreeType's tt_var_load_item_variation_store reads it (ttgxvar.c,
/// FreeType License), and as it does, a store that fails part way keeps what it read before: the data sets before
/// the one that failed still give their deltas and the rest give 0. The deltas themselves stay in the file.
/// </summary>
internal sealed class ItemVariationStore
{
    private const int MostRegions = 32768;

    private long[] _regions = [];
    private short[] _tableRegions = [];
    private int _regionCount;
    private VariationData[] _data = [];

    /// <summary>The axes each region spans: fvar's count, which the store must have.</summary>
    public int AxisCount { get; private set; }

    /// <summary>Whether FreeType would have a data array for the store, so avar 2 applies it.</summary>
    public bool HasData => _data.Length > 0;

    public int DataCount => _data.Length;

    /// <summary>How many items a data set has, 0 for one past the end or not read.</summary>
    public int ItemCount(int outer) => outer < _data.Length ? _data[outer].ItemCount : 0;

    /// <summary>FreeType's tt_var_load_item_variation_store at <paramref name="offset"/>.</summary>
    public FontError Load(ReadOnlySpan<byte> file, long offset, int axisCount)
    {
        var stream = new SfntStream(file, 0);
        if (!stream.Seek(offset) || !stream.ReadUInt16(out ushort format))
        {
            return FontError.Truncated;
        }

        if (format != 1)
        {
            return FontError.InvalidTable;
        }

        if (!stream.ReadUInt32(out uint regionOffset) || !stream.ReadUInt16(out ushort dataCount))
        {
            return FontError.Truncated;
        }

        if (dataCount == 0)
        {
            return FontError.InvalidTable;
        }

        if (!stream.EnterFrame(dataCount * 4L, out SfntFrame offsets))
        {
            return FontError.Truncated;
        }

        long dataOffsets = offsets.Cursor;
        if (!stream.Seek(offset + regionOffset)
            || !stream.ReadUInt16(out ushort storeAxes)
            || !stream.ReadUInt16(out ushort regionCount))
        {
            return FontError.Truncated;
        }

        if (axisCount >= 0 && storeAxes != axisCount)
        {
            return FontError.InvalidTable;
        }

        AxisCount = storeAxes;
        if (regionCount >= MostRegions)
        {
            return FontError.InvalidTable;
        }

        if (!stream.EnterFrame((long)regionCount * storeAxes * 6, out SfntFrame regions))
        {
            return FontError.InvalidTable;
        }

        _regionCount = regionCount;
        _regions = new long[regionCount * storeAxes * 3];
        _tableRegions = new short[regionCount * storeAxes * 3];
        for (int i = 0; i < regionCount * storeAxes; i++)
        {
            int start = regions.NextInt16();
            int peak = regions.NextInt16();
            int end = regions.NextInt16();
            _tableRegions[3 * i] = (short)start;
            _tableRegions[(3 * i) + 1] = (short)peak;
            _tableRegions[(3 * i) + 2] = (short)end;

            // FreeType tags an invalid range at once with a peak of 0, which leaves its axis out of the scalar.
            if ((start < 0 && end > 0) || start > peak || peak > end)
            {
                peak = 0;
            }

            _regions[3 * i] = start * 4L;
            _regions[(3 * i) + 1] = peak * 4L;
            _regions[(3 * i) + 2] = end * 4L;
        }

        _data = new VariationData[dataCount];
        for (int i = 0; i < dataCount; i++)
        {
            _data[i] = new VariationData();
        }

        for (int i = 0; i < dataCount; i++)
        {
            long data = offset + BigEndian.UInt32(file, (int)dataOffsets + (4 * i));
            FontError error = LoadData(ref stream, data, i, file.Length);
            if (error != FontError.None)
            {
                return error;
            }
        }

        return FontError.None;
    }

    // One data set, its fields kept as FreeType sets them so that one that fails gives no deltas.
    private FontError LoadData(ref SfntStream stream, long at, int index, int fileLength)
    {
        if (!stream.Seek(at)
            || !stream.ReadUInt16(out ushort itemCount)
            || !stream.ReadUInt16(out ushort wordDeltaCount)
            || !stream.ReadUInt16(out ushort regionIndexCount))
        {
            return FontError.Truncated;
        }

        bool longWords = (wordDeltaCount & 0x8000) != 0;
        int words = wordDeltaCount & 0x7FFF;
        if (words > regionIndexCount || regionIndexCount > _regionCount)
        {
            return FontError.InvalidTable;
        }

        VariationData data = _data[index];
        data.RegionIndices = new ushort[regionIndexCount];
        data.WordDeltaCount = words;
        data.LongWords = longWords;
        if (!stream.EnterFrame(regionIndexCount * 2L, out SfntFrame indices))
        {
            return FontError.InvalidTable;
        }

        for (int j = 0; j < regionIndexCount; j++)
        {
            ushort region = indices.NextUInt16();
            data.RegionIndices[j] = region;
            if (region >= _regionCount)
            {
                return FontError.InvalidTable;
            }
        }

        long perItem = (long)(words + regionIndexCount) * (longWords ? 2 : 1);
        long length = itemCount * perItem;
        if (!SfntStream.FrameFits(fileLength, stream.Position, length))
        {
            return FontError.InvalidTable;
        }

        data.DeltaSets = stream.Position;
        stream.Position += length;
        data.ItemCount = itemCount;
        return FontError.None;
    }

    /// <summary>
    /// FreeType's tt_var_get_item_delta: the item's deltas, each scaled by how far <paramref name="coordinates"/>
    /// lie within its region, summed in 64 bits and rounded to a whole unit.
    /// </summary>
    public int GetDelta(ReadOnlySpan<byte> file, int outer, int inner, ReadOnlySpan<long> coordinates)
    {
        // OpenType 1.8.4: no variation data for the item.
        if (outer == 0xFFFF && inner == 0xFFFF)
        {
            return 0;
        }

        if (outer >= _data.Length)
        {
            return 0;
        }

        VariationData data = _data[outer];
        if (inner >= data.ItemCount || data.RegionIndices.Length == 0)
        {
            return 0;
        }

        int shiftBase = data.LongWords ? 2 : 1;
        long perItem = (long)(data.WordDeltaCount + data.RegionIndices.Length) * shiftBase;
        long at = data.DeltaSets + (perItem * inner);
        long sum = 0;
        for (int master = 0; master < data.RegionIndices.Length; master++)
        {
            long scalar = Scalar(data.RegionIndices[master], coordinates);
            bool word = master < data.WordDeltaCount;
            int size = word ? shiftBase * 2 : shiftBase;
            if (scalar != 0)
            {
                int delta = size switch
                {
                    4 => BigEndian.Int32(file, (int)at),
                    2 => BigEndian.Int16(file, (int)at),
                    _ => (sbyte)file[(int)at],
                };
                sum = unchecked(sum + ((long)delta * (int)scalar));
            }

            at += size;
        }

        // ft_round_and_shift16: the sum is cut to 32 bits before it is shifted.
        return unchecked((int)(sum + 0x8000)) >> 16;
    }

    /// <summary>
    /// HarfBuzz's ItemVariationStore::get_delta (hb-ot-layout-common.hh, Old MIT License), the delta COLR's and
    /// MVAR's values vary by: summed in single floats, each region's scalar worked out from 2.14 coordinates and the
    /// regions as the table has them. An axis past the coordinates is at 0.
    /// </summary>
    public float GetDeltaFloat(ReadOnlySpan<byte> file, int outer, int inner, ReadOnlySpan<int> coordinates)
    {
        if (outer < 0 || outer >= _data.Length)
        {
            return 0f;
        }

        VariationData data = _data[outer];
        if (inner < 0 || inner >= data.ItemCount || data.RegionIndices.Length == 0)
        {
            return 0f;
        }

        int shiftBase = data.LongWords ? 2 : 1;
        long perItem = (long)(data.WordDeltaCount + data.RegionIndices.Length) * shiftBase;
        long at = data.DeltaSets + (perItem * inner);
        float sum = 0f;
        for (int master = 0; master < data.RegionIndices.Length; master++)
        {
            float scalar = RegionScalar(data.RegionIndices[master], coordinates);
            bool word = master < data.WordDeltaCount;
            int size = word ? shiftBase * 2 : shiftBase;
            if (scalar != 0f)
            {
                int delta = size switch
                {
                    4 => BigEndian.Int32(file, (int)at),
                    2 => BigEndian.Int16(file, (int)at),
                    _ => (sbyte)file[(int)at],
                };
                sum += scalar * delta;
            }

            at += size;
        }

        return sum;
    }

    // VarRegionList::evaluate: the product of each axis's VarRegionAxis::evaluate, 0 at the first axis outside.
    private float RegionScalar(int region, ReadOnlySpan<int> coordinates)
    {
        float scalar = 1f;
        int first = region * AxisCount * 3;
        for (int axis = 0; axis < AxisCount; axis++)
        {
            int coordinate = axis < coordinates.Length ? coordinates[axis] : 0;
            int start = _tableRegions[first + (3 * axis)];
            int peak = _tableRegions[first + (3 * axis) + 1];
            int end = _tableRegions[first + (3 * axis) + 2];
            if (peak == 0 || coordinate == peak)
            {
                continue;
            }

            if (coordinate == 0)
            {
                return 0f;
            }

            // A range out of order, or one across 0, counts as the whole axis.
            if (start > peak || peak > end || (start < 0 && end > 0))
            {
                continue;
            }

            if (coordinate <= start || end <= coordinate)
            {
                return 0f;
            }

            float factor = coordinate < peak
                ? (float)(coordinate - start) / (peak - start)
                : (float)(end - coordinate) / (end - peak);
            scalar *= factor;
        }

        return scalar;
    }

    // FreeType's tt_calculate_scalar: how far the coordinates lie within a region, the product of each axis's.
    private long Scalar(int region, ReadOnlySpan<long> coordinates)
    {
        long scalar = 0x10000;
        int first = region * AxisCount * 3;
        for (int axis = 0; axis < AxisCount; axis++)
        {
            long coordinate = coordinates[axis];
            long start = _regions[first + (3 * axis)];
            long peak = _regions[first + (3 * axis) + 1];
            long end = _regions[first + (3 * axis) + 2];
            if (peak == coordinate || peak == 0)
            {
                continue;
            }

            if (coordinate <= start || coordinate >= end)
            {
                return 0;
            }

            scalar = coordinate < peak
                ? FixedMath.MulDiv(scalar, coordinate - start, peak - start)
                : FixedMath.MulDiv(scalar, end - coordinate, end - peak);
        }

        return scalar;
    }

    // One item variation data set: its regions and where its rows of deltas are in the file.
    private sealed class VariationData
    {
        public ushort[] RegionIndices = [];
        public int WordDeltaCount;
        public bool LongWords;
        public long DeltaSets;
        public int ItemCount;
    }
}

/// <summary>
/// A delta-set index map, as avar 2 and HVAR keep one: each glyph's or axis's outer and inner index into an item
/// variation store. Read as FreeType's tt_var_load_delta_set_index_mapping reads it, and as it does, a map that
/// fails part way keeps the entries it read, the rest left 0.
/// </summary>
internal sealed class DeltaSetIndexMap
{
    private ushort[] _outer = [];
    private ushort[] _inner = [];

    /// <summary>Whether FreeType has the map's arrays: it has none for a map of no entries.</summary>
    public bool Present => _inner.Length > 0;

    /// <summary>The indices for entry <paramref name="index"/>, the last entry's past the end.</summary>
    public void Get(int index, out int outer, out int inner)
    {
        int entry = Math.Min(index, _inner.Length - 1);
        outer = _outer[entry];
        inner = _inner[entry];
    }

    /// <summary>FreeType's tt_var_load_delta_set_index_mapping at <paramref name="offset"/>.</summary>
    public FontError Load(ReadOnlySpan<byte> file, long offset, ItemVariationStore store, long tableLength)
    {
        var stream = new SfntStream(file, 0);
        if (!stream.Seek(offset) || !stream.ReadByte(out byte format) || !stream.ReadByte(out byte entryFormat))
        {
            return FontError.Truncated;
        }

        long count;
        if (format == 0)
        {
            if (!stream.ReadUInt16(out ushort shortCount))
            {
                return FontError.Truncated;
            }

            count = shortCount;
        }
        else if (format == 1)
        {
            if (!stream.ReadUInt32(out uint longCount))
            {
                return FontError.Truncated;
            }

            count = longCount;
        }
        else
        {
            return FontError.InvalidTable;
        }

        if ((entryFormat & 0xC0) != 0)
        {
            return FontError.InvalidTable;
        }

        int entrySize = ((entryFormat & 0x30) >> 4) + 1;
        int innerBits = (entryFormat & 0x0F) + 1;
        uint innerMask = (1u << innerBits) - 1;
        if (count * entrySize > tableLength)
        {
            return FontError.InvalidTable;
        }

        _outer = new ushort[count];
        _inner = new ushort[count];
        if (!stream.EnterFrame(count * entrySize, out SfntFrame entries))
        {
            return FontError.InvalidTable;
        }

        for (long i = 0; i < count; i++)
        {
            uint data = 0;
            for (int j = 0; j < entrySize; j++)
            {
                data = (data << 8) | entries.NextByte();
            }

            // OpenType 1.8.4: no variation data for the item.
            if (data == 0xFFFFFFFF)
            {
                _outer[i] = 0xFFFF;
                _inner[i] = 0xFFFF;
                continue;
            }

            uint outer = data >> innerBits;
            if (outer >= store.DataCount)
            {
                return FontError.InvalidTable;
            }

            _outer[i] = (ushort)outer;
            uint inner = data & innerMask;
            if (inner >= store.ItemCount((int)outer))
            {
                return FontError.InvalidTable;
            }

            _inner[i] = (ushort)inner;
        }

        return FontError.None;
    }
}
