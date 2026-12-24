namespace CushtyUI.Text.Fonts;

/// <summary>How a TrueType glyph is fitted to the pixel grid before it is rendered.</summary>
public enum GlyphHinting
{
    /// <summary>
    /// The auto-hinter in light mode: heights and stems fitted along y from the outline alone, x left as drawn.
    /// </summary>
    Light,

    /// <summary>
    /// The font's own instructions where it has them and the size is a whole number of pixels, run as a grayscale
    /// renderer runs them: mostly along y, x moves kept out. Elsewhere, and for a glyph they fail on, light.
    /// </summary>
    Instructions,
}
