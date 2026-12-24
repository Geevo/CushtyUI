// The folder groups the rasteriser; the namespace is the project's, as the other font code will share it.
#pragma warning disable IDE0130

namespace CushtyUI.Text.Fonts;

/// <summary>A point of an outline in 26.6 fixed point: 64 units to a pixel, y up.</summary>
public readonly record struct OutlinePoint(int X, int Y);

/// <summary>What a point is: FreeType's <c>FT_CURVE_TAG_*</c>, the low two bits of a tag byte.</summary>
public static class OutlineTag
{
    /// <summary>A control point of a quadratic curve.</summary>
    public const byte Conic = 0;

    /// <summary>A point the outline passes through.</summary>
    public const byte OnCurve = 1;

    /// <summary>A control point of a cubic curve, which come in pairs.</summary>
    public const byte Cubic = 2;
}

/// <summary>Why an outline was not rendered: the cases FreeType's smooth renderer turns it down in.</summary>
public enum RasterError
{
    /// <summary>Rendered.</summary>
    None = 0,

    /// <summary>The contours or the tags don't make an outline.</summary>
    InvalidOutline,

    /// <summary>The target doesn't fit what was asked of it.</summary>
    InvalidArgument,

    /// <summary>Too large to render, or too many cells in a column for the pool even in bands of one column.</summary>
    RasterOverflow,
}

/// <summary>
/// An outline as FreeType has it after scaling: the points, a tag for each, and where each contour ends (the index
/// of its last point), the last contour ending at the last point. The spans are read, never kept.
/// </summary>
/// <param name="points">The points of all the contours, in 26.6.</param>
/// <param name="tags">One tag for each point; only the low two bits count (<see cref="OutlineTag"/>).</param>
/// <param name="contourEnds">The index of the last point of each contour, increasing.</param>
/// <param name="evenOddFill">Fill by the even-odd rule, not the non-zero one (<c>FT_OUTLINE_EVEN_ODD_FILL</c>).</param>
/// <param name="overlap">
/// The contours overlap (<c>FT_OUTLINE_OVERLAP</c>, which a TrueType glyph's flags set): rendered at four times the
/// size each way and averaged, as FreeType does, so the overlap doesn't fill twice.
/// </param>
public readonly ref struct OutlineSpans(
    ReadOnlySpan<OutlinePoint> points,
    ReadOnlySpan<byte> tags,
    ReadOnlySpan<int> contourEnds,
    bool evenOddFill = false,
    bool overlap = false)
{
    public ReadOnlySpan<OutlinePoint> Points { get; } = points;

    public ReadOnlySpan<byte> Tags { get; } = tags;

    public ReadOnlySpan<int> ContourEnds { get; } = contourEnds;

    public bool EvenOddFill { get; } = evenOddFill;

    public bool Overlap { get; } = overlap;
}

/// <summary>A rendered glyph: 8-bit coverage, the top row first, a row <see cref="Width"/> bytes.</summary>
/// <param name="left">The x of the bitmap's left edge, in pixels from the origin (<c>bitmap_left</c>).</param>
/// <param name="top">The y of its top edge, in pixels above the baseline (<c>bitmap_top</c>).</param>
/// <param name="width">Pixels across.</param>
/// <param name="rows">Pixels down.</param>
/// <param name="pixels">The coverage, valid until the rasteriser renders again.</param>
public readonly ref struct GlyphBitmap(int left, int top, int width, int rows, ReadOnlySpan<byte> pixels)
{
    public int Left { get; } = left;

    public int Top { get; } = top;

    public int Width { get; } = width;

    public int Rows { get; } = rows;

    public ReadOnlySpan<byte> Pixels { get; } = pixels;
}
