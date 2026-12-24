namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// Where a variable face's tables are and what opening it found of them: fvar, avar, gvar and HVAR, and the count
/// of named instances FreeType's sfnt_init_face (sfobjs.c, FreeType License) works out, the default instance
/// counted where fvar leaves it out.
/// </summary>
internal readonly record struct VariationTables(
    SfntTable Fvar, SfntTable Avar, SfntTable Gvar, SfntTable Hvar, int InstanceCount, ushort DefaultStyleNameId)
{
    /// <summary>
    /// The variation tables of a face whose fvar <see cref="SfntFaceChecks.HasVariations"/> takes, and the instance
    /// count as sfnt_init_face leaves it.
    /// </summary>
    public static VariationTables Find(ReadOnlySpan<byte> file, SfntDirectory directory, NameTable names)
    {
        directory.TryFind(SfntTag.FontVariations, out SfntTable fvar);
        directory.TryFind(SfntTag.AxisVariations, out SfntTable avar);
        directory.TryFind(SfntTag.GlyphVariations, out SfntTable gvar);
        directory.TryFind(SfntTag.HorizontalMetricsVariations, out SfntTable hvar);
        int instances = CountInstances(file, fvar);

        // FreeType doesn't vary a CFF face, though glyf or CFF2 take precedence.
        if (!directory.Has(SfntTag.Glyphs) && !directory.Has(SfntTag.Cff2) && directory.Has(SfntTag.Cff))
        {
            instances = 0;
        }

        // The names TT_Get_MM_Var makes a missing default instance from, which it needs a PostScript name for.
        ushort styleNameId = 0;
        if (names.Has(NameTable.TypographicStyleId))
        {
            styleNameId = NameTable.TypographicStyleId;
        }
        else if (names.Has(NameTable.StyleId))
        {
            styleNameId = NameTable.StyleId;
        }

        if (!names.Has(NameTable.PostScriptId))
        {
            styleNameId = 0;
        }

        return new VariationTables(fvar, avar, gvar, hvar, instances, styleNameId);
    }

    // sfnt_init_face's count for an fvar it takes: fvar's instances, one more where none of them is at every axis's
    // default. Its checks keep every read here within the table.
    private static int CountInstances(ReadOnlySpan<byte> file, SfntTable fvar)
    {
        long at = fvar.Offset;
        long arrayStart = at + BigEndian.UInt16(file, (int)at + 4);
        int axes = BigEndian.UInt16(file, (int)at + 8);
        int instances = BigEndian.UInt16(file, (int)at + 12);
        int instanceSize = BigEndian.UInt16(file, (int)at + 14);
        long instanceAt = arrayStart + (20L * axes) + 4;
        int found = 0;
        while (found < instances)
        {
            bool same = true;
            for (int axis = 0; axis < axes && same; axis++)
            {
                uint value = BigEndian.UInt32(file, (int)(instanceAt + (4L * axis)));
                same = value == BigEndian.UInt32(file, (int)(arrayStart + (20L * axis) + 8));
            }

            if (same)
            {
                break;
            }

            instanceAt += instanceSize;
            found++;
        }

        return found == instances ? instances + 1 : instances;
    }
}

/// <summary>
/// A variable face's axes, named instances and the coordinates it is set to, and what loading a glyph at them needs:
/// the coordinates normalised, gvar's offsets and shared tuples, and HVAR. This is laid out as FreeType's
/// ttgxvar.c (FreeType License) is, so that coordinates normalise to FreeType's to the bit and a face set to them
/// varies where and how FreeType's does: avar's segment maps then its item variation store, a gvar FreeType refuses
/// refused when coordinates are set, an avar or HVAR it ignores ignored. MVAR, VVAR and cvar are not read.
/// </summary>
internal sealed class FaceVariations
{
    private const long One = 0x10000;
    private const int AxisRecordLength = 20;
    private const int GvarHeaderLength = 20;

    private readonly VariationTables _tables;
    private readonly FontVariationAxis[] _axes;

    // avar: whether FreeType made its table, each axis's segment map (null where it dropped them), avar 2's store.
    private bool _hasAvar;
    private long[][]? _avarFrom;
    private long[][]? _avarTo;
    private readonly ItemVariationStore _avarStore = new();
    private readonly DeltaSetIndexMap _avarMap = new();

    // gvar: each glyph's data, from blend->glyphoffsets, and the shared tuples with their scalars at the coordinates.
    private long[]? _glyphOffsets;
    private int _gvarGlyphCount;
    private long[] _sharedTuples = [];
    private long[] _sharedScalars = [];

    // HVAR, loaded once, and kept only where it loaded whole.
    private bool _hvarLoaded;
    private ItemVariationStore? _hvarStore;
    private DeltaSetIndexMap? _hvarMap;

    // blend->coords and blend->normalizedcoords, made when coordinates are first set.
    private long[]? _design;
    private long[]? _normalized;
    private int[]? _harfBuzzCoordinates;
    private readonly long[] _next;
    private readonly long[] _scaled;

    private FaceVariations(VariationTables tables, FontVariationAxis[] axes, FontNamedInstance[] instances)
    {
        _tables = tables;
        _axes = axes;
        Public = new FontVariations(axes, instances);
        _next = new long[axes.Length];
        _scaled = new long[axes.Length];
    }

    /// <summary>The axes and named instances, as the face gives them out.</summary>
    public FontVariations Public { get; }

    public int AxisCount => _axes.Length;

    /// <summary>FreeType's face->doblend: whether any normalised coordinate is other than 0.</summary>
    public bool DoBlend { get; private set; }

    /// <summary>The normalised coordinates, 16.16 in [-1, 1].</summary>
    public ReadOnlySpan<long> Normalized => _normalized;

    /// <summary>
    /// The normalised coordinates as HarfBuzz keeps them, 2.14, which hb_ot_var_normalize_variations rounds its
    /// 16.16 ones to by (x + 2) >> 2.
    /// </summary>
    public ReadOnlySpan<int> HarfBuzzCoordinates => _harfBuzzCoordinates;

    /// <summary>
    /// Whether HVAR loaded, FreeType's TT_FACE_FLAG_VAR_HADVANCE: advances then vary by it, and gvar's deltas for
    /// the phantom points that place the advance are dropped.
    /// </summary>
    public bool HasAdvanceVariations => _hvarStore is not null;

    /// <summary>gvar's shared tuples: their count, each one's peaks and its scalar at the coordinates.</summary>
    public int SharedTupleCount => _sharedScalars.Length;

    public ReadOnlySpan<long> SharedTuple(int index) => _sharedTuples.AsSpan(index * _axes.Length, _axes.Length);

    public long SharedScalar(int index) => _sharedScalars[index];

    /// <summary>
    /// Where a glyph's variation data lies in the file, as gvar's offsets give it after FreeType's repairs; false
    /// for a glyph with none.
    /// </summary>
    public bool TryGetGlyphData(uint glyph, out long start, out long end)
    {
        start = 0;
        end = 0;
        if (_glyphOffsets is null || glyph >= (uint)_gvarGlyphCount || _glyphOffsets[glyph] == _glyphOffsets[glyph + 1])
        {
            return false;
        }

        start = _glyphOffsets[glyph];
        end = _glyphOffsets[glyph + 1];
        return true;
    }

    /// <summary>
    /// FreeType's TT_Get_MM_Var as it first sets a face up: the axes and named instances from fvar, and avar. It
    /// refuses a face whose fvar names more instances than sfnt_init_face counted, a CFF face's.
    /// </summary>
    public static FontError Create(ReadOnlySpan<byte> file, VariationTables tables, out FaceVariations? variations)
    {
        variations = null;
        var stream = new SfntStream(file, tables.Fvar.Offset);
        if (!stream.EnterFrame(16, out SfntFrame header))
        {
            return FontError.Truncated;
        }

        header.GetUInt32();
        int offsetToData = header.GetUInt16();
        header.GetUInt16();
        int axisCount = header.GetUInt16();
        header.GetUInt16();
        int instanceCount = header.GetUInt16();
        int instanceSize = header.GetUInt16();
        if (tables.InstanceCount < instanceCount)
        {
            return FontError.InvalidTable;
        }

        bool usePostScriptName = instanceSize == 6 + (4 * axisCount);
        if (!stream.Seek(tables.Fvar.Offset + offsetToData))
        {
            return FontError.Truncated;
        }

        var axes = new FontVariationAxis[axisCount];
        for (int i = 0; i < axisCount; i++)
        {
            if (!stream.EnterFrame(AxisRecordLength, out SfntFrame record))
            {
                return FontError.Truncated;
            }

            uint tag = record.GetUInt32();
            long minimum = record.GetInt32();
            long value = record.GetInt32();
            long maximum = record.GetInt32();
            ushort flags = record.GetUInt16();
            ushort nameId = record.GetUInt16();

            // An axis whose default lies outside its range is disabled.
            if (minimum > value || value > maximum)
            {
                minimum = value;
                maximum = value;
            }

            axes[i] = new FontVariationAxis(tag, minimum, value, maximum, nameId, flags);
        }

        var instances = new FontNamedInstance[tables.InstanceCount];
        for (int i = 0; i < instanceCount; i++)
        {
            if (!stream.EnterFrame((usePostScriptName ? 6L : 4L) + (4L * axisCount), out SfntFrame record))
            {
                return FontError.Truncated;
            }

            ushort styleNameId = record.GetUInt16();
            record.GetUInt16();
            long[] coordinates = new long[axisCount];
            for (int axis = 0; axis < axisCount; axis++)
            {
                coordinates[axis] = record.GetInt32();
            }

            ushort postScriptNameId = usePostScriptName ? record.GetUInt16() : (ushort)0xFFFF;
            instances[i] = new FontNamedInstance(styleNameId, postScriptNameId, coordinates);
        }

        if (instances.Length != instanceCount)
        {
            // The default instance, which fvar leaves out, made up from the names; where they are missing FreeType
            // leaves the entry it made room for all zeros.
            long[] coordinates = new long[axisCount];
            ushort styleNameId = tables.DefaultStyleNameId;
            ushort postScriptNameId = 0;
            if (styleNameId != 0)
            {
                postScriptNameId = NameTable.PostScriptId;
                for (int axis = 0; axis < axisCount; axis++)
                {
                    coordinates[axis] = axes[axis].Default;
                }
            }

            instances[instanceCount] = new FontNamedInstance(styleNameId, postScriptNameId, coordinates);
        }

        variations = new FaceVariations(tables, axes, instances);
        variations.LoadAvar(file);
        return FontError.None;
    }

    /// <summary>
    /// FreeType's TT_Set_Var_Design: sets the design coordinates, those not given to the axes' defaults, and
    /// normalises them. <paramref name="variable"/> says whether any of those given normalised to other than 0,
    /// which makes the face a variation; <paramref name="unchanged"/> that the coordinates were already these.
    /// </summary>
    public FontError SetDesign(ReadOnlySpan<byte> file, ReadOnlySpan<long> coordinates, out bool variable,
        out bool unchanged)
    {
        variable = false;
        unchanged = false;
        int count = Math.Min(coordinates.Length, _axes.Length);
        _design ??= new long[_axes.Length];
        bool changed = false;
        for (int i = 0; i < _axes.Length; i++)
        {
            long value = i < count ? coordinates[i] : _axes[i].Default;
            if (_design[i] != value)
            {
                _design[i] = value;
                changed = true;
            }
        }

        if (_normalized is not null && !changed)
        {
            unchanged = true;
            return FontError.None;
        }

        Normalize(file, count, _design, _next);
        FontError error = SetBlend(file, _next, false, out unchanged);
        if (error != FontError.None || unchanged)
        {
            return error;
        }

        for (int i = 0; i < count; i++)
        {
            variable |= _normalized![i] != 0;
        }

        return FontError.None;
    }

    /// <summary>
    /// FreeType's TT_Get_Var_Design: the design coordinates, or every axis's default where the face isn't
    /// varied. Those past the axes are 0.
    /// </summary>
    public FontError GetDesign(ReadOnlySpan<byte> file, Span<long> coordinates)
    {
        FontError error = SelectDefault(file);
        if (error != FontError.None)
        {
            return error;
        }

        coordinates.Clear();
        int count = Math.Min(coordinates.Length, _axes.Length);
        for (int i = 0; i < count; i++)
        {
            coordinates[i] = DoBlend ? _design![i] : _axes[i].Default;
        }

        return FontError.None;
    }

    /// <summary>FreeType's TT_Get_MM_Blend: the normalised coordinates, 0 where the face isn't varied.</summary>
    public FontError GetNormalized(ReadOnlySpan<byte> file, Span<long> coordinates)
    {
        FontError error = SelectDefault(file);
        if (error != FontError.None)
        {
            return error;
        }

        coordinates.Clear();
        int count = Math.Min(coordinates.Length, _axes.Length);
        for (int i = 0; i < count && DoBlend; i++)
        {
            coordinates[i] = _normalized![i];
        }

        return FontError.None;
    }

    /// <summary>
    /// FreeType's tt_hadvance_adjust: an advance varied by HVAR, through its delta-set index map or by glyph
    /// index where it has none; the advance as it was where HVAR didn't load.
    /// </summary>
    public ushort AdjustAdvance(ReadOnlySpan<byte> file, uint glyph, ushort advance)
    {
        if (_hvarStore is null)
        {
            return advance;
        }

        int outer = 0;
        int inner = (int)glyph;
        if (_hvarMap is not null && _hvarMap.Present)
        {
            _hvarMap.Get((int)Math.Min(glyph, int.MaxValue), out outer, out inner);
        }

        int delta = _hvarStore.GetDelta(file, outer, inner, _normalized);
        return unchecked((ushort)(advance + delta));
    }

    /// <summary>
    /// HarfBuzz's HVAR::get_advance_delta_unscaled (hb-ot-var-hvar-table.hh, Old MIT License): the advance delta
    /// at the HarfBuzz coordinates, summed in single floats, a glyph without a map entry its own index; 0 and false
    /// where there is no HVAR.
    /// </summary>
    public bool TryGetHarfBuzzAdvanceDelta(ReadOnlySpan<byte> file, uint glyph, out float delta)
    {
        if (!_hvarLoaded)
        {
            LoadHvar(file);
        }

        delta = 0f;
        if (_hvarStore is null)
        {
            return false;
        }

        int outer = (int)(glyph >> 16);
        int inner = (int)(glyph & 0xFFFF);
        if (_hvarMap is not null && _hvarMap.Present)
        {
            _hvarMap.Get((int)Math.Min(glyph, int.MaxValue), out outer, out inner);
        }

        delta = _hvarStore.GetDeltaFloat(file, outer, inner, _harfBuzzCoordinates);
        return true;
    }

    // TT_Get_Var_Design and TT_Get_MM_Blend select the default instance where no coordinates have been set.
    private FontError SelectDefault(ReadOnlySpan<byte> file)
    {
        if (_design is not null)
        {
            return FontError.None;
        }

        return SetBlend(file, [], true, out _);
    }

    // FreeType's tt_set_mm_blend: checks the normalised coordinates, loads gvar the first time and keeps them.
    private FontError SetBlend(ReadOnlySpan<byte> file, ReadOnlySpan<long> coordinates, bool setDesign,
        out bool unchanged)
    {
        unchanged = false;
        int count = Math.Min(coordinates.Length, _axes.Length);
        for (int i = 0; i < count; i++)
        {
            if (coordinates[i] < -One || coordinates[i] > One)
            {
                return FontError.InvalidArgument;
            }
        }

        if (_glyphOffsets is null)
        {
            // A missing gvar is fine, for a font that varies only its metrics; one that can't be read is not.
            FontError error = LoadGvar(file);
            if (error != FontError.None && error != FontError.MissingTable)
            {
                return error;
            }
        }

        bool allDesign = false;
        if (_design is null)
        {
            _design = new long[_axes.Length];
            allDesign = true;
        }

        if (_normalized is null)
        {
            _normalized = new long[_axes.Length];
        }
        else
        {
            bool changed = false;
            for (int i = 0; i < _axes.Length && !changed; i++)
            {
                long value = i < count ? coordinates[i] : 0;
                changed = _normalized[i] != value;
            }

            if (!changed)
            {
                unchanged = true;
                return FontError.None;
            }
        }

        coordinates[..count].CopyTo(_normalized);
        _harfBuzzCoordinates ??= new int[_axes.Length];
        for (int i = 0; i < _axes.Length; i++)
        {
            _harfBuzzCoordinates[i] = (int)((_normalized[i] + 2) >> 2);
        }

        if (setDesign)
        {
            ToDesign(allDesign ? _axes.Length : count);
        }

        DoBlend = false;
        foreach (long value in _normalized)
        {
            DoBlend |= value != 0;
        }

        if (!_hvarLoaded)
        {
            LoadHvar(file);
        }

        ScaleSharedTuples();
        return FontError.None;
    }

    // FreeType's ft_var_to_normalized: each axis to [-1, 1] by its range, then avar's segment maps, then avar 2's
    // item variation store, clamped.
    private void Normalize(ReadOnlySpan<byte> file, int count, ReadOnlySpan<long> design, Span<long> normalized)
    {
        for (int i = 0; i < _axes.Length; i++)
        {
            normalized[i] = i < count ? NormalizeAxis(_axes[i], design[i]) : 0;
        }

        if (!_hasAvar)
        {
            return;
        }

        if (_avarFrom is not null && _avarTo is not null)
        {
            for (int i = 0; i < _axes.Length; i++)
            {
                normalized[i] = MapSegment(normalized[i], _avarFrom[i], _avarTo[i]);
            }
        }

        if (!_avarStore.HasData)
        {
            return;
        }

        // The store works from the coordinates as they are so far, each axis's delta in 2.14.
        for (int i = 0; i < _axes.Length; i++)
        {
            int outer = 0;
            int inner = i;
            if (_avarMap.Present)
            {
                _avarMap.Get(i, out outer, out inner);
            }

            int delta = _avarStore.GetDelta(file, outer, inner, normalized);
            long value = normalized[i] + unchecked(delta * 4);
            _scaled[i] = Math.Clamp(value, -One, One);
        }

        _scaled.AsSpan(0, _axes.Length).CopyTo(normalized);
    }

    private static long NormalizeAxis(FontVariationAxis axis, long value)
    {
        if (value > axis.Default)
        {
            return value >= axis.Maximum
                ? One
                : FixedMath.DivFix(unchecked(value - axis.Default), unchecked(axis.Maximum - axis.Default));
        }

        if (value < axis.Default)
        {
            return value <= axis.Minimum
                ? -One
                : FixedMath.DivFix(unchecked(value - axis.Default), unchecked(axis.Default - axis.Minimum));
        }

        return 0;
    }

    // One axis through its avar segment map: the first pair whose from lies above the value sets the mapping, and
    // a value at or past the last from is left as it is, as FreeType does.
    private static long MapSegment(long value, long[] from, long[] to)
    {
        for (int j = 1; j < from.Length; j++)
        {
            if (value < from[j])
            {
                long scaled = FixedMath.MulDiv(value - from[j - 1], to[j] - to[j - 1], from[j] - from[j - 1]);
                return scaled + to[j - 1];
            }
        }

        return value;
    }

    // FreeType's ft_var_to_design, which FreeType runs on the default coordinates when they are first asked for.
    private void ToDesign(int count)
    {
        for (int i = 0; i < count; i++)
        {
            long value = _normalized![i];
            if (_hasAvar && _avarFrom is not null && _avarTo is not null)
            {
                value = MapSegment(value, _avarTo[i], _avarFrom[i]);
            }

            FontVariationAxis axis = _axes[i];
            if (value < 0)
            {
                value = axis.Default + FixedMath.MulFix(value, axis.Default - axis.Minimum);
            }
            else if (value > 0)
            {
                value = axis.Default + FixedMath.MulFix(value, axis.Maximum - axis.Default);
            }
            else
            {
                value = axis.Default;
            }

            _design![i] = value;
        }
    }

    // The shared tuples' scalars at the coordinates, which FreeType works out as glyphs first need them and keeps
    // until the coordinates change: the same numbers.
    private void ScaleSharedTuples()
    {
        for (int i = 0; i < _sharedScalars.Length; i++)
        {
            _sharedScalars[i] = GlyphVariations.ApplyTuple(_normalized, false, SharedTuple(i), [], []);
        }
    }

    // FreeType's ft_var_load_avar, which drops the table where its version or axis count is wrong and the segment
    // maps where one is longer than the table, and keeps what avar 2's store and map read before either failed.
    private void LoadAvar(ReadOnlySpan<byte> file)
    {
        SfntTable table = _tables.Avar;
        if (table.Length == 0)
        {
            return;
        }

        var stream = new SfntStream(file, table.Offset);
        if (!stream.EnterFrame(table.Length, out SfntFrame frame))
        {
            return;
        }

        int version = frame.GetInt32();
        int axisCount = frame.GetInt32();
        if ((version != 0x00010000 && version != 0x00020000) || axisCount != _axes.Length)
        {
            return;
        }

        _hasAvar = true;
        long[][] from = new long[axisCount][];
        long[][] to = new long[axisCount][];
        for (int i = 0; i < axisCount; i++)
        {
            int pairs = frame.GetUInt16();
            if (pairs * 4L > table.Length)
            {
                return;
            }

            from[i] = new long[pairs];
            to[i] = new long[pairs];
            for (int j = 0; j < pairs; j++)
            {
                from[i][j] = frame.GetInt16() * 4L;
                to[i][j] = frame.GetInt16() * 4L;
            }
        }

        _avarFrom = from;
        _avarTo = to;
        if (version < 0x00020000)
        {
            return;
        }

        uint mapOffset = frame.GetUInt32();
        uint storeOffset = frame.GetUInt32();
        if (storeOffset != 0 && _avarStore.Load(file, table.Offset + storeOffset, axisCount) != FontError.None)
        {
            return;
        }

        if (mapOffset != 0)
        {
            _avarMap.Load(file, table.Offset + mapOffset, _avarStore, table.Length);
        }
    }

    // FreeType's ft_var_load_gvar: the header checked against fvar and the table's length, each glyph's offset
    // kept from running backwards or past the table, and the shared tuples.
    private FontError LoadGvar(ReadOnlySpan<byte> file)
    {
        SfntTable table = _tables.Gvar;
        if (table.Length == 0)
        {
            return FontError.MissingTable;
        }

        var stream = new SfntStream(file, table.Offset);
        if (!stream.EnterFrame(GvarHeaderLength, out SfntFrame header))
        {
            return FontError.Truncated;
        }

        uint version = header.GetUInt32();
        int axisCount = header.GetUInt16();
        int sharedCount = header.GetUInt16();
        uint sharedOffset = header.GetUInt32();
        int glyphCount = header.GetUInt16();
        int flags = header.GetUInt16();
        uint dataOffset = header.GetUInt32();
        if (version != 0x00010000 || axisCount != _axes.Length)
        {
            return FontError.InvalidTable;
        }

        if ((long)sharedCount * axisCount > table.Length / 2)
        {
            return FontError.InvalidTable;
        }

        bool longOffsets = (flags & 1) != 0;
        long offsetsLength = (glyphCount + 1) * (longOffsets ? 4L : 2L);
        if (offsetsLength > table.Length)
        {
            return FontError.InvalidTable;
        }

        if (!stream.EnterFrame(offsetsLength, out SfntFrame offsets))
        {
            return FontError.Truncated;
        }

        long data = table.Offset + dataOffset;
        long limit = table.Offset + table.Length;
        long[] glyphOffsets = new long[glyphCount + 1];
        long greatest = 0;
        for (int i = 0; i <= glyphCount; i++)
        {
            long offset = data + (longOffsets ? offsets.GetUInt32() : offsets.GetUInt16() * 2L);
            if (greatest <= offset)
            {
                greatest = offset;
            }
            else
            {
                offset = greatest;
            }

            glyphOffsets[i] = Math.Min(offset, limit);
        }

        long[] shared = [];
        if (sharedCount != 0)
        {
            if (!stream.Seek(table.Offset + sharedOffset)
                || !stream.EnterFrame(sharedCount * axisCount * 2L, out SfntFrame tuples))
            {
                return FontError.Truncated;
            }

            shared = new long[sharedCount * axisCount];
            for (int i = 0; i < shared.Length; i++)
            {
                shared[i] = tuples.GetInt16() * 4L;
            }
        }

        _glyphOffsets = glyphOffsets;
        _gvarGlyphCount = glyphCount;
        _sharedTuples = shared;
        _sharedScalars = new long[sharedCount];
        return FontError.None;
    }

    // FreeType's ft_var_load_hvvar for HVAR: kept only where its store and map both load.
    private void LoadHvar(ReadOnlySpan<byte> file)
    {
        _hvarLoaded = true;
        SfntTable table = _tables.Hvar;
        if (table.Length == 0)
        {
            return;
        }

        var stream = new SfntStream(file, table.Offset);
        if (!stream.ReadUInt16(out ushort major) || !stream.Skip(2) || major != 1)
        {
            return;
        }

        if (!stream.ReadUInt32(out uint storeOffset) || !stream.ReadUInt32(out uint mapOffset))
        {
            return;
        }

        var store = new ItemVariationStore();
        if (store.Load(file, table.Offset + storeOffset, _axes.Length) != FontError.None)
        {
            return;
        }

        DeltaSetIndexMap? map = null;
        if (mapOffset != 0)
        {
            map = new DeltaSetIndexMap();
            if (map.Load(file, table.Offset + mapOffset, store, table.Length) != FontError.None)
            {
                return;
            }
        }

        _hvarStore = store;
        _hvarMap = map;
    }
}
