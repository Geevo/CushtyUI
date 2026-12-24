// Follows FreeType 2.14.3's src/autofit/aflatin.c and aflatin.h, the global metrics: standard widths, blue zones,
// digits and their scaling (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>AF_LatinBlueRec: a blue zone, its reference and overshoot positions.</summary>
internal struct LatinBlue
{
    /// <summary>AF_LATIN_BLUE_ACTIVE: the zone is under 3/4 pixel tall at this size.</summary>
    public const uint Active = 1 << 0;
    public const uint Top = 1 << 1;
    public const uint SubTop = 1 << 2;
    public const uint Neutral = 1 << 3;

    /// <summary>AF_LATIN_BLUE_ADJUSTMENT: the x-height zone, which the vertical scale is adjusted for.</summary>
    public const uint Adjustment = 1 << 4;
    public const uint Bottom = 1 << 5;
    public const uint BottomSmall = 1 << 6;

    public HintWidth Reference;
    public HintWidth Overshoot;
    public long Ascender;
    public long Descender;
    public uint Flags;
}

/// <summary>AF_LatinAxisRec: one dimension's standard widths and, vertically, its blue zones.</summary>
internal sealed class LatinAxis
{
    /// <summary>AF_LATIN_MAX_WIDTHS.</summary>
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
    public readonly LatinBlue[] Blues = new LatinBlue[MaxBlues];
    public long OriginalScale;
    public long OriginalDelta;

    /// <summary>
    /// A bit for each blue zone an edge going the major direction may snap to once scaled: active and a bottom
    /// zone or neutral. Set where the blues are scaled.
    /// </summary>
    public uint MajorEdgeBlues;

    /// <summary>The same for an edge going the other way: active and a top or neutral zone.</summary>
    public uint MinorEdgeBlues;
}

/// <summary>AF_LatinMetricsRec: the Latin writing system's knowledge of a face in one style.</summary>
internal sealed partial class LatinMetrics(FaceGlobals globals, int style) : StyleMetrics(globals, style)
{
    /// <summary>AF_BLUE_STRING_MAX_LEN, the most characters a blue string has.</summary>
    private const int MaxBlueStringLength = 51;

    // The blue stringset properties (AF_BLUE_PROPERTY_LATIN_*).
    private const int PropertyTop = 1 << 0;
    private const int PropertySubTop = 1 << 1;
    private const int PropertyNeutral = 1 << 2;
    private const int PropertyXHeight = 1 << 3;
    private const int PropertyLong = 1 << 4;
    private const int PropertyCapitalBottom = 1 << 5;
    private const int PropertySmallBottom = 1 << 6;

    public int UnitsPerEm;

    public readonly LatinAxis[] Axis = [new LatinAxis(), new LatinAxis()];

    /// <summary>AF_LATIN_CONSTANT: a value meant for a 2048 unit em, for this face's em.</summary>
    public long Constant(long value) => value * UnitsPerEm / 2048;

    /// <summary>af_latin_metrics_init.</summary>
    public override int Initialize()
    {
        UnitsPerEm = Globals.Font.UnitsPerEm;
        if (Globals.Font.HasUnicodeMap)
        {
            InitializeWidths();
            if (!InitializeBlues())
            {
                return -1;
            }

            DigitsHaveSameWidth = CheckDigits(this);
        }

        return 0;
    }

    /// <summary>
    /// af_latin_metrics_init_widths: the stem widths of the script's first standard character the font has, in
    /// font units.
    /// </summary>
    private void InitializeWidths()
    {
        Axis[GlyphHints.Horizontal].WidthCount = 0;
        Axis[GlyphHints.Vertical].WidthCount = 0;
        IHintingFont font = Globals.Font;
        uint glyph = FirstStandardGlyph(Script.StandardCharacters, font);
        var outline = new GlyphOutline();
        if (glyph != 0 && font.LoadUnscaled(glyph, outline) && outline.PointCount > 0)
        {
            // FreeType's dummy metrics: zero but for the em, so the hints neither scale nor know of widths.
            var dummy = new LatinMetrics(Globals, Style) { UnitsPerEm = UnitsPerEm };
            var hints = new GlyphHints();
            hints.Rescale(dummy);
            hints.Reload(outline);
            for (int dimension = 0; dimension < 2; dimension++)
            {
                LatinAxis axis = Axis[dimension];
                AxisHints axisHints = hints.Axis[dimension];
                ComputeSegments(hints, dimension, UnitsPerEm);
                LinkSegments(hints, dimension, 0, null, UnitsPerEm);
                int widthCount = 0;
                HintSegment[] segments = axisHints.Segments;
                for (int segment = 0; segment < axisHints.SegmentCount; segment++)
                {
                    int link = segments[segment].Link;
                    if (link >= 0 && segments[link].Link == segment && link > segment)
                    {
                        long distance = FixedMath.Abs(segments[segment].Pos - segments[link].Pos);
                        if (widthCount < LatinAxis.MaxWidths)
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
            LatinAxis axis = Axis[dimension];
            long standardWidth = axis.WidthCount > 0 ? axis.Widths[0].Org : Constant(50);
            axis.EdgeDistanceThreshold = standardWidth / 5;
            axis.StandardWidth = standardWidth;
            axis.ExtraLight = false;
        }
    }

    /// <summary>The glyph of the first standard character that is one glyph and in the font; 0 for none.</summary>
    internal static uint FirstStandardGlyph(int offset, IHintingFont font)
    {
        ReadOnlySpan<byte> text = AutoHinterTables.StandardCharacters;
        int position = offset;
        while (text[position] != 0)
        {
            while (text[position] == (byte)' ')
            {
                position++;
            }

            position = GetCluster(text, position, font, out uint glyph, out int count);
            if (count > 1)
            {
                continue;
            }

            if (glyph != 0)
            {
                return glyph;
            }
        }

        return 0;
    }

    /// <summary>
    /// af_latin_metrics_init_blues: each blue zone's reference (flat) and overshoot (round) positions, from the
    /// extremes of its characters' outlines. False where the style has no blue zones, its glyphs then given to the
    /// dummy style.
    /// </summary>
    private bool InitializeBlues()
    {
        Span<long> flats = stackalloc long[MaxBlueStringLength];
        Span<long> rounds = stackalloc long[MaxBlueStringLength];
        LatinAxis axis = Axis[GlyphHints.Vertical];
        IHintingFont font = Globals.Font;
        long flatThreshold = UnitsPerEm / 14;
        var outline = new GlyphOutline();
        ReadOnlySpan<int> stringsets = AutoHinterTables.BlueStringsets;
        ReadOnlySpan<byte> text = AutoHinterTables.BlueStrings;
        for (int set = AutoHinterTables.Styles[Style].Stringset * 2;
            stringsets[set] != AutoHinterTables.BlueStringEnd;
            set += 2)
        {
            int properties = stringsets[set + 1];
            bool isTop = (properties & PropertyTop) != 0;
            bool isTopOrSubTop = (properties & (PropertyTop | PropertySubTop)) != 0;
            int flatCount = 0;
            int roundCount = 0;
            long ascender = 0;
            long descender = 0;
            int position = stringsets[set];
            while (text[position] != 0)
            {
                while (text[position] == (byte)' ')
                {
                    position++;
                }

                position = GetCluster(text, position, font, out uint glyph, out int count);
                if (count == 0)
                {
                    continue;
                }

                long bestYExtremum = isTop ? long.MinValue : long.MaxValue;
                bool bestRound = false;
                for (int element = 0; element < count; element++)
                {
                    if (glyph == 0)
                    {
                        continue;
                    }

                    if (!font.LoadUnscaled(glyph, outline) || outline.PointCount <= 2)
                    {
                        continue;
                    }

                    if (!MeasureBlueCharacter(
                        outline,
                        properties,
                        flatThreshold,
                        ref ascender,
                        ref descender,
                        out long bestY,
                        out bool round))
                    {
                        continue;
                    }

                    if (isTop)
                    {
                        if (bestY > bestYExtremum)
                        {
                            bestYExtremum = bestY;
                            bestRound = round;
                        }
                    }
                    else if (bestY < bestYExtremum)
                    {
                        bestYExtremum = bestY;
                        bestRound = round;
                    }
                }

                if (!(bestYExtremum == long.MinValue || bestYExtremum == long.MaxValue))
                {
                    if (bestRound)
                    {
                        rounds[roundCount++] = bestYExtremum;
                    }
                    else
                    {
                        flats[flatCount++] = bestYExtremum;
                    }
                }
            }

            if (flatCount == 0 && roundCount == 0)
            {
                continue;
            }

            GlyphHints.SortPositions(rounds[..roundCount]);
            GlyphHints.SortPositions(flats[..flatCount]);
            ref LatinBlue blue = ref axis.Blues[axis.BlueCount];
            axis.BlueCount++;
            if (flatCount == 0)
            {
                blue.Reference.Org = rounds[roundCount / 2];
                blue.Overshoot.Org = blue.Reference.Org;
            }
            else if (roundCount == 0)
            {
                blue.Reference.Org = flats[flatCount / 2];
                blue.Overshoot.Org = blue.Reference.Org;
            }
            else
            {
                blue.Reference.Org = flats[flatCount / 2];
                blue.Overshoot.Org = rounds[roundCount / 2];
            }

            if (blue.Overshoot.Org != blue.Reference.Org)
            {
                long reference = blue.Reference.Org;
                long overshoot = blue.Overshoot.Org;
                bool overReference = overshoot > reference;
                if (isTopOrSubTop ^ overReference)
                {
                    blue.Reference.Org = (overshoot + reference) / 2;
                    blue.Overshoot.Org = blue.Reference.Org;
                }
            }

            blue.Ascender = ascender;
            blue.Descender = descender;
            blue.Flags = BlueFlagsOf(properties);
        }

        if (axis.BlueCount == 0)
        {
            ushort[] styles = Globals.GlyphStyles;
            for (int glyph = 0; glyph < Globals.GlyphCount; glyph++)
            {
                if ((styles[glyph] & FaceGlobals.StyleMask) == Style)
                {
                    styles[glyph] = AutoHinterTables.StyleNoneDflt;
                }
            }

            return false;
        }

        ClampOverlappingBlues(axis);
        return true;
    }

    private static uint BlueFlagsOf(int properties)
    {
        uint flags = 0;
        if ((properties & PropertyTop) != 0)
        {
            flags |= LatinBlue.Top;
        }

        if ((properties & PropertySubTop) != 0)
        {
            flags |= LatinBlue.SubTop;
        }

        if ((properties & PropertyNeutral) != 0)
        {
            flags |= LatinBlue.Neutral;
        }

        if ((properties & PropertyCapitalBottom) != 0)
        {
            flags |= LatinBlue.Bottom;
        }

        if ((properties & PropertySmallBottom) != 0)
        {
            flags |= LatinBlue.BottomSmall;
        }

        if ((properties & PropertyXHeight) != 0)
        {
            flags |= LatinBlue.Adjustment;
        }

        return flags;
    }

    /// <summary>af_latin_sort_blue and what follows it: no zone's top may be over the next one's bottom.</summary>
    private static void ClampOverlappingBlues(LatinAxis axis)
    {
        Span<int> sorted = stackalloc int[LatinAxis.MaxBlues];
        int count = axis.BlueCount;
        for (int blue = 0; blue < count; blue++)
        {
            sorted[blue] = blue;
        }

        LatinBlue[] blues = axis.Blues;
        for (int i = 1; i < count; i++)
        {
            for (int j = i; j > 0; j--)
            {
                long previousBottom = BottomOf(blues[sorted[j - 1]]);
                long bottom = BottomOf(blues[sorted[j]]);
                if (bottom >= previousBottom)
                {
                    break;
                }

                (sorted[j], sorted[j - 1]) = (sorted[j - 1], sorted[j]);
            }
        }

        for (int i = 0; i < count - 1; i++)
        {
            ref LatinBlue lower = ref blues[sorted[i]];
            ref LatinBlue upper = ref blues[sorted[i + 1]];
            ref long lowerTop = ref IsTopOrSubTop(lower) ? ref lower.Overshoot.Org : ref lower.Reference.Org;
            long upperTop = IsTopOrSubTop(upper) ? upper.Overshoot.Org : upper.Reference.Org;
            if (lowerTop > upperTop)
            {
                lowerTop = upperTop;
            }
        }
    }

    private static bool IsTopOrSubTop(in LatinBlue blue) => (blue.Flags & (LatinBlue.Top | LatinBlue.SubTop)) != 0;

    private static long BottomOf(in LatinBlue blue) => IsTopOrSubTop(blue) ? blue.Reference.Org : blue.Overshoot.Org;

    /// <summary>
    /// The body of init_blues' loop over a cluster's glyphs: the glyph's extreme y for the zone and whether its
    /// segment there is round. False where FreeType's loop goes on to the next glyph before using it.
    /// </summary>
    private bool MeasureBlueCharacter(
        GlyphOutline outline,
        int properties,
        long flatThreshold,
        ref long ascender,
        ref long descender,
        out long bestY,
        out bool round)
    {
        bool isTopOrSubTop = (properties & (PropertyTop | PropertySubTop)) != 0;
        long[] pointsX = outline.X;
        long[] pointsY = outline.Y;
        byte[] tags = outline.Tags;
        const long ShaperYOffset = 0;
        int bestPoint = -1;
        int bestContourFirst = -1;
        int bestContourLast = -1;
        bestY = 0;
        round = false;
        int last = -1;
        for (int contour = 0; contour < outline.ContourCount; contour++)
        {
            int first = last + 1;
            last = (ushort)outline.ContourEnds[contour];
            if (last <= first)
            {
                continue;
            }

            if (isTopOrSubTop)
            {
                for (int point = first; point <= last; point++)
                {
                    if (bestPoint < 0 || pointsY[point] > bestY)
                    {
                        bestPoint = point;
                        bestY = pointsY[point];
                        ascender = Math.Max(ascender, bestY + ShaperYOffset);
                    }
                    else
                    {
                        descender = Math.Min(descender, pointsY[point] + ShaperYOffset);
                    }
                }
            }
            else
            {
                for (int point = first; point <= last; point++)
                {
                    if (bestPoint < 0 || pointsY[point] < bestY)
                    {
                        bestPoint = point;
                        bestY = pointsY[point];
                        descender = Math.Min(descender, bestY + ShaperYOffset);
                    }
                    else
                    {
                        ascender = Math.Max(ascender, pointsY[point] + ShaperYOffset);
                    }
                }
            }

            if (bestPoint > bestContourLast)
            {
                bestContourFirst = first;
                bestContourLast = last;
            }
        }

        if (bestPoint < 0)
        {
            return true;
        }

        long bestX = pointsX[bestPoint];
        int bestSegmentFirst = bestPoint;
        int bestSegmentLast = bestPoint;
        int bestOnPointFirst;
        int bestOnPointLast;
        if (IsOn(tags[bestPoint]))
        {
            bestOnPointFirst = bestPoint;
            bestOnPointLast = bestPoint;
        }
        else
        {
            bestOnPointFirst = -1;
            bestOnPointLast = -1;
        }

        int previous = bestPoint;
        int next = previous;
        long distance;
        do
        {
            previous = previous > bestContourFirst ? previous - 1 : bestContourLast;
            distance = FixedMath.Abs(pointsY[previous] - bestY);
            if (distance > 5 && FixedMath.Abs(pointsX[previous] - bestX) <= 20 * distance)
            {
                break;
            }

            bestSegmentFirst = previous;
            if (IsOn(tags[previous]))
            {
                bestOnPointFirst = previous;
                if (bestOnPointLast < 0)
                {
                    bestOnPointLast = previous;
                }
            }
        }
        while (previous != bestPoint);

        do
        {
            next = next < bestContourLast ? next + 1 : bestContourFirst;
            distance = FixedMath.Abs(pointsY[next] - bestY);
            if (distance > 5 && FixedMath.Abs(pointsX[next] - bestX) <= 20 * distance)
            {
                break;
            }

            bestSegmentLast = next;
            if (IsOn(tags[next]))
            {
                bestOnPointLast = next;
                if (bestOnPointFirst < 0)
                {
                    bestOnPointFirst = next;
                }
            }
        }
        while (next != bestPoint);

        if ((properties & PropertyLong) != 0)
        {
            long lengthThreshold = UnitsPerEm / 25;
            distance = FixedMath.Abs(pointsX[bestSegmentLast] - pointsX[bestSegmentFirst]);
            if (distance < lengthThreshold
                && bestSegmentLast - bestSegmentFirst + 2 <= bestContourLast - bestContourFirst)
            {
                long heightThreshold = UnitsPerEm / 4;
                previous = bestPoint;
                do
                {
                    previous = previous > bestContourFirst ? previous - 1 : bestContourLast;
                    if (pointsX[previous] != bestX)
                    {
                        break;
                    }
                }
                while (previous != bestPoint);

                if (previous == bestPoint)
                {
                    return false;
                }

                bool leftToRight = pointsX[previous] < pointsX[bestPoint];
                int first = bestSegmentLast;
                int lastPoint = first;
                bool hit = false;
                int onFirst = 0;
                int onLast = 0;
                do
                {
                    if (!hit)
                    {
                        first = lastPoint;
                        if (IsOn(tags[first]))
                        {
                            onFirst = first;
                            onLast = first;
                        }
                        else
                        {
                            onFirst = -1;
                            onLast = -1;
                        }

                        hit = true;
                    }

                    lastPoint = lastPoint < bestContourLast ? lastPoint + 1 : bestContourFirst;
                    if (FixedMath.Abs(bestY - pointsY[first]) > heightThreshold)
                    {
                        hit = false;
                        continue;
                    }

                    distance = FixedMath.Abs(pointsY[lastPoint] - pointsY[first]);
                    if (distance > 5 && FixedMath.Abs(pointsX[lastPoint] - pointsX[first]) <= 20 * distance)
                    {
                        hit = false;
                        continue;
                    }

                    if (IsOn(tags[lastPoint]))
                    {
                        onLast = lastPoint;
                        if (onFirst < 0)
                        {
                            onFirst = lastPoint;
                        }
                    }

                    bool segmentLeftToRight = pointsX[first] < pointsX[lastPoint];
                    long length = FixedMath.Abs(pointsX[lastPoint] - pointsX[first]);
                    if (segmentLeftToRight == leftToRight && length >= lengthThreshold)
                    {
                        do
                        {
                            lastPoint = lastPoint < bestContourLast ? lastPoint + 1 : bestContourFirst;
                            long height = FixedMath.Abs(pointsY[lastPoint] - pointsY[first]);

                            // FreeType measures from points[next] and compares with the outer distance here.
                            if (height > 5 && FixedMath.Abs(pointsX[next] - pointsX[first]) <= 20 * distance)
                            {
                                lastPoint = lastPoint > bestContourFirst ? lastPoint - 1 : bestContourLast;
                                break;
                            }

                            onLast = lastPoint;
                            if (IsOn(tags[lastPoint]))
                            {
                                onLast = lastPoint;
                                if (onFirst < 0)
                                {
                                    onFirst = lastPoint;
                                }
                            }
                        }
                        while (lastPoint != bestSegmentFirst);

                        bestY = pointsY[first];
                        bestSegmentFirst = first;
                        bestSegmentLast = lastPoint;
                        bestOnPointFirst = onFirst;
                        bestOnPointLast = onLast;
                        break;
                    }
                }
                while (lastPoint != bestSegmentFirst);
            }
        }

        bestY += ShaperYOffset;
        if (bestOnPointFirst >= 0
            && bestOnPointLast >= 0
            && FixedMath.Abs(pointsX[bestOnPointLast] - pointsX[bestOnPointFirst]) > flatThreshold)
        {
            round = false;
        }
        else
        {
            round = !IsOn(tags[bestSegmentFirst]) || !IsOn(tags[bestSegmentLast]);
        }

        return !(round && (properties & PropertyNeutral) != 0);
    }

    private static bool IsOn(byte tag) => (tag & 3) == GlyphOutline.TagOn;

    /// <summary>
    /// af_latin_metrics_check_digits (and af_cjk_metrics_check_digits, the same): whether the digits 0 to 9 the
    /// font has all advance the same.
    /// </summary>
    internal static bool CheckDigits(StyleMetrics metrics)
    {
        IHintingFont font = metrics.Globals.Font;
        ReadOnlySpan<byte> digits = "0 1 2 3 4 5 6 7 8 9\0"u8;
        bool started = false;
        long advance = 0;
        long oldAdvance = 0;
        int position = 0;
        while (digits[position] != 0)
        {
            position = GetCluster(digits, position, font, out uint glyph, out int count);
            if (count > 1)
            {
                continue;
            }

            if (font.TryGetAdvance(glyph, out long loaded))
            {
                advance = loaded;
            }

            if (glyph == 0)
            {
                continue;
            }

            if (started)
            {
                if (advance != oldAdvance)
                {
                    return false;
                }
            }
            else
            {
                oldAdvance = advance;
                started = true;
            }
        }

        return true;
    }

    /// <summary>af_latin_metrics_scale.</summary>
    public override void Scale(in HintScaler scaler)
    {
        Scaler.Flags = scaler.Flags;
        ScaleDimension(scaler, GlyphHints.Horizontal);
        ScaleDimension(scaler, GlyphHints.Vertical);
    }

    /// <summary>
    /// af_latin_metrics_scale_dim: scales the widths and blue zones, the vertical scale first nudged so the
    /// x-height lands on the pixel grid where that moves nothing by more than two pixels.
    /// </summary>
    private void ScaleDimension(in HintScaler scaler, int dimension)
    {
        long scale = dimension == GlyphHints.Horizontal ? scaler.XScale : scaler.YScale;
        long delta = dimension == GlyphHints.Horizontal ? scaler.XDelta : scaler.YDelta;
        LatinAxis axis = Axis[dimension];
        if (axis.OriginalScale == scale && axis.OriginalDelta == delta)
        {
            return;
        }

        axis.OriginalScale = scale;
        axis.OriginalDelta = delta;
        LatinAxis vertical = Axis[GlyphHints.Vertical];
        int adjustment = -1;
        for (int blue = 0; blue < vertical.BlueCount; blue++)
        {
            if ((vertical.Blues[blue].Flags & LatinBlue.Adjustment) != 0)
            {
                adjustment = blue;
                break;
            }
        }

        if (adjustment >= 0)
        {
            long scaled = FixedMath.MulFix(vertical.Blues[adjustment].Overshoot.Org, scale);
            const long RoundUpThreshold = 40;
            long fitted = (scaled + RoundUpThreshold) & ~63L;
            if (scaled != fitted && dimension == GlyphHints.Vertical)
            {
                long newScale = FixedMath.MulDiv(scale, fitted, scaled);
                long maxHeight = UnitsPerEm;
                for (int blue = 0; blue < vertical.BlueCount; blue++)
                {
                    maxHeight = Math.Max(maxHeight, vertical.Blues[blue].Ascender);
                    maxHeight = Math.Max(maxHeight, -vertical.Blues[blue].Descender);
                }

                long distance = FixedMath.MulFix(maxHeight, newScale - scale);
                if (-128 < distance && distance < 128)
                {
                    scale = newScale;
                }
            }
        }

        axis.Scale = scale;
        axis.Delta = delta;
        if (dimension == GlyphHints.Horizontal)
        {
            Scaler.XScale = scale;
            Scaler.XDelta = delta;
        }
        else
        {
            Scaler.YScale = scale;
            Scaler.YDelta = delta;
        }

        for (int width = 0; width < axis.WidthCount; width++)
        {
            axis.Widths[width].Cur = FixedMath.MulFix(axis.Widths[width].Org, scale);
            axis.Widths[width].Fit = axis.Widths[width].Cur;
        }

        axis.ExtraLight = FixedMath.MulFix(axis.StandardWidth, scale) < 32 + 8;
        if (dimension == GlyphHints.Vertical)
        {
            ScaleBlues(axis, scale, delta);
        }
    }

    private static void ScaleBlues(LatinAxis axis, long scale, long delta)
    {
        LatinBlue[] blues = axis.Blues;
        for (int index = 0; index < axis.BlueCount; index++)
        {
            ref LatinBlue blue = ref blues[index];
            blue.Reference.Cur = FixedMath.MulFix(blue.Reference.Org, scale) + delta;
            blue.Reference.Fit = blue.Reference.Cur;
            blue.Overshoot.Cur = FixedMath.MulFix(blue.Overshoot.Org, scale) + delta;
            blue.Overshoot.Fit = blue.Overshoot.Cur;
            blue.Flags &= ~LatinBlue.Active;
            long distance = FixedMath.MulFix(blue.Reference.Org - blue.Overshoot.Org, scale);
            if (distance <= 48 && distance >= -48)
            {
                long overshootDelta = FixedMath.Abs(distance) switch
                {
                    < 32 => 0,
                    < 48 => 32,
                    _ => 64,
                };
                if (distance < 0)
                {
                    overshootDelta = -overshootDelta;
                }

                blue.Reference.Fit = FixedMath.PixRound(blue.Reference.Cur);
                blue.Overshoot.Fit = blue.Reference.Fit - overshootDelta;
                blue.Flags |= LatinBlue.Active;
            }
        }

        // A sub-top zone is used only where it doesn't overlap another active zone.
        for (int index = 0; index < axis.BlueCount; index++)
        {
            ref LatinBlue blue = ref blues[index];
            if ((blue.Flags & LatinBlue.SubTop) == 0 || (blue.Flags & LatinBlue.Active) == 0)
            {
                continue;
            }

            for (int other = 0; other < axis.BlueCount; other++)
            {
                ref LatinBlue otherBlue = ref blues[other];
                if ((otherBlue.Flags & LatinBlue.SubTop) != 0 || (otherBlue.Flags & LatinBlue.Active) == 0)
                {
                    continue;
                }

                if (otherBlue.Reference.Fit <= blue.Overshoot.Fit && otherBlue.Overshoot.Fit >= blue.Reference.Fit)
                {
                    blue.Flags &= ~LatinBlue.Active;
                    break;
                }
            }
        }

        axis.MajorEdgeBlues = 0;
        axis.MinorEdgeBlues = 0;
        for (int index = 0; index < axis.BlueCount; index++)
        {
            uint flags = blues[index].Flags;
            if ((flags & LatinBlue.Active) == 0)
            {
                continue;
            }

            bool isTop = (flags & (LatinBlue.Top | LatinBlue.SubTop)) != 0;
            bool isNeutral = (flags & LatinBlue.Neutral) != 0;
            if (!isTop || isNeutral)
            {
                axis.MajorEdgeBlues |= 1u << index;
            }

            if (isTop || isNeutral)
            {
                axis.MinorEdgeBlues |= 1u << index;
            }
        }
    }

    /// <summary>af_latin_hints_init in light mode: no horizontal hinting and no stem snapping.</summary>
    public override void InitializeHints(GlyphHints hints)
    {
        hints.Rescale(this);
        hints.XScale = Axis[GlyphHints.Horizontal].Scale;
        hints.XDelta = Axis[GlyphHints.Horizontal].Delta;
        hints.YScale = Axis[GlyphHints.Vertical].Scale;
        hints.YDelta = Axis[GlyphHints.Vertical].Delta;
        hints.ScalerFlags |= GlyphHints.NoHorizontal;
        hints.OtherFlags = 0;
    }

    /// <summary>The blue zone width an edge's BlueEdge names: blue * 2, plus 1 for the overshoot.</summary>
    private ref HintWidth BlueWidth(int blueEdge)
    {
        ref LatinBlue blue = ref Axis[GlyphHints.Vertical].Blues[blueEdge >> 1];
        return ref (blueEdge & 1) == 0 ? ref blue.Reference : ref blue.Overshoot;
    }
}
