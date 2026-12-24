// Follows FreeType 2.14.3's src/autofit/afglobal.c, aftypes.h, afshaper.c (the part built without HarfBuzz)
// and afadjust.c's lookups (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>AF_WritingSystem: which hinting code a style uses.</summary>
internal enum WritingSystem
{
    Dummy,
    Latin,
    Cjk,
    Indic,
}

/// <summary>
/// AF_ScriptClassRec: where a script's character ranges and nonbase ranges start in
/// AutoHinterTables.ScriptRanges, whether it is hinted top to bottom, and where its standard characters start in
/// AutoHinterTables.StandardCharacters.
/// </summary>
internal sealed record AutoHinterScript(
    string Name,
    int Ranges,
    int NonbaseRanges,
    bool TopToBottom,
    int StandardCharacters);

/// <summary>
/// AF_StyleClassRec: a style's writing system, its script (an index into AutoHinterTables.Scripts), its blue
/// stringset (an index into AutoHinterTables.BlueStringsets' pairs) and whether it is the script's default
/// coverage.
/// </summary>
internal sealed record AutoHinterStyle(
    string Name,
    WritingSystem System,
    int Script,
    int Stringset,
    bool DefaultCoverage);

/// <summary>AF_ScalerRec without the face and render mode: the scales, the deltas and the flags.</summary>
internal struct HintScaler
{
    public long XScale;
    public long YScale;
    public long XDelta;
    public long YDelta;
    public uint Flags;
}

/// <summary>
/// AF_StyleMetricsRec: what a style knows of a face, worked out once from the font's standard characters and
/// blue strings and scaled again for each size.
/// </summary>
internal abstract class StyleMetrics(FaceGlobals globals, int style)
{
    public FaceGlobals Globals { get; } = globals;

    /// <summary>An index into AutoHinterTables.Styles.</summary>
    public int Style { get; } = style;

    public AutoHinterScript Script { get; } = AutoHinterTables.Scripts[AutoHinterTables.Styles[style].Script];

    public HintScaler Scaler;

    public bool DigitsHaveSameWidth;

    /// <summary>
    /// style_metrics_init: 0 where it worked, -1 where the style has no blue zones (its glyphs have been moved to
    /// the dummy style), anything else an error.
    /// </summary>
    public abstract int Initialize();

    /// <summary>style_metrics_scale; the dummy style only keeps the scaler.</summary>
    public virtual void Scale(in HintScaler scaler) => Scaler = scaler;

    /// <summary>style_hints_init.</summary>
    public abstract void InitializeHints(GlyphHints hints);

    /// <summary>style_hints_apply: hints the outline in place; false where FreeType's returns an error.</summary>
    public abstract bool Apply(uint glyph, GlyphHints hints, GlyphOutline outline);

    /// <summary>
    /// af_adjustment_database_lookup: a binary search of a database that isn't quite sorted, so some of its
    /// characters are not found, as in FreeType.
    /// </summary>
    public static uint AdjustmentLookup(uint character)
    {
        ReadOnlySpan<uint> adjustments = AutoHinterTables.Adjustments;
        long low = 0;
        long high = (adjustments.Length / 2) - 1;
        while (high >= low)
        {
            long middle = (low + high) / 2;
            uint middleCharacter = adjustments[(int)middle * 2];
            if (middleCharacter < character)
            {
                low = middle + 1;
            }
            else if (middleCharacter > character)
            {
                // FreeType's unsigned high would wrap here and read past the table; no character it looks up
                // (each is in the table, and its first is the smallest) reaches this.
                if (middle == 0)
                {
                    return 0;
                }

                high = middle - 1;
            }
            else
            {
                return adjustments[((int)middle * 2) + 1];
            }
        }

        return 0;
    }

    /// <summary>
    /// af_shaper_get_cluster without HarfBuzz: skips spaces, reads one character and the rest of its cluster up to
    /// a space or the end, and gives the glyph of a cluster of one character (count 1), or none for a longer one
    /// (count 0). Returns where the next cluster starts.
    /// </summary>
    public static int GetCluster(
        ReadOnlySpan<byte> text,
        int position,
        IHintingFont font,
        out uint glyph,
        out int count)
    {
        while (text[position] == (byte)' ')
        {
            position++;
        }

        uint character = DecodeUtf8(text, ref position);
        uint other = 0;
        while (!(text[position] == (byte)' ' || text[position] == 0))
        {
            other = DecodeUtf8(text, ref position);
        }

        if (other != 0)
        {
            glyph = 0;
            count = 0;
        }
        else
        {
            glyph = font.GlyphOf(character);
            count = 1;
        }

        return position;
    }

    /// <summary>GET_UTF8_CHAR.</summary>
    private static uint DecodeUtf8(ReadOnlySpan<byte> text, ref int position)
    {
        uint character = text[position++];
        if (character >= 0x80)
        {
            int length;
            if (character < 0xE0)
            {
                length = 1;
                character &= 0x1F;
            }
            else if (character < 0xF0)
            {
                length = 2;
                character &= 0x0F;
            }
            else
            {
                length = 3;
                character &= 0x07;
            }

            for (; length > 0; length--)
            {
                character = (character << 6) | (uint)(text[position++] & 0x3F);
            }
        }

        return character;
    }
}

/// <summary>
/// AF_FaceGlobalsRec: which style each glyph of a face is hinted in, and each style's metrics once made.
/// </summary>
internal sealed class FaceGlobals
{
    /// <summary>AF_STYLE_MASK and AF_STYLE_UNASSIGNED.</summary>
    public const ushort StyleMask = 0x1FFF;

    /// <summary>AF_HAS_CMAP_ENTRY.</summary>
    public const ushort HasCharacterMapEntry = 0x2000;

    /// <summary>AF_NONBASE: a mark, which isn't aligned to blue zones.</summary>
    public const ushort Nonbase = 0x4000;

    /// <summary>AF_DIGIT.</summary>
    public const ushort Digit = 0x8000;

    private readonly StyleMetrics?[] _metrics = new StyleMetrics?[AutoHinterTables.Styles.Length];

    // The glyphs of the characters in the adjustment database, each to its character's adjustment, made when first
    // asked for. FreeType keeps a map to the characters for each style, all the same, and looks a glyph's character
    // up in the database twice each time it hints the glyph.
    private Dictionary<uint, uint>? _adjustments;

    // A bit for each glyph in that map, so the glyphs of no such character, nearly all, are told apart without it.
    private ulong[]? _adjusted;

    public FaceGlobals(IHintingFont font)
    {
        Font = font;
        GlyphCount = font.GlyphCount;
        GlyphStyles = new ushort[GlyphCount];
        ComputeStyleCoverage();
    }

    public IHintingFont Font { get; }

    public int GlyphCount { get; }

    /// <summary>Each glyph's style in its low 13 bits, with the flags above.</summary>
    public ushort[] GlyphStyles { get; }

    /// <summary>
    /// The adjustment database's flags for the character a glyph is drawn for (af_adjustment_database_lookup
    /// through the reverse map); 0 for a glyph of none of its characters.
    /// </summary>
    public uint AdjustmentOf(uint glyph)
    {
        if (_adjustments is null || _adjusted is null)
        {
            _adjustments = MapAdjustments();
            _adjusted = new ulong[(GlyphCount + 63) / 64];
            foreach (uint adjusted in _adjustments.Keys)
            {
                _adjusted[adjusted / 64] |= 1UL << (int)(adjusted % 64);
            }
        }

        uint word = glyph / 64;
        if (word >= (uint)_adjusted.Length || (_adjusted[word] & (1UL << (int)(glyph % 64))) == 0)
        {
            return 0;
        }

        return _adjustments.GetValueOrDefault(glyph);
    }

    // af_reverse_character_map_new, without HarfBuzz: each glyph a character of the adjustment database maps to, to
    // that character's adjustment, a later one in the database's order taking the place of an earlier.
    private Dictionary<uint, uint> MapAdjustments()
    {
        var map = new Dictionary<uint, uint>();
        if (!Font.HasUnicodeMap)
        {
            return map;
        }

        ReadOnlySpan<uint> adjustments = AutoHinterTables.Adjustments;
        for (int entry = 0; entry < adjustments.Length; entry += 2)
        {
            uint character = adjustments[entry];
            uint glyph = Font.GlyphOf(character);
            if (glyph != 0)
            {
                map[glyph] = StyleMetrics.AdjustmentLookup(character);
            }
        }

        return map;
    }

    /// <summary>af_face_globals_compute_style_coverage, without HarfBuzz.</summary>
    private void ComputeStyleCoverage()
    {
        ushort[] styles = GlyphStyles;
        Array.Fill(styles, StyleMask);
        if (Font.HasUnicodeMap)
        {
            ReadOnlySpan<uint> ranges = AutoHinterTables.ScriptRanges;
            AutoHinterStyle[] styleClasses = AutoHinterTables.Styles;
            for (int style = 0; style < styleClasses.Length; style++)
            {
                AutoHinterStyle styleClass = styleClasses[style];
                if (!styleClass.DefaultCoverage)
                {
                    continue;
                }

                AutoHinterScript script = AutoHinterTables.Scripts[styleClass.Script];
                for (int range = script.Ranges; ranges[range] != 0; range += 2)
                {
                    CoverRange(ranges[range], ranges[range + 1], (ushort)style, nonbase: false);
                }

                for (int range = script.NonbaseRanges; ranges[range] != 0; range += 2)
                {
                    CoverRange(ranges[range], ranges[range + 1], (ushort)style, nonbase: true);
                }
            }

            for (uint character = 0x30; character <= 0x39; character++)
            {
                uint glyph = Font.GlyphOf(character);
                if (glyph != 0 && glyph < (uint)GlyphCount)
                {
                    styles[glyph] |= Digit;
                }
            }
        }

        for (int glyph = 0; glyph < GlyphCount; glyph++)
        {
            if ((styles[glyph] & StyleMask) == StyleMask)
            {
                styles[glyph] = (ushort)((styles[glyph] & ~StyleMask) | AutoHinterTables.StyleHaniDflt);
            }
        }
    }

    private void CoverRange(uint first, uint last, ushort style, bool nonbase)
    {
        ushort[] styles = GlyphStyles;
        uint glyph = Font.GlyphOf(first);
        if (glyph != 0)
        {
            Cover(styles, glyph, style, nonbase);
        }

        uint character = first;
        for (; ; )
        {
            character = Font.NextCharacter(character, out glyph);
            if (glyph == 0 || character > last)
            {
                break;
            }

            Cover(styles, glyph, style, nonbase);
        }
    }

    private void Cover(ushort[] styles, uint glyph, ushort style, bool nonbase)
    {
        if (glyph >= (uint)GlyphCount)
        {
            return;
        }

        if (nonbase)
        {
            if ((styles[glyph] & StyleMask) == style)
            {
                styles[glyph] |= Nonbase;
            }
        }
        else if ((styles[glyph] & StyleMask) == StyleMask)
        {
            styles[glyph] = (ushort)(style | HasCharacterMapEntry);
        }
    }

    /// <summary>
    /// af_face_globals_get_metrics: the metrics of the glyph's style, made the first time; a style without blue
    /// zones moves its glyphs to the dummy style and that style's are made instead. Null where FreeType's gives an
    /// error.
    /// </summary>
    public StyleMetrics? GetMetrics(uint glyph)
    {
        if (glyph >= (uint)GlyphCount)
        {
            return null;
        }

        for (; ; )
        {
            int style = GlyphStyles[glyph] & StyleMask;
            StyleMetrics? existing = _metrics[style];
            if (existing is not null)
            {
                return existing;
            }

            StyleMetrics created = Create(style);
            int result = created.Initialize();
            if (result == -1)
            {
                continue;
            }

            if (result != 0)
            {
                return null;
            }

            _metrics[style] = created;
            return created;
        }
    }

    private StyleMetrics Create(int style) => AutoHinterTables.Styles[style].System switch
    {
        WritingSystem.Latin => new LatinMetrics(this, style),
        WritingSystem.Cjk => new CjkMetrics(this, style, indic: false),
        WritingSystem.Indic => new CjkMetrics(this, style, indic: true),
        _ => new DummyMetrics(this, style),
    };
}
