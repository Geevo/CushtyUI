using CushtyUI.Text.Fonts.Cff;
using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// One face of a TrueType or OpenType font, read from the file's bytes: its metrics, names and flags, which code
/// maps to which glyph, and each glyph's outline in font units. Opening a face is laid out as FreeType's sfnt and
/// TrueType drivers (sfobjs.c, ttobjs.c and ftobjs.c, FreeType License) are where the format leaves a choice of how,
/// so that a face FreeType opens is opened here with the same metrics, names and flags, and one FreeType refuses is
/// refused here: the same tables are needed, the same damage is repaired and the same values are fallen back to.
/// The horizontal extents, underline and strikeout are also given as HarfBuzz gives them, which reads the tables
/// on its own terms. An OpenType face with CFF outlines opens for its metrics and code maps; its glyphs aren't
/// read. A face reads its file only when asked, holds no handle and is safe to read from one thread at a time.
/// </summary>
public sealed class FontFace
{
    private const int SmallestUnitsPerEm = 16;
    private const int LargestUnitsPerEm = 16384;
    private const ushort SelectorPlatform = 0;
    private const ushort SelectorEncoding = 5;
    private const int SelectorFormat = 14;

    private readonly ReadOnlyMemory<byte> _file;
    private readonly GlyphLocations _locations;
    private readonly MetricsTable _metrics;
    private readonly CharacterMap[] _maps;
    private readonly int _selected;
    private readonly int _selectors;
    private readonly HarfBuzzMetrics _harfBuzz;
    private readonly VariationTables _variationTables;
    private readonly CffFont? _cff;
    private readonly BitmapStrikes? _bitmaps;
    private readonly ColorPaletteTable? _palettes;
    private readonly ColorGlyphTable? _colorGlyphs;
    private FaceVariations? _variations;
    private MetricsVariations? _metricsVariations;
    private bool _metricsVariationsRead;

    private FontFace(ReadOnlyMemory<byte> file, in FaceData data)
    {
        _file = file;
        _locations = data.Locations;
        _metrics = data.Metrics;
        _maps = data.Maps;
        _selected = CharacterMap.FindUnicode(data.Maps);
        _selectors = FindSelectors(data.Maps);
        _harfBuzz = data.HarfBuzz;
        _variationTables = data.Variations;
        _cff = data.Cff;
        _bitmaps = data.Bitmaps;
        _palettes = data.Palettes;
        _colorGlyphs = data.ColorGlyphs;
        _variations = data.FaceVariations;
        Directory = data.Directory;
        GlyphCount = data.GlyphCount;
        UnitsPerEm = data.UnitsPerEm;
        XMin = data.XMin;
        YMin = data.YMin;
        XMax = data.XMax;
        YMax = data.YMax;
        Ascender = data.Ascender;
        Descender = data.Descender;
        Height = data.Height;
        MaxAdvanceWidth = data.MaxAdvanceWidth;
        MaxAdvanceHeight = data.MaxAdvanceHeight;
        UnderlinePosition = data.UnderlinePosition;
        UnderlineThickness = data.UnderlineThickness;
        ItalicAngle = data.ItalicAngle;
        FixedSizeCount = data.FixedSizeCount;
        FixedSizes = data.Bitmaps?.FixedSizes ?? [];
        FaceFlags = data.FaceFlags;
        StyleFlags = data.StyleFlags;
        OutlineFormat = data.OutlineFormat;
        FamilyName = data.FamilyName;
        StyleName = data.StyleName;
        FullName = data.FullName;
        PostScriptName = data.PostScriptName;
        var maps = new FontCharacterMap[data.Maps.Length];
        for (int i = 0; i < maps.Length; i++)
        {
            CharacterMap map = data.Maps[i];
            maps[i] = new FontCharacterMap(map.Platform, map.Encoding, map.Format, map.Kind);
        }

        CharacterMaps = maps;
    }

    /// <summary>How many glyphs the face has: maxp's count, cut down where loca has too few entries.</summary>
    public int GlyphCount { get; }

    /// <summary>The font units in an em, 16 to 16384; 0 for a face of bitmaps only.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The left of the box every glyph fits in, from head, in font units.</summary>
    public int XMin { get; }

    /// <summary>The bottom of the box every glyph fits in.</summary>
    public int YMin { get; }

    /// <summary>The right of the box every glyph fits in.</summary>
    public int XMax { get; }

    /// <summary>The top of the box every glyph fits in.</summary>
    public int YMax { get; }

    /// <summary>How far above the baseline a line reaches, from OS/2 or hhea as FreeType chooses.</summary>
    public int Ascender { get; }

    /// <summary>How far below the baseline a line reaches, negative below it.</summary>
    public int Descender { get; }

    /// <summary>The distance from one baseline to the next.</summary>
    public int Height { get; }

    /// <summary>The widest advance of any glyph, from hhea.</summary>
    public int MaxAdvanceWidth { get; }

    /// <summary>The tallest vertical advance, from vhea, or the line's height for a face without one.</summary>
    public int MaxAdvanceHeight { get; }

    /// <summary>The middle of the underline, below the baseline when negative, as FreeType gives it.</summary>
    public int UnderlinePosition { get; }

    /// <summary>The underline's thickness.</summary>
    public int UnderlineThickness { get; }

    /// <summary>The italic angle from post, in degrees as 16.16 fixed point, counterclockwise from upright.</summary>
    public int ItalicAngle { get; }

    /// <summary>How many bitmap strikes the face has with a size.</summary>
    public int FixedSizeCount { get; }

    /// <summary>The bitmap strikes of the face, as FreeType's available_sizes gives them.</summary>
    public IReadOnlyList<FontBitmapSize> FixedSizes { get; }

    /// <summary>How many colour palettes the face's CPAL table defines, 0 without CPAL.</summary>
    public int PaletteCount => _palettes?.PaletteCount ?? 0;

    /// <summary>How many colour entries each CPAL palette has, 0 without CPAL.</summary>
    public int PaletteEntryCount => _palettes?.EntryCount ?? 0;

    /// <summary>Whether the face has COLR colour glyphs, v0 layers or v1 paints, and a palette to paint them.</summary>
    public bool HasColorGlyphs => _palettes is not null && _colorGlyphs is not null;

    /// <summary>Whether the face has colour bitmap strikes (CBDT or sbix) to draw its glyphs from.</summary>
    public bool HasColorBitmaps => _bitmaps is not null && FixedSizeCount > 0;

    /// <summary>Whether <paramref name="glyph"/> has a COLR v0 or v1 colour paint.</summary>
    public bool HasColorPaint(uint glyph)
    {
        return _palettes is not null && _colorGlyphs is not null && _colorGlyphs.HasGlyph(_file.Span, glyph);
    }

    internal ReadOnlySpan<byte> FileSpan => _file.Span;

    internal ReadOnlyMemory<byte> FileMemory => _file;

    internal SfntDirectory? Directory { get; }

    internal GlyphLocations Locations => _locations;

    internal MetricsTable HorizontalMetrics => _metrics;

    internal CharacterMap[] CharacterMapTables => _maps;

    internal FaceVariations? HarfBuzzVariations =>
        (FaceFlags & FontFaceFlags.Variation) != 0 ? _variations : null;

    /// <summary>Counts the changes to the face's variation coordinates, for what caches results at them.</summary>
    internal int VariationSerial { get; private set; }

    internal ColorPaletteTable? ColorPalettes => _palettes;

    internal ColorGlyphTable? ColorGlyphs => _colorGlyphs;

    /// <summary>The normalised coordinates as HarfBuzz keeps them, 2.14; empty at the default instance.</summary>
    internal ReadOnlySpan<int> HarfBuzzVariationCoordinates =>
        (FaceFlags & FontFaceFlags.Variation) != 0 && _variations is not null
            ? _variations.HarfBuzzCoordinates
            : default;

    internal ReadOnlySpan<long> NormalizedVariationCoordinates =>
        (FaceFlags & FontFaceFlags.Variation) != 0 && _variations is not null
            ? _variations.Normalized
            : default;

    /// <summary>
    /// What the face has, as FreeType's face flags say. <see cref="FontFaceFlags.Variation"/> comes and goes as
    /// design coordinates are set.
    /// </summary>
    public FontFaceFlags FaceFlags { get; private set; }

    /// <summary>Whether the face is bold or italic, as FreeType's style flags say.</summary>
    public FontStyleFlags StyleFlags { get; }

    /// <summary>Whether the glyphs are TrueType's quadratic outlines or CFF's cubic ones.</summary>
    public FontOutlineFormat OutlineFormat { get; }

    /// <summary>The family's name, as FreeType chooses it among the name table's, or null with none.</summary>
    public string? FamilyName { get; }

    /// <summary>The style's name within the family, or null.</summary>
    public string? StyleName { get; }

    /// <summary>The full name, family and style, or null.</summary>
    public string? FullName { get; }

    /// <summary>The PostScript name, as FreeType's FT_Get_Postscript_Name finds it, or null.</summary>
    public string? PostScriptName { get; }

    /// <summary>The cmap subtables read, in the table's order.</summary>
    public IReadOnlyList<FontCharacterMap> CharacterMaps { get; }

    /// <summary>The subtable codes are looked up in: the one FreeType selects, or -1 for none.</summary>
    public int SelectedCharacterMap => _selected;

    /// <summary>
    /// Opens the face at <paramref name="faceIndex"/> of a font file, a collection's or 0 for a single font, or
    /// gives null and says in <paramref name="error"/> why it can't be. The face reads the memory as it is asked
    /// things, so it must not change while the face is used.
    /// </summary>
    public static FontFace? Open(ReadOnlyMemory<byte> file, int faceIndex, out FontError error)
    {
        error = Read(file.Span, faceIndex, out FaceData data);
        return error == FontError.None ? new FontFace(file, data) : null;
    }

    /// <summary>The glyph a character code maps to in the selected subtable, or 0 for none.</summary>
    public uint GlyphIndex(uint code)
    {
        if (_selected < 0)
        {
            return 0;
        }

        uint glyph = _maps[_selected].Index(_file.Span, code);
        return glyph < (uint)GlyphCount ? glyph : 0;
    }

    /// <summary>
    /// The glyph a character code takes with a variation selector after it, from the format 14 subtable, or 0
    /// where it names none, as FreeType's FT_Face_GetCharVariantIndex does.
    /// </summary>
    public uint GlyphIndex(uint code, uint selector)
    {
        if (_selected < 0 || _selectors < 0 || _maps[_selected].Kind != FontEncoding.Unicode)
        {
            return 0;
        }

        uint glyph = _maps[_selectors].VariantIndex(_file.Span, _maps[_selected], code, selector);
        return glyph < (uint)GlyphCount ? glyph : 0;
    }

    /// <summary>
    /// The first code the selected subtable maps to a glyph, and the glyph in <paramref name="glyph"/>; a glyph
    /// of 0 means there is none. Walks as FreeType's FT_Get_First_Char does.
    /// </summary>
    public uint FirstCharacter(out uint glyph)
    {
        glyph = 0;
        if (_selected < 0 || GlyphCount == 0)
        {
            return 0;
        }

        glyph = GlyphIndex(0);
        return glyph == 0 ? NextCharacter(0, out glyph) : 0;
    }

    /// <summary>
    /// The next code after <paramref name="code"/> mapped to a glyph, as FreeType's FT_Get_Next_Char finds it; a
    /// glyph of 0 means there is none.
    /// </summary>
    public uint NextCharacter(uint code, out uint glyph)
    {
        glyph = 0;
        if (_selected < 0 || GlyphCount == 0)
        {
            return 0;
        }

        CharacterMap map = _maps[_selected];
        ReadOnlySpan<byte> file = _file.Span;
        do
        {
            glyph = map.Next(file, ref code);
        }
        while (glyph >= (uint)GlyphCount);

        return glyph == 0 ? 0 : code;
    }

    /// <summary>
    /// The axes of a variable face and its named instances, as FreeType's FT_Get_MM_Var gives them, or null and
    /// the reason in <paramref name="error"/>: <see cref="FontError.InvalidArgument"/> for a face without
    /// <see cref="FontFaceFlags.MultipleMasters"/>.
    /// </summary>
    public FontVariations? GetVariations(out FontError error)
    {
        error = EnsureVariations();
        return _variations?.Public;
    }

    /// <summary>
    /// Sets a variable face's design coordinates, one for each axis in 16.16, as FreeType's
    /// FT_Set_Var_Design_Coordinates does: axes past those given take their defaults, values past an axis's range
    /// are clamped to it, and glyphs then load at that point of the design space. The face has
    /// <see cref="FontFaceFlags.Variation"/> while any coordinate given is away from its default. No coordinates
    /// on a face that isn't a variation does nothing.
    /// </summary>
    public FontError SetDesignCoordinates(ReadOnlySpan<long> coordinates)
    {
        if (coordinates.Length == 0 && (FaceFlags & FontFaceFlags.Variation) == 0)
        {
            return FontError.None;
        }

        FontError error = EnsureVariations();
        if (error != FontError.None)
        {
            return error;
        }

        error = _variations!.SetDesign(_file.Span, coordinates, out bool variable, out bool unchanged);
        if (error != FontError.None || unchanged)
        {
            return error;
        }

        VariationSerial++;

        if (variable)
        {
            FaceFlags |= FontFaceFlags.Variation;
        }
        else
        {
            FaceFlags &= ~FontFaceFlags.Variation;
        }

        return FontError.None;
    }

    /// <summary>
    /// The design coordinates the face is at, as FreeType's FT_Get_Var_Design_Coordinates gives them: every
    /// axis's default where the face isn't a variation, and those past the axes 0.
    /// </summary>
    public FontError GetDesignCoordinates(Span<long> coordinates)
    {
        FontError error = EnsureVariations();
        return error == FontError.None ? _variations!.GetDesign(_file.Span, coordinates) : error;
    }

    /// <summary>
    /// The coordinates normalised to -1 to 1 in 16.16, through avar, as FreeType's FT_Get_Var_Blend_Coordinates
    /// gives them: 0 where the face isn't a variation.
    /// </summary>
    public FontError GetNormalizedCoordinates(Span<long> coordinates)
    {
        FontError error = EnsureVariations();
        return error == FontError.None ? _variations!.GetNormalized(_file.Span, coordinates) : error;
    }

    /// <summary>
    /// Loads a CFF glyph hinted at a size, as FT_Load_Glyph with FT_LOAD_TARGET_LIGHT does, which hints a CFF face
    /// with its driver's own hinter: the outline in 26.6 pixels, its box and advance fitted to whole pixels and its
    /// linear advance in 16.16 pixels. The scales are FT_Size_Metrics' x_scale and y_scale, 16.16 from font units
    /// to 26.6 pixels. A TrueType face's glyphs are hinted by the auto-hinter instead: NotSupported.
    /// </summary>
    internal FontError LoadHintedGlyph(uint glyph, long xScale, long yScale, FontGlyphOutline outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (_cff is null)
        {
            outline.Clear();
            return FontError.NotSupported;
        }

        var cffLoad = new CffGlyphLoad
        {
            Outline = outline,
            GlyphCount = (uint)GlyphCount,
            Metrics = _metrics,
            Variations = (FaceFlags & FontFaceFlags.Variation) != 0 ? _variations : null,
            Normalized = _variations is null ? default : _variations.Normalized,
            UnitsPerEm = UnitsPerEm,
            XScale = xScale,
            YScale = yScale,
            Hinting = true,
        };
        FontError error = _cff.Interpreter.Load(_file.Span, glyph, in cffLoad);
        if (error != FontError.None)
        {
            return error;
        }

        // The builder's outline always passes FT_Load_Glyph's FT_Outline_Check; then ft_glyphslot_grid_fit_metrics
        // and the linear advance in 16.16 pixels.
        long right = FixedMath.PixCeil(unchecked(outline.BearingX + outline.Width));
        long bottom = FixedMath.PixFloor(unchecked(outline.BearingY - outline.Height));
        outline.BearingX = FixedMath.PixFloor(outline.BearingX);
        outline.BearingY = FixedMath.PixCeil(outline.BearingY);
        outline.Width = unchecked(right - outline.BearingX);
        outline.Height = unchecked(outline.BearingY - bottom);
        outline.HorizontalAdvance = FixedMath.PixRound(outline.HorizontalAdvance);
        outline.LinearHorizontalAdvance = FixedMath.MulDiv(outline.LinearHorizontalAdvance, xScale, 64);
        return FontError.None;
    }

    /// <summary>
    /// Loads a glyph's outline in font units into <paramref name="outline"/>, which keeps its arrays from one
    /// glyph to the next, so a glyph loads without allocating once the outline has held one as big. On an error
    /// the outline is left empty.
    /// </summary>
    public FontError LoadGlyph(uint glyph, FontGlyphOutline outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (_cff is not null)
        {
            var cffLoad = new CffGlyphLoad
            {
                Outline = outline,
                GlyphCount = (uint)GlyphCount,
                Metrics = _metrics,
                Variations = (FaceFlags & FontFaceFlags.Variation) != 0 ? _variations : null,
                Normalized = _variations is null ? default : _variations.Normalized,
            };
            return _cff.Interpreter.Load(_file.Span, glyph, in cffLoad);
        }

        var load = new GlyphLoad
        {
            File = _file.Span,
            Locations = _locations,
            Metrics = _metrics,
            GlyphCount = (uint)GlyphCount,
            Outline = outline,
            Variations = (FaceFlags & FontFaceFlags.Variation) != 0 ? _variations : null,
        };
        return GlyphLoader.Load(ref load, glyph);
    }

    /// <summary>
    /// Selects the bitmap strike at <paramref name="strikeIndex"/> and returns its size metrics, as FreeType's
    /// FT_Select_Size does.
    /// </summary>
    public FontError SelectSize(int strikeIndex, out FontStrikeMetrics metrics)
    {
        metrics = default;
        if (_bitmaps is null || FixedSizeCount == 0)
        {
            return FontError.InvalidArgument;
        }

        return _bitmaps.SelectSize(
            _file.Span,
            strikeIndex,
            (FaceFlags & FontFaceFlags.Scalable) != 0,
            Ascender,
            Descender,
            Height,
            MaxAdvanceWidth,
            UnitsPerEm,
            out metrics);
    }

    /// <summary>
    /// Loads a bitmap glyph from the strike at <paramref name="strikeIndex"/> into <paramref name="bitmap"/>,
    /// matching FreeType's FT_Select_Size + FT_Load_Glyph(FT_LOAD_COLOR | FT_LOAD_RENDER). Reuses the bitmap's
    /// buffers so warm loads allocate nothing.
    /// </summary>
    public FontError LoadBitmapGlyph(int strikeIndex, uint glyph, FontGlyphBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (_bitmaps is null || FixedSizeCount == 0)
        {
            bitmap.Clear();
            return FontError.InvalidArgument;
        }

        return _bitmaps.LoadGlyph(
            _file.Span,
            strikeIndex,
            glyph,
            GlyphCount,
            (FaceFlags & FontFaceFlags.Scalable) != 0,
            (FaceFlags & FontFaceFlags.Sbix) != 0,
            Ascender,
            Descender,
            Height,
            MaxAdvanceWidth,
            UnitsPerEm,
            _metrics,
            _locations,
            bitmap);
    }

    /// <summary>
    /// HarfBuzz's line extents, hb_font_get_h_extents with its own functions, in the face's units: OS/2's
    /// typographic ones when its flag says to use them, else hhea's, each varied by MVAR at the face's coordinates;
    /// false where neither table has them, the three then 0. HarfBuzz gives a size as roundf(value * scale / units
    /// per em), the scale over the units worked out first, in floats.
    /// </summary>
    public bool TryGetLineMetrics(out float ascender, out float descender, out float lineGap)
    {
        HarfBuzzMetrics hb = _harfBuzz;
        if (hb.Os2Valid && (hb.Os2Selection & Os2Table.UseTypoMetricsBit) != 0)
        {
            ascender = MathF.Abs(hb.TypoAscender + MetricDelta(AscenderTag));
            descender = -MathF.Abs(hb.TypoDescender + MetricDelta(DescenderTag));
            lineGap = hb.TypoLineGap + MetricDelta(LineGapTag);
            return true;
        }

        if (hb.HorizontalHeaderValid)
        {
            ascender = MathF.Abs(hb.HorizontalAscender + MetricDelta(AscenderTag));
            descender = -MathF.Abs(hb.HorizontalDescender + MetricDelta(DescenderTag));
            lineGap = hb.HorizontalLineGap + MetricDelta(LineGapTag);
            return true;
        }

        ascender = 0;
        descender = 0;
        lineGap = 0;
        return false;
    }

    /// <summary>
    /// The underline's offset from the baseline and its size, from post and varied by MVAR, as HarfBuzz's
    /// hb_ot_metrics_get_position gives them for 'undo' and 'unds' before scaling; false where HarfBuzz finds no
    /// post table it takes.
    /// </summary>
    public bool TryGetUnderline(out float offset, out float size)
    {
        bool found = _harfBuzz.PostValid;
        offset = found ? _harfBuzz.UnderlinePosition + MetricDelta(UnderlineOffsetTag) : 0;
        size = found ? _harfBuzz.UnderlineThickness + MetricDelta(UnderlineSizeTag) : 0;
        return found;
    }

    /// <summary>
    /// The strikeout's offset from the baseline and its size, from OS/2 and varied by MVAR, as HarfBuzz gives them
    /// for 'stro' and 'strs' before scaling; false where HarfBuzz finds no OS/2 table it takes.
    /// </summary>
    public bool TryGetStrikeout(out float offset, out float size)
    {
        bool found = _harfBuzz.Os2Valid;
        offset = found ? _harfBuzz.StrikeoutPosition + MetricDelta(StrikeoutOffsetTag) : 0;
        size = found ? _harfBuzz.StrikeoutSize + MetricDelta(StrikeoutSizeTag) : 0;
        return found;
    }

    // MVAR's tags for the metrics above.
    private const uint AscenderTag = 0x68617363;
    private const uint DescenderTag = 0x68647363;
    private const uint LineGapTag = 0x686C6770;
    private const uint UnderlineOffsetTag = 0x756E646F;
    private const uint UnderlineSizeTag = 0x756E6473;
    private const uint StrikeoutOffsetTag = 0x7374726F;
    private const uint StrikeoutSizeTag = 0x73747273;

    // hb_ot_metrics_get_variation: a metric's MVAR delta at the face's coordinates, MVAR read when first asked.
    private float MetricDelta(uint tag)
    {
        if (!_metricsVariationsRead)
        {
            _metricsVariationsRead = true;
            _metricsVariations = MetricsVariations.Read(_file.Span, _harfBuzz.MetricsVariations);
        }

        return _metricsVariations is null
            ? 0f
            : _metricsVariations.Delta(_file.Span, tag, HarfBuzzVariationCoordinates);
    }

    // FreeType's find_variant_selector_charmap: the first Unicode-platform subtable of variation selectors.
    private static int FindSelectors(CharacterMap[] maps)
    {
        for (int i = 0; i < maps.Length; i++)
        {
            CharacterMap map = maps[i];
            if (map.Platform == SelectorPlatform && map.Encoding == SelectorEncoding && map.Format == SelectorFormat)
            {
                return i;
            }
        }

        return -1;
    }

    // FreeType's ft_face_get_mm_service, then TT_Get_MM_Var as it first reads fvar and avar.
    private FontError EnsureVariations()
    {
        if ((FaceFlags & FontFaceFlags.MultipleMasters) == 0)
        {
            return FontError.InvalidArgument;
        }

        if (_variations is not null)
        {
            return FontError.None;
        }

        return FaceVariations.Create(_file.Span, _variationTables, out _variations);
    }

    // sfnt_init_face and tt_face_init: the face's directory, then its tables.
    private static FontError Read(ReadOnlySpan<byte> file, int faceIndex, out FaceData data)
    {
        data = default;
        FontError error = SfntDirectory.ReadContainer(file, out long[] offsets);
        if (error != FontError.None)
        {
            return error;
        }

        if (faceIndex < 0 || faceIndex >= offsets.Length)
        {
            return FontError.InvalidArgument;
        }

        error = SfntDirectory.Read(file, offsets[faceIndex], out SfntDirectory? found);
        if (error != FontError.None || found is null)
        {
            return error;
        }

        SfntDirectory directory = found;
        data.Directory = directory;
        uint format = directory.FormatTag;
        bool trueType = format is SfntTag.TrueType or SfntTag.TrueTypeWindows31 or SfntTag.AppleTrueType
            or SfntTag.AppleKeyboard or SfntTag.AppleLastResort;
        if (!trueType && format != SfntTag.OpenTypeCff)
        {
            return FontError.UnknownFileFormat;
        }

        if (!trueType && !directory.Has(SfntTag.Head))
        {
            error = LoadPureCff(file, directory, ref data);
            if (error != FontError.None)
            {
                return error;
            }

            data.HarfBuzz = HarfBuzzMetrics.Read(file, directory);
            return FontError.None;
        }

        error = LoadFace(file, directory, ref data);
        if (error != FontError.None)
        {
            return error;
        }

        data.OutlineFormat = trueType ? FontOutlineFormat.TrueType : FontOutlineFormat.Cff;
        data.HarfBuzz = HarfBuzzMetrics.Read(file, directory);
        error = trueType ? LoadTrueType(file, directory, ref data) : LoadCff(file, directory, ref data);
        if (error != FontError.None)
        {
            return error;
        }

        // FT_Open_Face's own checks of a scalable face.
        if ((data.FaceFlags & FontFaceFlags.Scalable) != 0)
        {
            if (data.Height < 0)
            {
                data.Height = (short)-data.Height;
            }

            if ((data.FaceFlags & FontFaceFlags.Vertical) == 0)
            {
                data.MaxAdvanceHeight = (short)data.Height;
            }
        }

        foreach (CharacterMap map in data.Maps)
        {
            map.GlyphCount = data.GlyphCount;
        }

        return FontError.None;
    }

    // tt_face_init past sfnt_load_face: loca, and whether a face of bitmaps with one outline is still scalable.
    private static FontError LoadTrueType(ReadOnlySpan<byte> file, SfntDirectory directory, ref FaceData data)
    {
        if ((data.FaceFlags & (FontFaceFlags.Scalable | FontFaceFlags.Sbix)) == 0)
        {
            return FontError.None;
        }

        int glyphCount = data.GlyphCount;
        FontError error = GlyphLocations.Read(
            file, directory, data.IndexToLocFormat, ref glyphCount, out GlyphLocations loca);
        if (error != FontError.None)
        {
            return error;
        }

        data.GlyphCount = glyphCount;
        data.Locations = loca;
        if (data.FixedSizeCount > 0 && loca.Count > 0 && loca.OnlyFirstGlyphHasOutline(file))
        {
            data.FaceFlags &= ~FontFaceFlags.Scalable;
        }

        return FontError.None;
    }

    // cff_face_init past sfnt_load_face: the CFF or CFF2 table, whose charstrings give the glyph count, and the
    // default named instance of a variable face, which FreeType sets as it opens one and which fails where fvar
    // can't be read.
    private static FontError LoadCff(ReadOnlySpan<byte> file, SfntDirectory directory, ref FaceData data)
    {
        FontError error = CffFont.Load(file, directory, data.UnitsPerEm, false, out CffFont? cff);
        if (error != FontError.None || cff is null)
        {
            return error;
        }

        data.Cff = cff;
        data.GlyphCount = (int)cff.GlyphCount;

        // CID-keyed and CFF2 fonts have no glyph names; the others have them in their charset.
        if (!cff.IsCidKeyed && !cff.IsCff2)
        {
            data.FaceFlags |= FontFaceFlags.GlyphNames;
        }

        // FT_Set_Named_Instance(face, 0), as cff_face_init calls it: TT_Get_MM_Var, then TT_Set_Var_Design to the
        // defaults, which leaves the normalised coordinates the charstrings' blends read, through avar, of every
        // axis, rather than none.
        if ((data.FaceFlags & FontFaceFlags.MultipleMasters) != 0)
        {
            error = FaceVariations.Create(file, data.Variations, out data.FaceVariations);
            if (error == FontError.None && data.FaceVariations is not null)
            {
                error = data.FaceVariations.SetDesign(file, [], out _, out _);
            }
        }

        return error;
    }

    // cff_face_init's pure CFF path, which FreeType takes for an OTTO file without head: no sfnt table is read but
    // cmap, whose maps FreeType doesn't build there, and the face's metrics and flags come from the Top DICT. The
    // port doesn't read the names FreeType makes from the CFF's strings, nor the character map it makes of the
    // glyph names, so it gives none, and no bold flag from the DICT's weight; only a damaged font goes this way.
    private static FontError LoadPureCff(ReadOnlySpan<byte> file, SfntDirectory directory, ref FaceData data)
    {
        FontError error = CffFont.Load(file, directory, 0, true, out CffFont? cff);
        if (error != FontError.None || cff is null)
        {
            return error;
        }

        CffFontDict dict = cff.TopFont.FontDict;
        data.Cff = cff;
        data.Maps = [];
        data.OutlineFormat = FontOutlineFormat.Cff;
        data.GlyphCount = cff.CidGlyphs is null ? (int)cff.GlyphCount : cff.CidGlyphs.Length;
        data.XMin = (int)(dict.BoxXMin >> 16);
        data.YMin = (int)(dict.BoxYMin >> 16);
        data.XMax = (int)((dict.BoxXMax + 0xFFFF) >> 16);
        data.YMax = (int)((dict.BoxYMax + 0xFFFF) >> 16);
        data.UnitsPerEm = (ushort)dict.UnitsPerEm;
        data.Ascender = (short)data.YMax;
        data.Descender = (short)data.YMin;
        data.Height = (short)(data.UnitsPerEm * 12 / 10);
        if (data.Height < data.Ascender - data.Descender)
        {
            data.Height = (short)(data.Ascender - data.Descender);
        }

        data.UnderlinePosition = dict.UnderlinePosition;
        data.UnderlineThickness = dict.UnderlineThickness;
        FontFaceFlags flags = FontFaceFlags.Scalable | FontFaceFlags.Horizontal | FontFaceFlags.Sfnt;
        if (dict.IsFixedPitch)
        {
            flags |= FontFaceFlags.FixedWidth;
        }

        if (!cff.IsCidKeyed && !cff.IsCff2)
        {
            flags |= FontFaceFlags.GlyphNames;
        }

        data.FaceFlags = flags;
        data.StyleFlags = dict.ItalicAngle != 0 ? FontStyleFlags.Italic : 0;

        // FT_Open_Face's own checks of a scalable face.
        if (data.Height < 0)
        {
            data.Height = (short)-data.Height;
        }

        data.MaxAdvanceHeight = (short)data.Height;
        return FontError.None;
    }

    // sfnt_load_face.
    private static FontError LoadFace(ReadOnlySpan<byte> file, SfntDirectory directory, ref FaceData data)
    {
        bool hasOutline = directory.Has(SfntTag.Glyphs) || directory.Has(SfntTag.Cff) || directory.Has(SfntTag.Cff2);
        bool hasColorLocations = directory.Has(SfntTag.ColorBitmapLocations);
        bool hasColorData = directory.Has(SfntTag.ColorBitmapData);
        bool hasBitmapLocations = directory.Has(SfntTag.BitmapLocations);
        bool hasAppleLocations = directory.Has(SfntTag.AppleBitmapLocations);
        bool hasSbix = directory.Has(SfntTag.StandardBitmapGraphics);

        // A face without outlines may be an Apple bitmap font, whose bhed stands for head.
        HeadTable head = default;
        bool appleBitmaps = false;
        if (!hasOutline)
        {
            appleBitmaps = HeadTable.Read(file, directory, SfntTag.AppleBitmapHead, out head) == FontError.None;
        }

        if (!appleBitmaps || hasSbix)
        {
            FontError headError = HeadTable.Read(file, directory, SfntTag.Head, out head);
            if (headError != FontError.None)
            {
                return headError;
            }
        }

        if (hasColorLocations || hasColorData)
        {
            hasOutline = false;
        }

        if (head.UnitsPerEm is < SmallestUnitsPerEm or > LargestUnitsPerEm)
        {
            return FontError.InvalidTable;
        }

        data.IndexToLocFormat = head.IndexToLocFormat;
        data.GlyphCount = ReadGlyphCount(file, directory);
        data.Maps = CharacterMap.ReadAll(file, directory, data.GlyphCount);
        NameTable names = NameTable.Read(file, directory);
        bool glyphNamesMissing = PostTable.Read(file, directory, out PostTable post) != FontError.None;

        MetricsHeader horizontal = default;
        MetricsHeader vertical = default;
        MetricsTable verticalMetrics = default;
        bool hasVertical = false;
        var os2 = default(Os2Table);
        if (!appleBitmaps)
        {
            FontError error = LoadMetrics(file, directory, ref hasOutline, out horizontal, out MetricsTable metrics);
            if (error != FontError.None)
            {
                return error;
            }

            data.Metrics = metrics;
            FontError verticalError = MetricsHeader.Read(file, directory, SfntTag.VerticalHeader, out vertical);
            if (verticalError == FontError.None)
            {
                if (directory.TryFind(SfntTag.VerticalMetrics, out SfntTable vmtx))
                {
                    hasVertical = true;
                    verticalMetrics = new MetricsTable(vmtx.Offset, vmtx.Length, vertical.MetricCount);
                }
            }
            else if (verticalError != FontError.MissingTable)
            {
                return verticalError;
            }

            if (Os2Table.Read(file, directory, out os2) != FontError.None)
            {
                os2 = default(Os2Table) with { Version = Os2Table.Missing };
            }
        }
        else
        {
            os2 = default(Os2Table) with { Version = Os2Table.Missing };
        }

        bool hasOs2 = os2.Version != Os2Table.Missing;
        StrikeTable strikes = StrikeTable.None;
        int sizes = 0;
        bool overlay = false;
        if (hasColorLocations || hasBitmapLocations || hasAppleLocations || hasSbix)
        {
            BitmapStrikes? bitmaps = BitmapStrikes.Load(
                file, directory, head.UnitsPerEm, horizontal, verticalMetrics, hasVertical, os2);
            if (bitmaps is not null)
            {
                data.Bitmaps = bitmaps;
                strikes = bitmaps.Kind;
                sizes = bitmaps.FixedSizes.Length;
                overlay = bitmaps.Overlay;
            }
        }

        bool variable = SfntFaceChecks.HasVariations(file, directory);
        bool palettes = SfntFaceChecks.HasPalettes(file, directory);
        bool layers = SfntFaceChecks.HasColorLayers(file, directory, palettes, variable);
        bool svg = SfntFaceChecks.HasSvg(file, directory);
        bool kerning = SfntFaceChecks.HasKerning(file, directory);
        data.Palettes = ColorPaletteTable.Load(file, directory);
        if (data.Palettes is not null)
        {
            data.ColorGlyphs = ColorGlyphTable.Load(file, directory);
        }

        ReadNames(file, names, hasOs2 && (os2.Selection & Os2Table.WeightWidthSlopeBit) != 0, ref data);
        data.FullName = names.Get(file, NameTable.FullNameId);
        data.PostScriptName = names.GetPostScriptName(file);

        FontFaceFlags flags = FontFaceFlags.Sfnt | FontFaceFlags.Horizontal;
        if (strikes is StrikeTable.ColorBitmapLocations or StrikeTable.StandardBitmapGraphics || layers || svg)
        {
            flags |= FontFaceFlags.Color;
        }

        if (hasOutline)
        {
            flags |= hasSbix ? FontFaceFlags.Sbix : FontFaceFlags.Scalable;
        }

        if (!glyphNamesMissing && post.Format != PostTable.NoGlyphNames)
        {
            flags |= FontFaceFlags.GlyphNames;
        }

        if (post.FixedPitch != 0)
        {
            flags |= FontFaceFlags.FixedWidth;
        }

        if (hasVertical)
        {
            flags |= FontFaceFlags.Vertical;
        }

        if (kerning)
        {
            flags |= FontFaceFlags.Kerning;
        }

        if (variable)
        {
            flags |= FontFaceFlags.MultipleMasters;
            data.Variations = VariationTables.Find(file, directory, names);
        }

        if (svg)
        {
            flags |= FontFaceFlags.Svg;
        }

        if (overlay)
        {
            flags |= FontFaceFlags.SbixOverlay;
        }

        if (sizes > 0)
        {
            flags |= FontFaceFlags.FixedSizes;
            data.FixedSizeCount = sizes;
        }

        if ((flags & (FontFaceFlags.FixedSizes | FontFaceFlags.Scalable)) == 0)
        {
            flags |= FontFaceFlags.Scalable;
        }

        data.FaceFlags = flags;
        data.StyleFlags = StyleOf(hasOutline && hasOs2, os2.Selection, head.MacStyle);
        data.ItalicAngle = post.ItalicAngle;

        // A face of bitmaps alone has none of these, as in FreeType: not even the underline from post.
        if ((flags & (FontFaceFlags.Scalable | FontFaceFlags.Sbix)) != 0)
        {
            data.UnderlinePosition = (short)(post.UnderlinePosition - (post.UnderlineThickness / 2));
            data.UnderlineThickness = post.UnderlineThickness;
            data.UnitsPerEm = head.UnitsPerEm;
            data.XMin = head.XMin;
            data.YMin = head.YMin;
            data.XMax = head.XMax;
            data.YMax = head.YMax;
            LineOf(horizontal, os2, ref data);
            data.MaxAdvanceWidth = (short)horizontal.AdvanceMaximum;
            data.MaxAdvanceHeight = hasVertical ? (short)vertical.AdvanceMaximum : (short)data.Height;
        }

        return FontError.None;
    }

    // hhea and hmtx, which a face needs but for an old Macintosh TrueType font without hhea.
    private static FontError LoadMetrics(
        ReadOnlySpan<byte> file,
        SfntDirectory directory,
        ref bool hasOutline,
        out MetricsHeader horizontal,
        out MetricsTable metrics)
    {
        metrics = default;
        FontError error = MetricsHeader.Read(file, directory, SfntTag.HorizontalHeader, out horizontal);
        if (error == FontError.None)
        {
            if (!directory.TryFind(SfntTag.HorizontalMetrics, out SfntTable hmtx))
            {
                return FontError.MissingTable;
            }

            metrics = new MetricsTable(hmtx.Offset, hmtx.Length, horizontal.MetricCount);
            return FontError.None;
        }

        if (error == FontError.MissingTable && directory.FormatTag == SfntTag.AppleTrueType)
        {
            hasOutline = false;
            return FontError.None;
        }

        return error;
    }

    // maxp's glyph count, 0 where the table is missing or too short for it.
    private static int ReadGlyphCount(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        bool found = directory.TryFind(SfntTag.MaximumProfile, out SfntTable maxp);
        if (!found || !BigEndian.Fits(file.Length, maxp.Offset, 6))
        {
            return 0;
        }

        return BigEndian.UInt16(file, (int)maxp.Offset + 4);
    }

    // The family and style names, by the ids FreeType tries in turn.
    private static void ReadNames(ReadOnlySpan<byte> file, NameTable names, bool weightWidthSlope, ref FaceData data)
    {
        if (weightWidthSlope)
        {
            data.FamilyName = names.Get(file, NameTable.TypographicFamilyId) ?? names.Get(file, NameTable.FamilyId);
            data.StyleName = names.Get(file, NameTable.TypographicStyleId) ?? names.Get(file, NameTable.StyleId);
            return;
        }

        data.FamilyName = names.Get(file, NameTable.WwsFamilyId)
            ?? names.Get(file, NameTable.TypographicFamilyId)
            ?? names.Get(file, NameTable.FamilyId);
        data.StyleName = names.Get(file, NameTable.WwsStyleId)
            ?? names.Get(file, NameTable.TypographicStyleId)
            ?? names.Get(file, NameTable.StyleId);
    }

    // Bold and italic from OS/2 for a face with outlines and the table, else from head's macStyle.
    private static FontStyleFlags StyleOf(bool fromOs2, ushort selection, ushort macStyle)
    {
        FontStyleFlags style = 0;
        if (fromOs2)
        {
            if ((selection & (Os2Table.ObliqueBit | Os2Table.ItalicBit)) != 0)
            {
                style |= FontStyleFlags.Italic;
            }

            if ((selection & Os2Table.BoldBit) != 0)
            {
                style |= FontStyleFlags.Bold;
            }

            return style;
        }

        if ((macStyle & 1) != 0)
        {
            style |= FontStyleFlags.Bold;
        }

        if ((macStyle & 2) != 0)
        {
            style |= FontStyleFlags.Italic;
        }

        return style;
    }

    // The ascender, descender and height FreeType gives a face: OS/2's typographic ones when its flag says to use
    // them, else hhea's, else, where hhea has neither, OS/2's typographic or Windows ones.
    private static void LineOf(MetricsHeader horizontal, Os2Table os2, ref FaceData data)
    {
        bool hasOs2 = os2.Version != Os2Table.Missing;
        int ascender;
        int descender;
        int height;
        if (hasOs2 && (os2.Selection & Os2Table.UseTypoMetricsBit) != 0)
        {
            ascender = os2.TypoAscender;
            descender = os2.TypoDescender;
            height = ascender - descender + os2.TypoLineGap;
        }
        else
        {
            ascender = horizontal.Ascender;
            descender = horizontal.Descender;
            height = ascender - descender + horizontal.LineGap;
            if (ascender == 0 && descender == 0 && hasOs2)
            {
                if (os2.TypoAscender != 0 || os2.TypoDescender != 0)
                {
                    ascender = os2.TypoAscender;
                    descender = os2.TypoDescender;
                    height = ascender - descender + os2.TypoLineGap;
                }
                else
                {
                    // Each is kept as a short before the height is worked out from them.
                    ascender = (short)os2.WinAscent;
                    descender = (short)-(short)os2.WinDescent;
                    height = ascender - descender;
                }
            }
        }

        // FreeType keeps the three as shorts.
        data.Ascender = (short)ascender;
        data.Descender = (short)descender;
        data.Height = (short)height;
    }

    // What opening a face finds, gathered before the face is made.
    private struct FaceData
    {
        public SfntDirectory? Directory;
        public GlyphLocations Locations;
        public MetricsTable Metrics;
        public CharacterMap[] Maps;
        public HarfBuzzMetrics HarfBuzz;
        public VariationTables Variations;
        public FaceVariations? FaceVariations;
        public CffFont? Cff;
        public BitmapStrikes? Bitmaps;
        public ColorPaletteTable? Palettes;
        public ColorGlyphTable? ColorGlyphs;
        public short IndexToLocFormat;
        public int GlyphCount;
        public int UnitsPerEm;
        public int XMin;
        public int YMin;
        public int XMax;
        public int YMax;
        public int Ascender;
        public int Descender;
        public int Height;
        public int MaxAdvanceWidth;
        public int MaxAdvanceHeight;
        public int UnderlinePosition;
        public int UnderlineThickness;
        public int ItalicAngle;
        public int FixedSizeCount;
        public FontFaceFlags FaceFlags;
        public FontStyleFlags StyleFlags;
        public FontOutlineFormat OutlineFormat;
        public string? FamilyName;
        public string? StyleName;
        public string? FullName;
        public string? PostScriptName;
    }
}
