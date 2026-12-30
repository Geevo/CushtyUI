using CushtyUI.Text.Fonts.Tables;
using System.Runtime.CompilerServices;
namespace CushtyUI.Text.Fonts;

/// <summary>
/// A face at a size, for shaping: the character map, advances and layout tables as HarfBuzz's own font functions
/// read them (Follows HarfBuzz 14.1.0's src/hb-ot-font.cc, src/hb-font.hh, src/hb-ot-cmap-table.hh and
/// src/hb-ot-hmtx-table.hh, Old MIT License), with the face's variation coordinates. Positions come out in the units
/// of <see cref="XScale"/> and <see cref="YScale"/>, which are the face's units per em until set.
/// </summary>
public sealed partial class ShapingFont
{
    private const uint HorizontalHeaderTag = 0x68686561;
    private const uint HorizontalMetricsTag = 0x686D7478;
    private const uint MaximumProfileTag = 0x6D617870;
    private const uint HeadTag = 0x68656164;
    private const uint Os2Tag = 0x4F532F32;

    private readonly CharacterMap? _map;
    private readonly CharacterMap? _variants;
    private readonly MapLookup _lookup;

    // The cmap's last answers, hb_cache_t<21, 16, 8>: by a character's low byte, its other bits over its glyph.
    // Unlike HarfBuzz's, it keeps a character the cmap doesn't map too, as glyph 0, which no mapped one has.
    private readonly uint[] _characterCache = CreateCharacterCache();
    private readonly int _metrics;
    private readonly int _longMetricCount;
    private readonly int _bearingCount;
    private readonly int _advanceCount;
    private readonly int _metricsGlyphCount;
    private readonly int _defaultAdvance;
    private readonly List<ShapePlan> _plans = [];
    private int _coordinatesSerial = -1;
    private int[] _coordinates = [];
    private long _xMultiplier;
    private long _yMultiplier;
    private float _xMultiplierFloat;
    private float _yMultiplierFloat;
    private uint _substitutionVariations;
    private uint _positioningVariations;

    /// <summary>Makes a font of <paramref name="face"/> at its units per em.</summary>
    public ShapingFont(FontFace face)
    {
        Face = face;
        ReadOnlySpan<byte> data = face.FileSpan;
        SfntDirectory? directory = face.Directory;
        UnitsPerEm = ReadUnitsPerEm(data, directory);
        GlyphCount = ReadGlyphCount(data, directory);
        (_map, _lookup) = ChooseMap(face.CharacterMapTables, FontPage(data, directory));
        _variants = Array.Find(face.CharacterMapTables, map => map.Platform == 0 && map.Encoding == 5 &&
            map.Format == 14);
        (_metrics, _longMetricCount, _bearingCount, _advanceCount, _metricsGlyphCount) =
            ReadMetrics(data, directory, GlyphCount);
        _defaultAdvance = UnitsPerEm / 2;
        Substitution = LayoutTable.Load(face.FileMemory, directory, OpenType.GsubTag);
        Positioning = LayoutTable.Load(face.FileMemory, directory, OpenType.GposTag);
        int axisCount = face.GetVariations(out _)?.Axes.Count ?? 0;
        Definitions = GlyphDefinitions.Load(face.FileMemory, directory, axisCount, Substitution.TableLength,
            Positioning.TableLength);
        Kerning = KerningTable.Load(data, directory);
        Aat = AatLayout.Load(face.FileMemory, directory, GlyphCount, Substitution.TableLength);
        SetScale(UnitsPerEm, UnitsPerEm);
    }

    /// <summary>The face the font reads.</summary>
    public FontFace Face { get; }

    /// <summary>head's units per em as HarfBuzz takes it: 1000 where it is outside 16..16384.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The horizontal scale: positions are in 1/<see cref="UnitsPerEm"/> of it.</summary>
    public int XScale { get; private set; }

    /// <summary>The vertical scale.</summary>
    public int YScale { get; private set; }

    /// <summary>
    /// The horizontal pixels per em that hinting device tables are read at; 0, the default, for none.
    /// </summary>
    public int XPpem { get; set; }

    /// <summary>The vertical pixels per em that hinting device tables are read at.</summary>
    public int YPpem { get; set; }

    /// <summary>
    /// The size in points that trak's tracking is read at, as hb_font_set_ptem; 0, the default, for 12.
    /// </summary>
    public float PointSize { get; set; }

    internal int GlyphCount { get; }

    internal LayoutTable Substitution { get; }

    internal LayoutTable Positioning { get; }

    internal GlyphDefinitions Definitions { get; }

    internal KerningTable Kerning { get; }

    internal AatLayout Aat { get; }

    internal ReadOnlySpan<int> Coordinates => _coordinates;

    internal bool HasNonzeroCoordinates { get; private set; }

    internal uint SubstitutionVariations => _substitutionVariations;

    internal uint PositioningVariations => _positioningVariations;

    /// <summary>Sets the scale, as hb_font_set_scale: a size in 26.6 is size * 64 on both.</summary>
    public void SetScale(int xScale, int yScale)
    {
        XScale = xScale;
        YScale = yScale;
        float upem = UnitsPerEm;
        _xMultiplierFloat = xScale / upem;
        _yMultiplierFloat = yScale / upem;
        _xMultiplier = Multiplier(xScale, UnitsPerEm);
        _yMultiplier = Multiplier(yScale, UnitsPerEm);
    }

    // HarfBuzz divides the 16.16 scale by the units per em as a float, so the multiplier is the float quotient cut
    // to an integer.
    private static long Multiplier(int scale, int upem)
    {
        long shifted = scale < 0 ? -((long)-scale << 16) : (long)scale << 16;
        return (long)(shifted / (float)upem);
    }

    // em_mult: a value in font units, taken as 16 bits as HarfBuzz takes it, to the scale.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int ScaleUnitsX(int value) => (int)((((short)value * _xMultiplier) + 32768) >> 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int ScaleUnitsY(int value) => (int)((((short)value * _yMultiplier) + 32768) >> 16);

    // em_scalef: rounded as HarfBuzz's roundf does, half up.
    internal int ScaleUnitsFloatX(float value) => (int)MathF.Floor((value * _xMultiplierFloat) + 0.5f);

    internal int ScaleUnitsFloatY(float value) => (int)MathF.Floor((value * _yMultiplierFloat) + 0.5f);

    // em_multf: rounded as roundf does, halves away from zero.
    internal int ScaleUnitsRoundX(float value)
    {
        return (int)MathF.Round(value * _xMultiplierFloat, MidpointRounding.AwayFromZero);
    }

    internal int ScaleUnitsRoundY(float value)
    {
        return (int)MathF.Round(value * _yMultiplierFloat, MidpointRounding.AwayFromZero);
    }

    internal float ScaleUnitsExactX(int value) => (short)value * _xMultiplierFloat;

    internal float ScaleUnitsExactY(int value) => (short)value * _yMultiplierFloat;

    /// <summary>Takes up the face's current variation coordinates, once each time they change.</summary>
    internal void Refresh()
    {
        if (_coordinatesSerial == Face.VariationSerial)
        {
            return;
        }

        _coordinatesSerial = Face.VariationSerial;
        ReadOnlySpan<int> coordinates = Face.HarfBuzzVariationCoordinates;
        bool nonzero = false;
        foreach (int coordinate in coordinates)
        {
            nonzero |= coordinate != 0;
        }

        _coordinates = nonzero ? coordinates.ToArray() : [];
        HasNonzeroCoordinates = nonzero;
        ReadOnlySpan<byte> data = Face.FileSpan;
        _substitutionVariations = Substitution.FindVariations(Substitution.Data, _coordinates, Definitions);
        _positioningVariations = Positioning.FindVariations(Positioning.Data, _coordinates, Definitions);
    }

    internal ShapePlan Plan(in ShapePlanKey key, ReadOnlySpan<FontFeature> features)
    {
        foreach (ShapePlan plan in _plans)
        {
            if (plan.Matches(key, features))
            {
                return plan;
            }
        }

        var created = ShapePlan.Create(this, key, features);
        _plans.Add(created);
        return created;
    }

    /// <summary>The glyph cmap gives a character, as hb_font_get_nominal_glyph: false where it gives none.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetNominalGlyph(ReadOnlySpan<byte> data, uint unicode, out uint glyph)
    {
        uint entry = _characterCache[(int)(unicode & 0xFF)];
        if (entry >> 16 == unicode >> 8 && entry != uint.MaxValue)
        {
            glyph = entry & 0xFFFF;
            return glyph != 0;
        }

        bool found = TryMapCharacter(data, unicode, out glyph);
        if (unicode >> 21 == 0 && glyph >> 16 == 0)
        {
            _characterCache[(int)(unicode & 0xFF)] = ((unicode >> 8) << 16) | glyph;
        }

        return found;
    }

    private bool TryMapCharacter(ReadOnlySpan<byte> data, uint unicode, out uint glyph)
    {
        glyph = 0;
        if (_map is null)
        {
            return false;
        }

        if (_lookup is MapLookup.Ascii or MapLookup.MacRoman && unicode >= 0x80)
        {
            uint macRoman = _lookup == MapLookup.MacRoman ? CharacterMapRemaps.MacRoman(unicode) : 0;
            glyph = macRoman == 0 ? 0 : _map.Index(data, macRoman);
            return glyph != 0;
        }

        glyph = _map.Index(data, unicode);
        if (glyph != 0 || _lookup is MapLookup.Unicode or MapLookup.Ascii or MapLookup.MacRoman)
        {
            return glyph != 0;
        }

        uint remapped = _lookup switch
        {
            MapLookup.SimplifiedArabic => CharacterMapRemaps.SimplifiedArabic(unicode),
            MapLookup.TraditionalArabic => CharacterMapRemaps.TraditionalArabic(unicode),
            _ => unicode <= 0xFF ? 0xF000 + unicode : 0,
        };
        if (remapped != 0)
        {
            glyph = _map.Index(data, remapped);
        }

        return glyph != 0;
    }

    /// <summary>The glyph for a character with a variation selector, hb_font_get_variation_glyph.</summary>
    internal bool TryGetVariationGlyph(ReadOnlySpan<byte> data, uint unicode, uint selector, out uint glyph)
    {
        glyph = 0;
        if (_variants is null || _map is null)
        {
            return false;
        }

        glyph = _variants.VariantIndex(data, _map, unicode, selector);
        return glyph != 0;
    }

    internal bool HasGlyph(ReadOnlySpan<byte> data, uint unicode) => TryGetNominalGlyph(data, unicode, out _);

    /// <summary>Whether the font's character map gives <paramref name="unicode"/> a glyph.</summary>
    public bool HasNominalGlyph(uint unicode) => TryGetNominalGlyph(Face.FileSpan, unicode, out _);

    /// <summary>
    /// Whether every letter is as wide as the next, going by a narrow and a wide one: not every font that is says so.
    /// </summary>
    public bool IsMonospace
    {
        get
        {
            ReadOnlySpan<byte> data = Face.FileSpan;
            return TryGetNominalGlyph(data, 'i', out uint narrow) && TryGetNominalGlyph(data, 'W', out uint wide)
                && HorizontalAdvance(data, narrow) == HorizontalAdvance(data, wide);
        }
    }

    /// <summary>
    /// The advances across of the first <paramref name="count"/> glyphs, hb_ot_get_glyph_h_advances over a run: one
    /// pass, the long metrics read in place where the font has no variations to apply.
    /// </summary>
    internal void HorizontalAdvances(ReadOnlySpan<byte> data, GlyphInfo[] info, GlyphPosition[] positions, int count)
    {
        bool plain = _bearingCount != 0 && !(HasNonzeroCoordinates && Face.HarfBuzzVariations is not null);
        if (!plain)
        {
            for (int i = 0; i < count; i++)
            {
                positions[i].XAdvance = HorizontalAdvance(data, info[i].Codepoint);
            }

            return;
        }

        uint bearings = (uint)_bearingCount;
        uint lastLong = (uint)_longMetricCount - 1;
        for (int i = 0; i < count; i++)
        {
            uint glyph = info[i].Codepoint;
            uint advance;
            if (glyph < bearings)
            {
                advance = OpenType.U16(data, _metrics + (int)(Math.Min(glyph, lastLong) * 4));
            }
            else
            {
                advance = AdvanceWithoutVariations(data, glyph);
            }

            positions[i].XAdvance = ScaleUnitsX((int)advance);
        }
    }

    /// <summary>A glyph's advance across at the scale, hb_ot_get_glyph_h_advances.</summary>
    internal int HorizontalAdvance(ReadOnlySpan<byte> data, uint glyph)
    {
        if (_bearingCount == 0)
        {
            return ScaleUnitsX(_defaultAdvance);
        }

        uint advance = AdvanceWithoutVariations(data, glyph);
        if (HasNonzeroCoordinates && Face.HarfBuzzVariations is { } variations)
        {
            if (variations.TryGetHarfBuzzAdvanceDelta(data, glyph, out float delta))
            {
                float varied = MathF.Max(0f, advance + MathF.Floor(delta + 0.5f));
                advance = (uint)varied;
            }
            else if (HasGlyphVariations(data))
            {
                advance = PhantomAdvance(glyph);
            }
        }

        return ScaleUnitsX((int)advance);
    }

    private uint AdvanceWithoutVariations(ReadOnlySpan<byte> data, uint glyph)
    {
        if (glyph < (uint)_bearingCount)
        {
            uint entry = Math.Min(glyph, (uint)_longMetricCount - 1);
            return OpenType.U16(data, _metrics + (int)(entry * 4));
        }

        if (_advanceCount == 0)
        {
            return (uint)_defaultAdvance;
        }

        if (glyph >= (uint)_metricsGlyphCount)
        {
            return 0;
        }

        if (_bearingCount == _advanceCount)
        {
            uint entry = Math.Min((uint)_bearingCount - 1, (uint)_longMetricCount - 1);
            return OpenType.U16(data, _metrics + (int)(entry * 4));
        }

        int advances = _metrics + (_longMetricCount * 4) + ((_bearingCount - _longMetricCount) * 2);
        uint index = Math.Min(glyph - (uint)_bearingCount, (uint)(_advanceCount - _bearingCount - 1));
        return OpenType.U16(data, advances + (int)(index * 2));
    }

    private static int ReadUnitsPerEm(ReadOnlySpan<byte> data, SfntDirectory? directory)
    {
        if (directory is null || !directory.TryFind(HeadTag, out SfntTable head) || head.Length < 54)
        {
            return 1000;
        }

        int upem = OpenType.U16(data, (int)head.Offset + 18);
        return upem is >= 16 and <= 16384 ? upem : 1000;
    }

    private static int ReadGlyphCount(ReadOnlySpan<byte> data, SfntDirectory? directory)
    {
        if (directory is null || !directory.TryFind(MaximumProfileTag, out SfntTable maxp) || maxp.Length < 6)
        {
            return 0;
        }

        uint version = OpenType.U32(data, (int)maxp.Offset);
        bool fits = version == 0x00005000u || (version >> 16 == 1 && maxp.Length >= 32);
        return fits ? OpenType.U16(data, (int)maxp.Offset + 4) : 0;
    }

    // hmtx's accelerator: how many long metrics, bearings and advances the table really holds.
    private static (int Table, int Long, int Bearings, int Advances, int Glyphs) ReadMetrics(
        ReadOnlySpan<byte> data, SfntDirectory? directory, int glyphCount)
    {
        if (directory is null || !directory.TryFind(HorizontalMetricsTag, out SfntTable hmtx))
        {
            return (OpenType.Null, 0, 0, 0, glyphCount);
        }

        int longMetrics = 0;
        if (directory.TryFind(HorizontalHeaderTag, out SfntTable hhea) && hhea.Length >= 36 &&
            OpenType.U16(data, (int)hhea.Offset) == 1)
        {
            longMetrics = OpenType.U16(data, (int)hhea.Offset + 34);
        }

        long length = Math.Min(hmtx.Length, Math.Max(0, data.Length - hmtx.Offset)) & ~1L;
        if (longMetrics * 4L > length)
        {
            longMetrics = (int)(length / 4);
        }

        length -= longMetrics * 4L;
        int bearings = Math.Max(glyphCount, longMetrics);
        if ((bearings - longMetrics) * 2L > length)
        {
            bearings = longMetrics + (int)(length / 2);
        }

        length -= (bearings - longMetrics) * 2L;
        if (longMetrics == 0)
        {
            bearings = 0;
        }

        int advances = bearings + (int)(length / 2);
        int glyphs = Math.Max(glyphCount, advances);
        return ((int)hmtx.Offset, longMetrics, bearings, advances, glyphs);
    }

    // How a character is looked up in the cmap HarfBuzz chose: as itself; in a symbol cmap again at its Private Use
    // Area code, by the OS/2 font page; or in a Mac cmap only as ASCII, and in MacRoman as its MacRoman code too.
    private enum MapLookup
    {
        Unicode,
        Symbol,
        SimplifiedArabic,
        TraditionalArabic,
        MacRoman,
        Ascii,
    }

    // cmap::find_best_subtable: symbol first, then 32-bit Unicode, 16-bit Unicode, MacRoman and other Mac ones.
    private static (CharacterMap? Map, MapLookup Lookup) ChooseMap(CharacterMap[] maps, int fontPage)
    {
        if (Find(maps, 3, 0) is { } symbol)
        {
            MapLookup lookup = fontPage switch
            {
                0 => MapLookup.Symbol,
                CharacterMapRemaps.SimplifiedArabicPage => MapLookup.SimplifiedArabic,
                CharacterMapRemaps.TraditionalArabicPage => MapLookup.TraditionalArabic,
                _ => MapLookup.Unicode,
            };
            return (symbol, lookup);
        }

        ReadOnlySpan<(int Platform, int Encoding)> order =
            [(3, 10), (0, 6), (0, 4), (3, 1), (0, 3), (0, 2), (0, 1), (0, 0)];
        foreach ((int platform, int encoding) in order)
        {
            if (Find(maps, platform, encoding) is { } found)
            {
                return (found, MapLookup.Unicode);
            }
        }

        if (Find(maps, 1, 0) is { } macRoman)
        {
            return (macRoman, MapLookup.MacRoman);
        }

        CharacterMap? mac = Array.Find(maps, map => map.Platform == 1 && map.Format != 14);
        return (mac, MapLookup.Ascii);
    }

    private static uint[] CreateCharacterCache()
    {
        var cache = new uint[256];
        Array.Fill(cache, uint.MaxValue);
        return cache;
    }

    // OS2::get_font_page: fsSelection's high byte in a version 0 OS/2 table HarfBuzz accepts, 78 bytes or more.
    private static int FontPage(ReadOnlySpan<byte> data, SfntDirectory? directory)
    {
        if (directory is null || !directory.TryFind(Os2Tag, out SfntTable os2) || os2.Length < 78)
        {
            return 0;
        }

        return OpenType.U16(data, (int)os2.Offset) == 0 ? OpenType.U16(data, (int)os2.Offset + 62) & 0xFF00 : 0;
    }

    private static CharacterMap? Find(CharacterMap[] maps, int platform, int encoding)
    {
        foreach (CharacterMap map in maps)
        {
            if (map.Platform == platform && map.Encoding == encoding && map.Format != 14)
            {
                return map;
            }
        }

        return null;
    }
}
