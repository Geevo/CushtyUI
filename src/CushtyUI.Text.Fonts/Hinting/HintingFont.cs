// Follows the parts of FreeType 2.14.3's FT_GlyphSlotRec, FT_Outline and FT_Glyph_Metrics (include/freetype/
// freetype.h and ftimage.h) the auto-hinter reads and writes (FreeType License; David Turner, Robert Wilhelm and
// Werner Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>
/// What the auto-hinter needs of a font: its size in font units, its Unicode character map and each glyph's
/// outline and metrics unscaled. The auto-hinter reads nothing else, so whatever reads the font's tables (or
/// FreeType itself, in the tests) can stand behind it.
/// </summary>
internal interface IHintingFont
{
    /// <summary>Units per em, the head table's.</summary>
    int UnitsPerEm { get; }

    /// <summary>The number of glyphs, maxp's.</summary>
    int GlyphCount { get; }

    /// <summary>Whether the font has a Unicode character map; without one nothing is given a script.</summary>
    bool HasUnicodeMap { get; }

    /// <summary>The glyph a character maps to in the Unicode map, 0 for none (FT_Get_Char_Index).</summary>
    uint GlyphOf(uint character);

    /// <summary>
    /// The first character after <paramref name="character"/> that maps to a glyph, and the glyph; 0 for both at
    /// the end of the map (FT_Get_Next_Char).
    /// </summary>
    uint NextCharacter(uint character, out uint glyph);

    /// <summary>
    /// Loads glyph <paramref name="glyph"/>'s outline and metrics in font units into <paramref name="into"/>, as
    /// FT_Load_Glyph with FT_LOAD_NO_SCALE gives them; false where the glyph can't be loaded.
    /// </summary>
    bool LoadUnscaled(uint glyph, GlyphOutline into);

    /// <summary>
    /// The glyph's horizontal advance in font units, as FT_Get_Advance with FT_LOAD_NO_SCALE gives it; false where
    /// it can't be had.
    /// </summary>
    bool TryGetAdvance(uint glyph, out long advance);
}

/// <summary>FT_Glyph_Metrics: in font units for an unscaled glyph, in 26.6 pixels for a hinted one.</summary>
internal struct GlyphMetrics
{
    public long Width;
    public long Height;
    public long HoriBearingX;
    public long HoriBearingY;
    public long HoriAdvance;
    public long VertBearingX;
    public long VertBearingY;
    public long VertAdvance;
}

/// <summary>
/// An outline and its glyph's metrics: FT_Outline's points, tags and contour ends with the slot's metrics,
/// deltas and advances. Its arrays grow and are kept, so loading into one again allocates nothing.
/// </summary>
internal sealed class GlyphOutline
{
    /// <summary>FT_CURVE_TAG_ON, a point on the curve.</summary>
    public const byte TagOn = 1;

    /// <summary>FT_CURVE_TAG_CONIC, a quadratic control point (tag 0).</summary>
    public const byte TagConic = 0;

    /// <summary>FT_CURVE_TAG_CUBIC, a cubic control point.</summary>
    public const byte TagCubic = 2;

    public long[] X = new long[64];
    public long[] Y = new long[64];
    public byte[] Tags = new byte[64];
    public int[] ContourEnds = new int[8];

    public int PointCount;
    public int ContourCount;

    /// <summary>The slot's metrics.</summary>
    public GlyphMetrics Metrics;

    /// <summary>FT_GlyphSlotRec.linearHoriAdvance: font units for an unscaled glyph, 16.16 pixels hinted.</summary>
    public long LinearHoriAdvance;

    /// <summary>FT_GlyphSlotRec.linearVertAdvance, likewise.</summary>
    public long LinearVertAdvance;

    /// <summary>FT_GlyphSlotRec.advance, after the transform.</summary>
    public long AdvanceX;

    /// <summary>FT_GlyphSlotRec.advance.y.</summary>
    public long AdvanceY;

    /// <summary>FT_GlyphSlotRec.lsb_delta: how far hinting moved the left side bearing, 26.6.</summary>
    public long LsbDelta;

    /// <summary>FT_GlyphSlotRec.rsb_delta.</summary>
    public long RsbDelta;

    /// <summary>Sets the counts, growing the arrays to hold them.</summary>
    public void Resize(int points, int contours)
    {
        if (X.Length < points)
        {
            int size = Math.Max(points, X.Length * 2);
            Array.Resize(ref X, size);
            Array.Resize(ref Y, size);
            Array.Resize(ref Tags, size);
        }

        if (ContourEnds.Length < contours)
        {
            Array.Resize(ref ContourEnds, Math.Max(contours, ContourEnds.Length * 2));
        }

        PointCount = points;
        ContourCount = contours;
    }

    /// <summary>Makes this a copy of <paramref name="source"/>.</summary>
    public void CopyFrom(GlyphOutline source)
    {
        Resize(source.PointCount, source.ContourCount);
        source.X.AsSpan(0, source.PointCount).CopyTo(X);
        source.Y.AsSpan(0, source.PointCount).CopyTo(Y);
        source.Tags.AsSpan(0, source.PointCount).CopyTo(Tags);
        source.ContourEnds.AsSpan(0, source.ContourCount).CopyTo(ContourEnds);
        Metrics = source.Metrics;
        LinearHoriAdvance = source.LinearHoriAdvance;
        LinearVertAdvance = source.LinearVertAdvance;
        AdvanceX = source.AdvanceX;
        AdvanceY = source.AdvanceY;
        LsbDelta = source.LsbDelta;
        RsbDelta = source.RsbDelta;
    }

    /// <summary>FT_Outline_Check: every contour ends after the one before it and the last at the last point.</summary>
    public bool IsValid()
    {
        if (PointCount == 0 && ContourCount == 0)
        {
            return true;
        }

        if (PointCount == 0 || ContourCount == 0)
        {
            return false;
        }

        int previousEnd = -1;
        for (int contour = 0; contour < ContourCount; contour++)
        {
            int end = ContourEnds[contour];
            if (end <= previousEnd || end >= PointCount)
            {
                return false;
            }

            previousEnd = end;
        }

        return previousEnd == PointCount - 1;
    }

    /// <summary>FT_Outline_Translate.</summary>
    public void Translate(long deltaX, long deltaY)
    {
        Span<long> xs = X.AsSpan(0, PointCount);
        Span<long> ys = Y.AsSpan(0, PointCount);
        for (int point = 0; point < xs.Length; point++)
        {
            xs[point] = unchecked(xs[point] + deltaX);
        }

        for (int point = 0; point < ys.Length; point++)
        {
            ys[point] = unchecked(ys[point] + deltaY);
        }
    }

    /// <summary>FT_Outline_Transform: each point by the 16.16 matrix (xx xy / yx yy).</summary>
    public void Transform(long xx, long xy, long yx, long yy)
    {
        Span<long> xs = X.AsSpan(0, PointCount);
        Span<long> ys = Y.AsSpan(0, xs.Length);
        for (int point = 0; point < xs.Length; point++)
        {
            long x = xs[point];
            long y = ys[point];
            xs[point] = unchecked(FixedMath.MulFix(x, xx) + FixedMath.MulFix(y, xy));
            ys[point] = unchecked(FixedMath.MulFix(x, yx) + FixedMath.MulFix(y, yy));
        }
    }

    /// <summary>FT_Outline_Get_CBox: the box round every point, control points too; all 0 for no points.</summary>
    public void GetControlBox(out long xMin, out long yMin, out long xMax, out long yMax)
    {
        CoordinateRange.Of(X.AsSpan(0, PointCount), out xMin, out xMax);
        CoordinateRange.Of(Y.AsSpan(0, PointCount), out yMin, out yMax);
    }
}
