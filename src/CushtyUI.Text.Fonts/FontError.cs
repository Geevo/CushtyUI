namespace CushtyUI.Text.Fonts;

/// <summary>
/// Why a font or a glyph wasn't read. A damaged file gives one of these rather than an exception; each is named
/// after the FreeType error it stands for, since the port refuses what FreeType refuses.
/// </summary>
public enum FontError
{
    /// <summary>Read.</summary>
    None,

    /// <summary>Not a font file this reads (FreeType's Unknown_File_Format).</summary>
    UnknownFileFormat,

    /// <summary>A font file whose structure is broken (Invalid_File_Format).</summary>
    InvalidFileFormat,

    /// <summary>A face or glyph asked for that the file doesn't have (Invalid_Argument).</summary>
    InvalidArgument,

    /// <summary>A table that is there but can't be read (Invalid_Table).</summary>
    InvalidTable,

    /// <summary>A table the font can't do without is missing or too short (Table_Missing and its kind).</summary>
    MissingTable,

    /// <summary>A file that ends inside a structure it needs whole (FreeType's stream errors).</summary>
    Truncated,

    /// <summary>More of something than FreeType allows, such as an outline of more than 65,535 points.</summary>
    ArrayTooLarge,

    /// <summary>A glyph index at or past the glyph count (Invalid_Glyph_Index).</summary>
    InvalidGlyphIndex,

    /// <summary>A simple glyph whose data runs out or contradicts itself (Invalid_Outline).</summary>
    InvalidOutline,

    /// <summary>A composite glyph that refers to itself, nests too deep or is malformed (Invalid_Composite).</summary>
    InvalidComposite,

    /// <summary>A glyph whose instructions run past its data (Too_Many_Hints).</summary>
    TooManyHints,

    /// <summary>
    /// A composite glyph that loads more components than the port allows; FreeType has no such limit.
    /// </summary>
    TooManyComponents,

    /// <summary>Something the port doesn't read, such as a WOFF file or a TrueType glyph hinted.</summary>
    NotSupported,

    /// <summary>A size a glyph can't be scaled to, none or a negative one (Invalid_Size_Handle).</summary>
    InvalidSizeHandle,

    /// <summary>A CFF glyph too big for the engine's numbers even unhinted (Glyph_Too_Big).</summary>
    GlyphTooBig,

    /// <summary>A bitmap strike has no bitmap for the glyph requested (Missing_Bitmap).</summary>
    MissingBitmap,
}
