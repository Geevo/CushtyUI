namespace CushtyUI.Text.Fonts.Tables;

/// <summary>Gradient extend mode in COLR v1 ColorLine, numbered as OpenType and HarfBuzz hb_paint_extend_t.</summary>
internal enum ColorExtendMode : byte
{
    Pad = 0,
    Repeat = 1,
    Reflect = 2,
}

/// <summary>Composite mode in COLR v1 PaintComposite, numbered as OpenType and hb_paint_composite_mode_t.</summary>
internal enum ColorCompositeMode : byte
{
    Clear = 0,
    Src = 1,
    Dest = 2,
    SrcOver = 3,
    DestOver = 4,
    SrcIn = 5,
    DestIn = 6,
    SrcOut = 7,
    DestOut = 8,
    SrcAtop = 9,
    DestAtop = 10,
    Xor = 11,
    Plus = 12,
    Screen = 13,
    Overlay = 14,
    Darken = 15,
    Lighten = 16,
    ColorDodge = 17,
    ColorBurn = 18,
    HardLight = 19,
    SoftLight = 20,
    Difference = 21,
    Exclusion = 22,
    Multiply = 23,
    HslHue = 24,
    HslSaturation = 25,
    HslColor = 26,
    HslLuminosity = 27,
}

/// <summary>
/// The CPAL (Colour Palette) table: validates offsets and reads BGRA colour records for any palette and entry index.
/// </summary>
internal sealed class ColorPaletteTable
{
    private const int HeaderLength = 12;

    private readonly long _tableOffset;
    private readonly long _tableLength;
    private readonly long _colorsOffset;
    private readonly int _colorCount;

    private ColorPaletteTable(
        long tableOffset,
        long tableLength,
        int paletteCount,
        int entryCount,
        int colorCount,
        long colorsOffset)
    {
        _tableOffset = tableOffset;
        _tableLength = tableLength;
        PaletteCount = paletteCount;
        EntryCount = entryCount;
        _colorCount = colorCount;
        _colorsOffset = colorsOffset;
    }

    public int PaletteCount { get; }

    public int EntryCount { get; }

    public static ColorPaletteTable? Load(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.ColorPalettes, out SfntTable table)
            || table.Length < HeaderLength
            || !BigEndian.Fits(file.Length, table.Offset, table.Length))
        {
            return null;
        }

        int at = (int)table.Offset;
        ushort version = BigEndian.UInt16(file, at);
        int entries = BigEndian.UInt16(file, at + 2);
        int palettes = BigEndian.UInt16(file, at + 4);
        int colors = BigEndian.UInt16(file, at + 6);
        long colorsOffset = BigEndian.UInt32(file, at + 8);
        if (version > 1
            || palettes == 0
            || entries == 0
            || HeaderLength + ((long)palettes * 2) > table.Length
            || colorsOffset >= table.Length
            || (long)colors * 4 > table.Length - colorsOffset
            || entries > colors)
        {
            return null;
        }

        return new ColorPaletteTable(table.Offset, table.Length, palettes, entries, colors, colorsOffset);
    }

    /// <summary>
    /// Reads the unpremultiplied BGRA colour (B | G&lt;&lt;8 | R&lt;&lt;16 | A&lt;&lt;24) at
    /// (<paramref name="paletteIndex"/>, <paramref name="colorIndex"/>). Returns false if out of range.
    /// </summary>
    public bool TryGetColor(ReadOnlySpan<byte> file, int paletteIndex, ushort colorIndex, out uint bgra)
    {
        bgra = 0;
        if (paletteIndex < 0 || paletteIndex >= PaletteCount)
        {
            paletteIndex = 0;
        }

        if (colorIndex >= EntryCount)
        {
            return false;
        }

        long indexAt = _tableOffset + HeaderLength + ((long)paletteIndex * 2);
        if (indexAt + 2 > _tableOffset + _tableLength)
        {
            return false;
        }

        int firstRecord = BigEndian.UInt16(file, (int)indexAt);
        int recordIndex = firstRecord + colorIndex;
        if (recordIndex < 0 || recordIndex >= _colorCount)
        {
            return false;
        }

        long colorAt = _tableOffset + _colorsOffset + ((long)recordIndex * 4);
        if (colorAt + 4 > _tableOffset + _tableLength)
        {
            return false;
        }

        // CPAL stores bytes in B, G, R, A order.
        int at = (int)colorAt;
        bgra = file[at]
            | ((uint)file[at + 1] << 8)
            | ((uint)file[at + 2] << 16)
            | ((uint)file[at + 3] << 24);
        return true;
    }
}

/// <summary>
/// The COLR (Color) table, supporting both v0 (BaseGlyphRecord + LayerRecord) and v1 (BaseGlyphList, LayerList,
/// ClipList, VarIndexMap and ItemVariationStore).
/// </summary>
internal sealed class ColorGlyphTable
{
    public const uint NoVariationIndex = 0xFFFFFFFF;

    private const int V0HeaderLength = 14;
    private const int V1HeaderLength = 34;

    private readonly long _tableOffset;
    private readonly long _tableLength;
    private readonly ushort _version;

    // v0 fields
    private readonly int _v0BaseCount;
    private readonly long _v0BaseOffset;
    private readonly long _v0LayersOffset;
    private readonly int _v0LayerCount;

    // v1 fields
    private readonly long _baseGlyphListOffset;
    private readonly uint _baseGlyphListCount;
    private readonly long _layerListOffset;
    private readonly uint _layerListCount;
    private readonly long _clipListOffset;
    private readonly uint _clipListCount;
    private readonly long _varIndexMapOffset;
    private readonly long _varStoreOffset;

    private bool _variationsLoaded;
    private ItemVariationStore? _varStore;
    private DeltaSetIndexMap? _varIndexMap;

    private ColorGlyphTable(
        long tableOffset,
        long tableLength,
        ushort version,
        int v0BaseCount,
        long v0BaseOffset,
        long v0LayersOffset,
        int v0LayerCount,
        long baseGlyphListOffset,
        uint baseGlyphListCount,
        long layerListOffset,
        uint layerListCount,
        long clipListOffset,
        uint clipListCount,
        long varIndexMapOffset,
        long varStoreOffset)
    {
        _tableOffset = tableOffset;
        _tableLength = tableLength;
        _version = version;
        _v0BaseCount = v0BaseCount;
        _v0BaseOffset = v0BaseOffset;
        _v0LayersOffset = v0LayersOffset;
        _v0LayerCount = v0LayerCount;
        _baseGlyphListOffset = baseGlyphListOffset;
        _baseGlyphListCount = baseGlyphListCount;
        _layerListOffset = layerListOffset;
        _layerListCount = layerListCount;
        _clipListOffset = clipListOffset;
        _clipListCount = clipListCount;
        _varIndexMapOffset = varIndexMapOffset;
        _varStoreOffset = varStoreOffset;
    }

    public long TableOffset => _tableOffset;

    public long TableLimit => _tableOffset + _tableLength;

    public ushort Version => _version;

    public static ColorGlyphTable? Load(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.Color, out SfntTable table)
            || table.Length < V0HeaderLength
            || !BigEndian.Fits(file.Length, table.Offset, table.Length))
        {
            return null;
        }

        int at = (int)table.Offset;
        long size = table.Length;
        ushort version = BigEndian.UInt16(file, at);
        if (version > 1)
        {
            return null;
        }

        int v0BaseCount = BigEndian.UInt16(file, at + 2);
        long v0BaseOffset = BigEndian.UInt32(file, at + 4);
        long v0LayersOffset = BigEndian.UInt32(file, at + 8);
        int v0LayerCount = BigEndian.UInt16(file, at + 12);

        if (v0BaseCount > 0 && (v0BaseOffset >= size || (size - v0BaseOffset) / 6 < v0BaseCount))
        {
            v0BaseCount = 0;
        }

        if (v0LayerCount > 0 && (v0LayersOffset >= size || (size - v0LayersOffset) / 4 < v0LayerCount))
        {
            v0LayerCount = 0;
        }

        long baseGlyphListOffset = 0;
        uint baseGlyphListCount = 0;
        long layerListOffset = 0;
        uint layerListCount = 0;
        long clipListOffset = 0;
        uint clipListCount = 0;
        long varIndexMapOffset = 0;
        long varStoreOffset = 0;

        if (version >= 1 && size >= V1HeaderLength)
        {
            long baseList = BigEndian.UInt32(file, at + 14);
            if (baseList > 0 && baseList + 4 <= size)
            {
                uint count = BigEndian.UInt32(file, at + (int)baseList);
                if (count <= (ulong)((size - baseList - 4) / 6))
                {
                    baseGlyphListOffset = baseList;
                    baseGlyphListCount = count;
                }
            }

            long layers = BigEndian.UInt32(file, at + 18);
            if (layers > 0 && layers + 4 <= size)
            {
                uint count = BigEndian.UInt32(file, at + (int)layers);
                if (count <= (ulong)((size - layers - 4) / 4))
                {
                    layerListOffset = layers;
                    layerListCount = count;
                }
            }

            long clips = BigEndian.UInt32(file, at + 22);
            if (clips > 0 && clips + 5 <= size)
            {
                byte format = file[at + (int)clips];
                uint count = BigEndian.UInt32(file, at + (int)clips + 1);
                if (format == 1 && count <= (ulong)((size - clips - 5) / 7))
                {
                    clipListOffset = clips;
                    clipListCount = count;
                }
            }

            long map = BigEndian.UInt32(file, at + 26);
            if (map > 0 && map < size)
            {
                varIndexMapOffset = map;
            }

            long store = BigEndian.UInt32(file, at + 30);
            if (store > 0 && store < size)
            {
                varStoreOffset = store;
            }
        }

        return new ColorGlyphTable(
            table.Offset,
            size,
            version,
            v0BaseCount,
            v0BaseOffset,
            v0LayersOffset,
            v0LayerCount,
            baseGlyphListOffset,
            baseGlyphListCount,
            layerListOffset,
            layerListCount,
            clipListOffset,
            clipListCount,
            varIndexMapOffset,
            varStoreOffset);
    }

    public bool HasGlyph(ReadOnlySpan<byte> file, uint glyph)
    {
        return TryFindV1Paint(file, glyph, out _) || TryFindV0Layers(file, glyph, out _, out _);
    }

    /// <summary>Finds a COLR v1 BaseGlyphPaintRecord for <paramref name="glyph"/> (whole-file paint offset).</summary>
    public bool TryFindV1Paint(ReadOnlySpan<byte> file, uint glyph, out long paintOffset)
    {
        paintOffset = 0;
        if (_version < 1 || _baseGlyphListCount == 0 || glyph > ushort.MaxValue)
        {
            return false;
        }

        long listStart = _tableOffset + _baseGlyphListOffset;
        long recordsStart = listStart + 4;
        uint low = 0;
        uint high = _baseGlyphListCount;
        while (low < high)
        {
            uint mid = low + ((high - low) >> 1);
            int at = (int)(recordsStart + (mid * 6L));
            uint midGlyph = BigEndian.UInt16(file, at);
            if (midGlyph < glyph)
            {
                low = mid + 1;
            }
            else if (midGlyph > glyph)
            {
                high = mid;
            }
            else
            {
                uint rel = BigEndian.UInt32(file, at + 2);
                long abs = listStart + rel;
                if (rel == 0 || abs >= TableLimit)
                {
                    return false;
                }

                paintOffset = abs;
                return true;
            }
        }

        return false;
    }

    /// <summary>Finds a COLR v0 BaseGlyphRecord for <paramref name="glyph"/>.</summary>
    public bool TryFindV0Layers(ReadOnlySpan<byte> file, uint glyph, out int firstLayer, out int layerCount)
    {
        firstLayer = 0;
        layerCount = 0;
        if (_v0BaseCount == 0 || _v0LayerCount == 0 || glyph > ushort.MaxValue)
        {
            return false;
        }

        long recordsStart = _tableOffset + _v0BaseOffset;
        int low = 0;
        int high = _v0BaseCount;
        while (low < high)
        {
            int mid = low + ((high - low) >> 1);
            int at = (int)(recordsStart + (mid * 6L));
            uint midGlyph = BigEndian.UInt16(file, at);
            if (midGlyph < glyph)
            {
                low = mid + 1;
            }
            else if (midGlyph > glyph)
            {
                high = mid;
            }
            else
            {
                int first = BigEndian.UInt16(file, at + 2);
                int count = BigEndian.UInt16(file, at + 4);
                if (count == 0 || first + count > _v0LayerCount)
                {
                    return false;
                }

                firstLayer = first;
                layerCount = count;
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads one COLR v0 LayerRecord (glyphId and paletteIndex).</summary>
    public bool TryGetV0Layer(ReadOnlySpan<byte> file, int layerIndex, out uint glyph, out ushort paletteIndex)
    {
        glyph = 0;
        paletteIndex = 0;
        if (layerIndex < 0 || layerIndex >= _v0LayerCount)
        {
            return false;
        }

        int at = (int)(_tableOffset + _v0LayersOffset + (layerIndex * 4L));
        glyph = BigEndian.UInt16(file, at);
        paletteIndex = BigEndian.UInt16(file, at + 2);
        return true;
    }

    /// <summary>Reads one COLR v1 LayerList paint offset (whole-file offset).</summary>
    public bool TryGetV1LayerPaint(ReadOnlySpan<byte> file, uint layerIndex, out long paintOffset)
    {
        paintOffset = 0;
        if (_layerListOffset == 0 || layerIndex >= _layerListCount)
        {
            return false;
        }

        long listStart = _tableOffset + _layerListOffset;
        int at = (int)(listStart + 4 + (layerIndex * 4L));
        uint rel = BigEndian.UInt32(file, at);
        long abs = listStart + rel;
        if (rel == 0 || abs >= TableLimit)
        {
            return false;
        }

        paintOffset = abs;
        return true;
    }

    /// <summary>Reads the COLR v1 ClipBox for <paramref name="glyph"/>, if any, with variations applied.</summary>
    public bool TryGetClipBox(
        ReadOnlySpan<byte> file,
        uint glyph,
        ReadOnlySpan<int> coords,
        out float xMin,
        out float yMin,
        out float xMax,
        out float yMax)
    {
        xMin = 0f;
        yMin = 0f;
        xMax = 0f;
        yMax = 0f;
        if (_clipListOffset == 0 || _clipListCount == 0 || glyph > ushort.MaxValue)
        {
            return false;
        }

        long listStart = _tableOffset + _clipListOffset;
        long recordsStart = listStart + 5;
        uint low = 0;
        uint high = _clipListCount;
        while (low < high)
        {
            uint mid = low + ((high - low) >> 1);
            int at = (int)(recordsStart + (mid * 7L));
            uint startGlyph = BigEndian.UInt16(file, at);
            uint endGlyph = BigEndian.UInt16(file, at + 2);
            if (glyph < startGlyph)
            {
                high = mid;
            }
            else if (glyph > endGlyph)
            {
                low = mid + 1;
            }
            else
            {
                uint rel = BigEndian.UInt24(file, at + 4);
                long boxAt = listStart + rel;
                if (rel == 0 || boxAt + 9 > TableLimit)
                {
                    return false;
                }

                int box = (int)boxAt;
                byte format = file[box];
                if (format is not (1 or 2))
                {
                    return false;
                }

                xMin = BigEndian.Int16(file, box + 1);
                yMin = BigEndian.Int16(file, box + 3);
                xMax = BigEndian.Int16(file, box + 5);
                yMax = BigEndian.Int16(file, box + 7);
                if (format == 2)
                {
                    if (boxAt + 13 > TableLimit)
                    {
                        return false;
                    }

                    uint varBase = BigEndian.UInt32(file, box + 9);
                    xMin += GetVarDelta(file, varBase, 0, coords);
                    yMin += GetVarDelta(file, varBase, 1, coords);
                    xMax += GetVarDelta(file, varBase, 2, coords);
                    yMax += GetVarDelta(file, varBase, 3, coords);
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates a COLR v1 variation delta for <paramref name="varIndexBase"/> + <paramref name="offset"/>.
    /// </summary>
    public float GetVarDelta(ReadOnlySpan<byte> file, uint varIndexBase, uint offset, ReadOnlySpan<int> coords)
    {
        if (varIndexBase == NoVariationIndex || _varStoreOffset == 0 || coords.IsEmpty)
        {
            return 0f;
        }

        if (!_variationsLoaded)
        {
            LoadVariations(file);
        }

        if (_varStore is null || !_varStore.HasData)
        {
            return 0f;
        }

        ulong combined = (ulong)varIndexBase + offset;
        if (combined >= NoVariationIndex)
        {
            return 0f;
        }

        uint index = (uint)combined;
        int outer;
        int inner;
        if (_varIndexMap is not null && _varIndexMap.Present)
        {
            if (index > int.MaxValue)
            {
                return 0f;
            }

            _varIndexMap.Get((int)index, out outer, out inner);
        }
        else
        {
            outer = (int)(index >> 16);
            inner = (int)(index & 0xFFFF);
        }

        return _varStore.GetDeltaFloat(file, outer, inner, coords);
    }

    private void LoadVariations(ReadOnlySpan<byte> file)
    {
        _variationsLoaded = true;
        if (_varStoreOffset == 0)
        {
            return;
        }

        var store = new ItemVariationStore();
        FontError error = store.Load(file, _tableOffset + _varStoreOffset, axisCount: -1);
        if (error != FontError.None && !store.HasData)
        {
            return;
        }

        _varStore = store;
        if (_varIndexMapOffset != 0)
        {
            var map = new DeltaSetIndexMap();
            map.Load(file, _tableOffset + _varIndexMapOffset, store, _tableLength - _varIndexMapOffset);
            if (map.Present)
            {
                _varIndexMap = map;
            }
        }
    }
}
