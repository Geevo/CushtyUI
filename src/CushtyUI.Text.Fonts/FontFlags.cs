namespace CushtyUI.Text.Fonts;

/// <summary>
/// What a face has, numbered as FreeType's FT_FACE_FLAG_ bits are so the two can be compared. FreeType's
/// HINTER and TRICKY bits are not here: the port doesn't hint a font with its bytecode.
/// </summary>
[Flags]
public enum FontFaceFlags
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Outlines that scale (FT_FACE_FLAG_SCALABLE).</summary>
    Scalable = 1 << 0,

    /// <summary>Bitmap strikes (FT_FACE_FLAG_FIXED_SIZES).</summary>
    FixedSizes = 1 << 1,

    /// <summary>Every glyph the same width, by the post table (FT_FACE_FLAG_FIXED_WIDTH).</summary>
    FixedWidth = 1 << 2,

    /// <summary>An sfnt file: TrueType or OpenType (FT_FACE_FLAG_SFNT).</summary>
    Sfnt = 1 << 3,

    /// <summary>Horizontal metrics (FT_FACE_FLAG_HORIZONTAL).</summary>
    Horizontal = 1 << 4,

    /// <summary>Vertical metrics, vhea and vmtx (FT_FACE_FLAG_VERTICAL).</summary>
    Vertical = 1 << 5,

    /// <summary>A kern table with a horizontal format 0 subtable (FT_FACE_FLAG_KERNING).</summary>
    Kerning = 1 << 6,

    /// <summary>A variable font's fvar table (FT_FACE_FLAG_MULTIPLE_MASTERS).</summary>
    MultipleMasters = 1 << 8,

    /// <summary>Glyph names in the post table (FT_FACE_FLAG_GLYPH_NAMES).</summary>
    GlyphNames = 1 << 9,

    /// <summary>Colour glyphs: CBDT, sbix, COLR or SVG (FT_FACE_FLAG_COLOR).</summary>
    Color = 1 << 14,

    /// <summary>
    /// Design coordinates set away from the defaults, so glyphs load varied (FT_FACE_FLAG_VARIATION).
    /// </summary>
    Variation = 1 << 15,

    /// <summary>An SVG table (FT_FACE_FLAG_SVG).</summary>
    Svg = 1 << 16,

    /// <summary>Outlines and sbix bitmaps, the bitmaps shown (FT_FACE_FLAG_SBIX).</summary>
    Sbix = 1 << 17,

    /// <summary>sbix bitmaps drawn over the outlines (FT_FACE_FLAG_SBIX_OVERLAY).</summary>
    SbixOverlay = 1 << 18,
}

/// <summary>A face's style, numbered as FreeType's FT_STYLE_FLAG_ bits are.</summary>
[Flags]
public enum FontStyleFlags
{
    /// <summary>Upright and regular.</summary>
    None = 0,

    /// <summary>Italic or oblique.</summary>
    Italic = 1 << 0,

    /// <summary>Bold.</summary>
    Bold = 1 << 1,
}

/// <summary>How a face's glyphs are drawn.</summary>
public enum FontOutlineFormat
{
    /// <summary>TrueType quadratic outlines in glyf, which the port reads.</summary>
    TrueType,

    /// <summary>CFF cubic outlines (an OTTO file), which the port doesn't read yet.</summary>
    Cff,
}
