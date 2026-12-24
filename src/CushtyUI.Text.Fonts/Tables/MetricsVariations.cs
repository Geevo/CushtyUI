namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// MVAR as HarfBuzz reads it (hb-ot-var-mvar-table.hh, Old MIT License): a record per metric, by its tag, of where
/// its delta is in the item variation store. HarfBuzz finds a record by binary search, as the records are sorted by
/// tag. A table its checks refuse varies nothing, and one whose store doesn't load gives each metric a delta of 0,
/// as HarfBuzz's offset to a store it refuses then reads as none.
/// </summary>
internal sealed class MetricsVariations
{
    private const int HeaderSize = 12;
    private const int SmallestRecord = 8;

    private readonly long _records;
    private readonly int _recordSize;
    private readonly int _recordCount;
    private readonly ItemVariationStore? _store;

    private MetricsVariations(long records, int recordSize, int recordCount, ItemVariationStore? store)
    {
        _records = records;
        _recordSize = recordSize;
        _recordCount = recordCount;
        _store = store;
    }

    /// <summary>The face's MVAR, or null where it has none or HarfBuzz's checks refuse it.</summary>
    public static MetricsVariations? Read(ReadOnlySpan<byte> file, SfntTable table)
    {
        if (table.Length < HeaderSize || SfntRead.UInt16(file, table.Offset) != 1)
        {
            return null;
        }

        int recordSize = SfntRead.UInt16(file, table.Offset + 6);
        int recordCount = SfntRead.UInt16(file, table.Offset + 8);
        int storeOffset = SfntRead.UInt16(file, table.Offset + 10);
        if (recordSize < SmallestRecord || HeaderSize + ((long)recordSize * recordCount) > table.Length)
        {
            return null;
        }

        ItemVariationStore? store = null;
        if (storeOffset != 0)
        {
            store = new ItemVariationStore();
            if (store.Load(file, table.Offset + storeOffset, axisCount: -1) != FontError.None)
            {
                store = null;
            }
        }

        return new MetricsVariations(table.Offset + HeaderSize, recordSize, recordCount, store);
    }

    /// <summary>MVAR::get_var: the metric's delta at 2.14 coordinates, 0 where it has no record.</summary>
    public float Delta(ReadOnlySpan<byte> file, uint tag, ReadOnlySpan<int> coordinates)
    {
        int low = 0;
        int high = _recordCount - 1;
        while (low <= high)
        {
            int middle = (int)(((uint)low + (uint)high) / 2);
            long record = _records + ((long)middle * _recordSize);
            uint found = SfntRead.UInt32(file, record);
            if (tag < found)
            {
                high = middle - 1;
            }
            else if (tag > found)
            {
                low = middle + 1;
            }
            else
            {
                return _store is null
                    ? 0f
                    : _store.GetDeltaFloat(
                        file, SfntRead.UInt16(file, record + 4), SfntRead.UInt16(file, record + 6), coordinates);
            }
        }

        return 0f;
    }
}
