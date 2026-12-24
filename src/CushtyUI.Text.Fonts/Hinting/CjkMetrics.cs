// Follows FreeType 2.14.3's src/autofit/afcjk.c and afcjk.h, the global metrics: standard widths, blue zones,
// digits and their scaling, and src/autofit/afindic.c, which uses them without blue zones (FreeType License; David
// Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>AF_CJKBlueRec: a blue zone, its reference (fill) and overshoot (flat) positions.</summary>
internal struct CjkBlue
{
    /// <summary>AF_CJK_BLUE_ACTIVE: the zone is no more than 3/4 pixel tall at this size.</summary>
    public const uint Active = 1 << 0;

    /// <summary>AF_CJK_BLUE_TOP: a top zone, or a right one for a horizontal zone.</summary>
    public const uint Top = 1 << 1;

    public HintWidth Reference;
    public HintWidth Overshoot;
    public uint Flags;
}

/// <summary>AF_CJKAxisRec: one dimension's standard widths and blue zones, CJK having both in both.</summary>
internal sealed class CjkAxis
{
    /// <summary>AF_CJK_MAX_WIDTHS.</summary>
    public const int MaxWidths = 16;

    /// <summary>AF_BLUE_STRINGSET_MAX_LEN.</summary>
    public const int MaxBlues = 8;

    public long Scale;
    public long Delta;
    public int WidthCount;
    public readonly HintWidth[] Widths = new HintWidth[MaxWidths];
    public long EdgeDistanceThreshold;
    public long StandardWidth;
    public bool ExtraLight;
    public int BlueCount;
    public readonly CjkBlue[] Blues = new CjkBlue[MaxBlues];
    public long OriginalScale;
    public long OriginalDelta;
}

/// <summary>
/// AF_CJKMetricsRec: the CJK writing system's knowledge of a face in one style, which the Indic writing system
/// shares, working out its widths and digits but no blue zones.
/// </summary>
internal sealed partial class CjkMetrics(FaceGlobals globals, int style, bool indic) : StyleMetrics(globals, style)
{
    /// <summary>AF_BLUE_STRING_MAX_LEN, the most characters a blue string has.</summary>
    private const int MaxBlueStringLength = 51;

    // The blue stringset properties (AF_BLUE_PROPERTY_CJK_*); a horizontal zone's top is its right.
    private const int PropertyTop = 1 << 0;
    private const int PropertyHorizontal = 1 << 1;

    public bool IsIndic { get; } = indic;

    public int UnitsPerEm;

    public readonly CjkAxis[] Axis = [new CjkAxis(), new CjkAxis()];

    /// <summary>AF_LATIN_CONSTANT, which the CJK code uses too: a value meant for a 2048 unit em.</summary>
    public long Constant(long value) => value * UnitsPerEm / 2048;

    /// <summary>
    /// af_cjk_metrics_init, or af_indic_metrics_init, which skips the blue zones. Never -1: a CJK style without
    /// blue zones keeps its glyphs.
    /// </summary>
    public override int Initialize()
    {
        UnitsPerEm = Globals.Font.UnitsPerEm;
        if (Globals.Font.HasUnicodeMap)
        {
            InitializeWidths();
            if (!IsIndic)
            {
                InitializeBlues();
            }

            DigitsHaveSameWidth = LatinMetrics.CheckDigits(this);
        }

        return 0;
    }

    /// <summary>
    /// af_cjk_metrics_init_widths: the stem widths of the script's first standard character the font has, in font
    /// units, found by the Latin segment code.
    /// </summary>
    private void InitializeWidths()
    {
        Axis[GlyphHints.Horizontal].WidthCount = 0;
        Axis[GlyphHints.Vertical].WidthCount = 0;
        IHintingFont font = Globals.Font;
        uint glyph = LatinMetrics.FirstStandardGlyph(Script.StandardCharacters, font);
        var outline = new GlyphOutline();
        if (glyph != 0 && font.LoadUnscaled(glyph, outline) && outline.PointCount > 0)
        {
            // FreeType's dummy metrics: zero but for the em, so the hints neither scale nor know of widths.
            var dummy = new CjkMetrics(Globals, Style, IsIndic) { UnitsPerEm = UnitsPerEm };
            var hints = new GlyphHints();
            hints.Rescale(dummy);
            hints.Reload(outline);
            for (int dimension = 0; dimension < 2; dimension++)
            {
                CjkAxis axis = Axis[dimension];
                AxisHints axisHints = hints.Axis[dimension];
                LatinMetrics.ComputeSegments(hints, dimension, UnitsPerEm);
                LatinMetrics.LinkSegments(hints, dimension, 0, null, UnitsPerEm);
                int widthCount = 0;
                HintSegment[] segments = axisHints.Segments;
                for (int segment = 0; segment < axisHints.SegmentCount; segment++)
                {
                    int link = segments[segment].Link;
                    if (link >= 0 && segments[link].Link == segment && link > segment)
                    {
                        long distance = FixedMath.Abs(segments[segment].Pos - segments[link].Pos);
                        if (widthCount < CjkAxis.MaxWidths)
                        {
                            axis.Widths[widthCount++].Org = distance;
                        }
                    }
                }

                axis.WidthCount = GlyphHints.SortAndQuantizeWidths(axis.Widths, widthCount, UnitsPerEm / 100);
            }
        }

        for (int dimension = 0; dimension < 2; dimension++)
        {
            CjkAxis axis = Axis[dimension];
            long standardWidth = axis.WidthCount > 0 ? axis.Widths[0].Org : Constant(50);
            axis.EdgeDistanceThreshold = standardWidth / 5;
            axis.StandardWidth = standardWidth;
            axis.ExtraLight = false;
        }
    }

    /// <summary>
    /// af_cjk_metrics_init_blues: each blue zone's reference and overshoot positions, the medians of the extremes
    /// of its fill characters and of its flat characters (those after a '|').
    /// </summary>
    private void InitializeBlues()
    {
        Span<long> fills = stackalloc long[MaxBlueStringLength];
        Span<long> flats = stackalloc long[MaxBlueStringLength];
        IHintingFont font = Globals.Font;
        var outline = new GlyphOutline();
        ReadOnlySpan<int> stringsets = AutoHinterTables.BlueStringsets;
        ReadOnlySpan<byte> text = AutoHinterTables.BlueStrings;
        for (int set = AutoHinterTables.Styles[Style].Stringset * 2;
            stringsets[set] != AutoHinterTables.BlueStringEnd;
            set += 2)
        {
            int properties = stringsets[set + 1];
            bool horizontal = (properties & PropertyHorizontal) != 0;
            bool topOrRight = (properties & PropertyTop) != 0;
            CjkAxis axis = Axis[horizontal ? GlyphHints.Horizontal : GlyphHints.Vertical];
            int fillCount = 0;
            int flatCount = 0;
            bool fill = true;
            int position = stringsets[set];
            while (text[position] != 0)
            {
                while (text[position] == (byte)' ')
                {
                    position++;
                }

                if (text[position] == (byte)'|')
                {
                    fill = false;
                    position++;
                    continue;
                }

                position = GetCluster(text, position, font, out uint glyph, out int count);
                if (count > 1 || glyph == 0)
                {
                    continue;
                }

                if (!font.LoadUnscaled(glyph, outline) || outline.PointCount <= 2)
                {
                    continue;
                }

                long best = Extreme(outline, horizontal, topOrRight);
                if (fill)
                {
                    fills[fillCount++] = best;
                }
                else
                {
                    flats[flatCount++] = best;
                }
            }

            if (flatCount == 0 && fillCount == 0)
            {
                continue;
            }

            GlyphHints.SortPositions(fills[..fillCount]);
            GlyphHints.SortPositions(flats[..flatCount]);
            ref CjkBlue blue = ref axis.Blues[axis.BlueCount];
            axis.BlueCount++;
            if (flatCount == 0)
            {
                blue.Reference.Org = fills[fillCount / 2];
                blue.Overshoot.Org = blue.Reference.Org;
            }
            else if (fillCount == 0)
            {
                blue.Reference.Org = flats[flatCount / 2];
                blue.Overshoot.Org = blue.Reference.Org;
            }
            else
            {
                blue.Reference.Org = fills[fillCount / 2];
                blue.Overshoot.Org = flats[flatCount / 2];
            }

            // The reference is at or past the overshoot for a top or right zone, at or before it otherwise; where
            // it isn't, both are put halfway.
            long reference = blue.Reference.Org;
            long overshoot = blue.Overshoot.Org;
            if (overshoot != reference && topOrRight ^ (overshoot < reference))
            {
                blue.Reference.Org = (overshoot + reference) / 2;
                blue.Overshoot.Org = blue.Reference.Org;
            }

            blue.Flags = topOrRight ? CjkBlue.Top : 0;
        }
    }

    /// <summary>
    /// The outline's rightmost or leftmost x, or topmost or bottommost y, over its contours of more than one point;
    /// 0 where it has none.
    /// </summary>
    private static long Extreme(GlyphOutline outline, bool horizontal, bool topOrRight)
    {
        long[] coordinates = horizontal ? outline.X : outline.Y;
        bool found = false;
        long best = 0;
        int last = -1;
        for (int contour = 0; contour < outline.ContourCount; contour++)
        {
            int first = last + 1;
            last = outline.ContourEnds[contour];

            // A single-point contour is never drawn, and may be a mark attachment far from the outline.
            if (last <= first)
            {
                continue;
            }

            for (int point = first; point <= last; point++)
            {
                long coordinate = coordinates[point];
                bool better = topOrRight ? coordinate > best : coordinate < best;
                if (!found || better)
                {
                    found = true;
                    best = coordinate;
                }
            }
        }

        return best;
    }

    /// <summary>af_cjk_metrics_scale: the whole scaler kept, both dimensions scaled.</summary>
    public override void Scale(in HintScaler scaler)
    {
        Scaler = scaler;
        ScaleDimension(scaler.XScale, scaler.XDelta, GlyphHints.Horizontal);
        ScaleDimension(scaler.YScale, scaler.YDelta, GlyphHints.Vertical);
    }

    /// <summary>af_cjk_metrics_scale_dim: the blue zones scaled and, where small enough, fitted.</summary>
    private void ScaleDimension(long scale, long delta, int dimension)
    {
        CjkAxis axis = Axis[dimension];
        if (axis.OriginalScale == scale && axis.OriginalDelta == delta)
        {
            return;
        }

        axis.OriginalScale = scale;
        axis.OriginalDelta = delta;
        axis.Scale = scale;
        axis.Delta = delta;
        for (int index = 0; index < axis.BlueCount; index++)
        {
            ref CjkBlue blue = ref axis.Blues[index];
            blue.Reference.Cur = FixedMath.MulFix(blue.Reference.Org, scale) + delta;
            blue.Reference.Fit = blue.Reference.Cur;
            blue.Overshoot.Cur = FixedMath.MulFix(blue.Overshoot.Org, scale) + delta;
            blue.Overshoot.Fit = blue.Overshoot.Cur;
            blue.Flags &= ~CjkBlue.Active;

            // A zone is active only where it is under 3/4 pixel tall.
            long height = FixedMath.MulFix(blue.Reference.Org - blue.Overshoot.Org, scale);
            if (height > 48 || height < -48)
            {
                continue;
            }

            blue.Reference.Fit = FixedMath.PixRound(blue.Reference.Cur);
            long unscaledOvershoot = FixedMath.DivFix(blue.Reference.Fit, scale) - blue.Overshoot.Org;
            long overshoot = FixedMath.MulFix(FixedMath.Abs(unscaledOvershoot), scale);
            // FreeType's rounding of an overshoot between a half and a whole pixel to a half is left out (#if 0).
            overshoot = overshoot < 32 ? 0 : FixedMath.PixRound(overshoot);

            if (unscaledOvershoot < 0)
            {
                overshoot = -overshoot;
            }

            blue.Overshoot.Fit = blue.Reference.Fit - overshoot;
            blue.Flags |= CjkBlue.Active;
        }
    }

    /// <summary>The blue zone width an edge's BlueEdge names: blue * 2, plus 1 for the overshoot.</summary>
    private ref HintWidth BlueWidth(int dimension, int blueEdge)
    {
        ref CjkBlue blue = ref Axis[dimension].Blues[blueEdge >> 1];
        return ref (blueEdge & 1) == 0 ? ref blue.Reference : ref blue.Overshoot;
    }
}
