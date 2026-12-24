// Follows FreeType 2.14.3's src/autofit/aflatin.c, the contour helpers, the tilde stretching and the vertical
// separation of accents from their base glyphs (FreeType License; David Turner, Robert Wilhelm and Werner
// Lemberg).

namespace CushtyUI.Text.Fonts;

internal sealed partial class LatinMetrics
{
    /// <summary>af_move_contour_vertically: every point of the contour starting at the point given.</summary>
    private static void MoveContourVertically(GlyphHints hints, int firstPoint, long movement)
    {
        HintPoint[] points = hints.Points;
        int step = (int)movement;
        int point = firstPoint;
        do
        {
            points[point].Y = unchecked(points[point].Y + step);
            point = points[point].Next;
        }
        while (point != firstPoint);
    }

    /// <summary>af_move_contours_up: every contour with height whose bottom is over the limit.</summary>
    private static void MoveContoursUp(GlyphHints hints, long limit, long delta)
    {
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (minimum < maximum && minimum > limit)
            {
                MoveContourVertically(hints, hints.Contours[contour], delta);
            }
        }
    }

    /// <summary>af_move_contours_down: every contour with height whose top is under the limit.</summary>
    private static void MoveContoursDown(GlyphHints hints, long limit, long delta)
    {
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (minimum < maximum && maximum < limit)
            {
                MoveContourVertically(hints, hints.Contours[contour], -delta);
            }
        }
    }

    /// <summary>af_compute_vertical_extrema; a contour of one or two points has none (long's extremes).</summary>
    private static void ComputeVerticalExtrema(GlyphHints hints)
    {
        HintPoint[] points = hints.Points;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = long.MaxValue;
            long maximum = long.MinValue;
            int first = hints.Contours[contour];
            if (points[points[first].Next].Next != first)
            {
                int point = first;
                do
                {
                    minimum = Math.Min(minimum, points[point].Y);
                    maximum = Math.Max(maximum, points[point].Y);
                    point = points[point].Next;
                }
                while (point != first);
            }

            hints.ContourYMinima[contour] = minimum;
            hints.ContourYMaxima[contour] = maximum;
        }
    }

    /// <summary>af_find_highest_contour: the highest top, the shorter of two as high.</summary>
    private static int FindHighestContour(GlyphHints hints)
    {
        int highest = 0;
        long highestMinimum = long.MaxValue;
        long highestMaximum = long.MinValue;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (maximum > highestMaximum || (maximum == highestMaximum && minimum > highestMinimum))
            {
                highestMinimum = minimum;
                highestMaximum = maximum;
                highest = contour;
            }
        }

        return highest;
    }

    /// <summary>af_find_second_highest_contour: the highest of those reaching under the highest one's bottom.</summary>
    private static int FindSecondHighestContour(GlyphHints hints)
    {
        if (hints.ContourCount < 3)
        {
            return 0;
        }

        int highest = FindHighestContour(hints);
        long highestMinimum = hints.ContourYMinima[highest];
        int second = 0;
        long secondMaximum = long.MinValue;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            if (contour == highest)
            {
                continue;
            }

            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (maximum > secondMaximum && minimum < highestMinimum)
            {
                secondMaximum = maximum;
                second = contour;
            }
        }

        return second;
    }

    /// <summary>af_find_lowest_contour.</summary>
    private static int FindLowestContour(GlyphHints hints)
    {
        int lowest = 0;
        long lowestMinimum = long.MaxValue;
        long lowestMaximum = long.MinValue;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (minimum < lowestMinimum || (minimum == lowestMinimum && maximum < lowestMaximum))
            {
                lowestMinimum = minimum;
                lowestMaximum = maximum;
                lowest = contour;
            }
        }

        return lowest;
    }

    /// <summary>af_find_second_lowest_contour.</summary>
    private static int FindSecondLowestContour(GlyphHints hints)
    {
        if (hints.ContourCount < 3)
        {
            return 0;
        }

        int lowest = FindLowestContour(hints);
        long lowestMaximum = hints.ContourYMaxima[lowest];
        int second = 0;
        long secondMinimum = long.MaxValue;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            if (contour == lowest)
            {
                continue;
            }

            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            if (minimum < secondMinimum && maximum > lowestMaximum)
            {
                secondMinimum = minimum;
                second = contour;
            }
        }

        return second;
    }

    /// <summary>
    /// af_latin_get_base_glyph_blues: the first active capital (or small letter) top and bottom zones, each left
    /// as it was where there is none.
    /// </summary>
    private void GetBaseGlyphBlues(bool capital, ref int top, ref int bottom)
    {
        LatinAxis axis = Axis[GlyphHints.Vertical];
        uint topFlag = (capital ? LatinBlue.Top : LatinBlue.Adjustment) | LatinBlue.Active;
        for (int blue = 0; blue < axis.BlueCount; blue++)
        {
            if ((axis.Blues[blue].Flags & topFlag) == topFlag)
            {
                top = blue;
                break;
            }
        }

        uint bottomFlag = (capital ? LatinBlue.Bottom : LatinBlue.BottomSmall) | LatinBlue.Active;
        for (int blue = 0; blue < axis.BlueCount; blue++)
        {
            if ((axis.Blues[blue].Flags & bottomFlag) == bottomFlag)
            {
                bottom = blue;
                break;
            }
        }
    }

    /// <summary>af_latin_ignore_top: no edge a seventh of the letter over its top zone goes to a blue zone.</summary>
    private void IgnoreTop(GlyphHints hints, int topBlue, int bottomBlue)
    {
        LatinBlue[] blues = Axis[GlyphHints.Vertical].Blues;
        long baseHeight = blues[topBlue].Overshoot.Cur - blues[bottomBlue].Overshoot.Cur;
        long limit = blues[topBlue].Overshoot.Cur + (baseHeight / 7) + 16;
        AxisHints axis = hints.Axis[GlyphHints.Vertical];
        for (int edge = 0; edge < axis.EdgeCount; edge++)
        {
            if (axis.Edges[edge].Pos > limit)
            {
                axis.Edges[edge].Flags |= HintEdge.NoBlue;
            }
        }
    }

    /// <summary>af_latin_ignore_bottom.</summary>
    private void IgnoreBottom(GlyphHints hints, int topBlue, int bottomBlue)
    {
        LatinBlue[] blues = Axis[GlyphHints.Vertical].Blues;
        long baseHeight = blues[topBlue].Overshoot.Cur - blues[bottomBlue].Overshoot.Cur;
        long limit = blues[bottomBlue].Overshoot.Cur - (baseHeight / 7) - 16;
        AxisHints axis = hints.Axis[GlyphHints.Vertical];
        for (int edge = 0; edge < axis.EdgeCount; edge++)
        {
            if (axis.Edges[edge].Pos < limit)
            {
                axis.Edges[edge].Flags |= HintEdge.NoBlue;
            }
        }
    }

    /// <summary>
    /// af_touch_contour: the contour's points are passed over by the segments and kept where they are.
    /// </summary>
    private static void TouchContour(GlyphHints hints, int contour)
    {
        HintPoint[] points = hints.Points;
        int first = hints.Contours[contour];
        int point = first;
        do
        {
            point = points[point].Next;
            points[point].Flags |= PointIgnore;
            if ((points[point].Flags & HintPoint.Control) == 0)
            {
                points[point].Flags |= HintPoint.TouchY;
            }
        }
        while (point != first);
    }

    /// <summary>af_touch_top_contours and af_touch_bottom_contours.</summary>
    private static void TouchContours(GlyphHints hints, int limitContour, bool top)
    {
        long limit = hints.ContourYMinima[limitContour];
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            long minimum = hints.ContourYMinima[contour];
            long maximum = hints.ContourYMaxima[contour];
            bool beyond = top ? minimum >= limit : maximum <= limit;
            if (minimum < maximum && beyond)
            {
                TouchContour(hints, contour);
            }
        }
    }

    /// <summary>
    /// af_latin_stretch_top_tilde: a tilde shorter than its wiggle plus a pixel is stretched up to that from its
    /// bottom; returns how much taller it is.
    /// </summary>
    private static long StretchTopTilde(GlyphHints hints, int tildeContour) =>
        StretchTilde(hints, tildeContour, top: true);

    /// <summary>af_latin_stretch_bottom_tilde: the same, stretched down from its top.</summary>
    private static long StretchBottomTilde(GlyphHints hints, int tildeContour) =>
        StretchTilde(hints, tildeContour, top: false);

    private static long StretchTilde(GlyphHints hints, int tildeContour, bool top)
    {
        HintPoint[] points = hints.Points;
        int first = hints.Contours[tildeContour];
        long minimum = hints.ContourYMinima[tildeContour];
        long maximum = hints.ContourYMaxima[tildeContour];
        if (minimum == maximum)
        {
            return 0;
        }

        long height = unchecked(maximum - minimum);
        long extremumThreshold = height / 8;
        long minimumMeasurement = long.MaxValue;
        bool measurementTaken = false;
        int point = first;
        do
        {
            point = points[point].Next;
            if (!MeasureTildeWiggle(points, point, minimum, maximum, out long measurement))
            {
                continue;
            }

            if (measurement < extremumThreshold)
            {
                continue;
            }

            if (!measurementTaken || measurement < minimumMeasurement)
            {
                measurementTaken = true;
                minimumMeasurement = measurement;
            }
        }
        while (point != first);

        if (!measurementTaken)
        {
            minimumMeasurement = 0;
        }

        TouchContours(hints, tildeContour, top);
        long targetHeight = minimumMeasurement + 64;
        if (height >= targetHeight)
        {
            return 0;
        }

        long fixedEnd = top ? minimum : maximum;
        point = first;
        do
        {
            point = points[point].Next;
            points[point].Y = unchecked((unchecked((points[point].Y - fixedEnd) * targetHeight) / height) + fixedEnd);
        }
        while (point != first);

        return targetHeight - height;
    }

    /// <summary>
    /// The stretch's test of a point: an on point flat between two control points, not at the tilde's extremes,
    /// whose on neighbours are both above or both below it; then its distance from the extreme they are away from.
    /// </summary>
    private static bool MeasureTildeWiggle(
        HintPoint[] points,
        int point,
        long minimum,
        long maximum,
        out long measurement)
    {
        measurement = 0;
        ref HintPoint current = ref points[point];
        int previous = current.Prev;
        int next = current.Next;
        if ((current.Flags & HintPoint.Control) != 0
            || points[previous].Y != current.Y
            || points[next].Y != current.Y
            || current.Y == minimum
            || current.Y == maximum
            || (points[previous].Flags & HintPoint.Control) == 0
            || (points[next].Flags & HintPoint.Control) == 0)
        {
            return false;
        }

        while ((points[previous].Flags & HintPoint.Control) != 0)
        {
            previous = points[previous].Prev;
        }

        while ((points[next].Flags & HintPoint.Control) != 0)
        {
            next = points[next].Next;
        }

        if (points[next].Y > current.Y && points[previous].Y > current.Y)
        {
            measurement = unchecked(current.Y - minimum);
            return true;
        }

        if (points[next].Y < current.Y && points[previous].Y < current.Y)
        {
            measurement = unchecked(maximum - current.Y);
            return true;
        }

        return false;
    }

    /// <summary>
    /// af_latin_align_top_tilde: moves the tilde so its bottom, or under three pixels tall its centre, is on the
    /// grid; returns the move.
    /// </summary>
    private static long AlignTopTilde(GlyphHints hints, int tildeContour)
    {
        GetContourExtent(hints, tildeContour, out long minimum, out long maximum);
        long delta = unchecked(FixedMath.PixRound(minimum) - minimum);
        long height = unchecked(maximum - minimum);
        if (height < 64 * 3)
        {
            delta += (FixedMath.PixRound(height) - height) / 2;
        }

        MoveContourVertically(hints, hints.Contours[tildeContour], delta);
        return delta;
    }

    /// <summary>af_latin_align_bottom_tilde: the same by its top.</summary>
    private static long AlignBottomTilde(GlyphHints hints, int tildeContour)
    {
        GetContourExtent(hints, tildeContour, out long minimum, out long maximum);
        long delta = unchecked(FixedMath.PixRound(maximum) - maximum);
        long height = unchecked(maximum - minimum);
        if (height < 64 * 3)
        {
            delta -= (FixedMath.PixRound(height) - height) / 2;
        }

        MoveContourVertically(hints, hints.Contours[tildeContour], delta);
        return delta;
    }

    private static void GetContourExtent(GlyphHints hints, int contour, out long minimum, out long maximum)
    {
        HintPoint[] points = hints.Points;
        int first = hints.Contours[contour];
        minimum = points[first].Y;
        maximum = points[first].Y;
        int point = first;
        do
        {
            point = points[point].Next;
            minimum = Math.Min(minimum, points[point].Y);
            maximum = Math.Max(maximum, points[point].Y);
        }
        while (point != first);
    }

    /// <summary>
    /// af_check_contour_horizontal_overlap: whether the contour overlaps, across, the box of all the others of
    /// more than two points.
    /// </summary>
    private static bool CheckHorizontalOverlap(GlyphHints hints, int contourIndex)
    {
        HintPoint[] points = hints.Points;
        long contourMaximum = long.MinValue;
        long contourMinimum = long.MaxValue;
        long othersMaximum = long.MinValue;
        long othersMinimum = long.MaxValue;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            int first = hints.Contours[contour];
            if (points[points[first].Next].Next == first)
            {
                continue;
            }

            int point = first;
            do
            {
                point = points[point].Next;
                long x = points[point].X;
                if (contour == contourIndex)
                {
                    contourMinimum = Math.Min(contourMinimum, x);
                    contourMaximum = Math.Max(contourMaximum, x);
                }
                else
                {
                    othersMinimum = Math.Min(othersMinimum, x);
                    othersMaximum = Math.Max(othersMaximum, x);
                }
            }
            while (point != first);
        }

        return (othersMinimum <= contourMaximum && contourMaximum <= othersMaximum)
            || (othersMinimum <= contourMinimum && contourMinimum <= othersMaximum)
            || (contourMaximum >= othersMaximum && contourMinimum <= othersMinimum);
    }

    /// <summary>
    /// af_glyph_hints_apply_vertical_separation_adjustments, vertically: an accent the database says sits over
    /// (or under) its letter is moved to be a pixel clear of it.
    /// </summary>
    private static void ApplyVerticalSeparation(GlyphHints hints, uint adjustment, long accentHeightLimit)
    {
        bool adjustTop = (adjustment & AdjustUp) != 0;
        bool adjustBelowTop = (adjustment & AdjustUp2) != 0;
        bool adjustBottom = (adjustment & AdjustDown) != 0;
        bool adjustAboveBottom = (adjustment & AdjustDown2) != 0;
        int contours = hints.ContourCount;
        bool top = (adjustTop && contours >= 2) || (adjustBelowTop && contours >= 3);
        bool bottom = (adjustBottom && contours >= 2) || (adjustAboveBottom && contours >= 3);
        if (((adjustTop || adjustBottom) && contours >= 2) || ((adjustBelowTop || adjustAboveBottom) && contours >= 3))
        {
            ComputeVerticalExtrema(hints);
        }

        if (top && !SeparateTop(hints, adjustment, adjustTop, adjustBelowTop, accentHeightLimit))
        {
            return;
        }

        if (bottom)
        {
            SeparateBottom(hints, adjustment, adjustBottom, adjustAboveBottom, accentHeightLimit);
        }
    }

    /// <summary>The top half of the separation; false where FreeType's returns from the whole function.</summary>
    private static bool SeparateTop(
        GlyphHints hints,
        uint adjustment,
        bool adjustTop,
        bool adjustBelowTop,
        long accentHeightLimit)
    {
        bool isTopTilde = (adjustment & AdjustTildeTop) != 0;
        bool isBelowTopTilde = (adjustment & AdjustTildeTop2) != 0;
        int high = adjustBelowTop ? FindSecondHighestContour(hints) : FindHighestContour(hints);
        if (!CheckHorizontalOverlap(hints, high))
        {
            return false;
        }

        long highMinimum = hints.ContourYMinima[high];
        long highMaximum = hints.ContourYMaxima[high];
        long highHeight = unchecked(highMaximum - highMinimum);
        if (highHeight > accentHeightLimit)
        {
            return false;
        }

        long minimumDistance = 64;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            if (contour == high)
            {
                continue;
            }

            long distance = unchecked(highMinimum - hints.ContourYMaxima[contour]);
            if (distance < 64 && distance < minimumDistance && hints.ContourYMinima[contour] < highMinimum)
            {
                minimumDistance = distance;
            }
        }

        long amount = 64 - minimumDistance;
        long centering = 0;
        if (isTopTilde || isBelowTopTilde)
        {
            int tilde = adjustTop || isBelowTopTilde ? high : FindHighestContour(hints);
            long tildeHeight = unchecked(hints.ContourYMaxima[tilde] - hints.ContourYMinima[tilde]);
            long position = unchecked(highMinimum + amount);
            if (adjustBelowTop && isTopTilde)
            {
                position += highHeight;
            }

            if (position % 64 == 0 && tildeHeight < 3 * 64)
            {
                centering = (FixedMath.PixRound(tildeHeight) - tildeHeight) / 2;
            }
        }

        bool centred = (adjustTop && isTopTilde) || (adjustBelowTop && isBelowTopTilde);
        long calculated = centred ? amount + centering : amount;
        if (calculated != 0 && calculated >= -2 && (calculated <= 66 || amount <= 66))
        {
            long limit = unchecked(highMinimum - (highHeight / 8));
            MoveContoursUp(hints, limit, amount);
            if (adjustBelowTop && isTopTilde)
            {
                MoveContoursUp(hints, unchecked(limit + highHeight), centering);
            }
        }

        return true;
    }

    /// <summary>The bottom half of the separation.</summary>
    private static void SeparateBottom(
        GlyphHints hints,
        uint adjustment,
        bool adjustBottom,
        bool adjustAboveBottom,
        long accentHeightLimit)
    {
        bool isBottomTilde = (adjustment & AdjustTildeBottom) != 0;
        bool isAboveBottomTilde = (adjustment & AdjustTildeBottom2) != 0;
        int low = adjustAboveBottom ? FindSecondLowestContour(hints) : FindLowestContour(hints);
        if (!CheckHorizontalOverlap(hints, low))
        {
            return;
        }

        long lowMinimum = hints.ContourYMinima[low];
        long lowMaximum = hints.ContourYMaxima[low];
        long lowHeight = unchecked(lowMaximum - lowMinimum);
        if (lowHeight > accentHeightLimit)
        {
            return;
        }

        long minimumDistance = 64;
        for (int contour = 0; contour < hints.ContourCount; contour++)
        {
            if (contour == low)
            {
                continue;
            }

            long distance = unchecked(hints.ContourYMinima[contour] - lowMaximum);
            if (distance < 64 && distance < minimumDistance && hints.ContourYMaxima[contour] > lowMaximum)
            {
                minimumDistance = distance;
            }
        }

        long amount = 64 - minimumDistance;
        long centering = 0;
        if (isBottomTilde || isAboveBottomTilde)
        {
            int tilde = adjustBottom || isAboveBottomTilde ? low : FindLowestContour(hints);
            long tildeHeight = unchecked(hints.ContourYMaxima[tilde] - hints.ContourYMinima[tilde]);
            long position = unchecked(lowMaximum - amount);
            if (adjustAboveBottom && isBottomTilde)
            {
                position -= lowHeight;
            }

            if (position % 64 == 0 && tildeHeight < 3 * 64)
            {
                centering = (FixedMath.PixRound(tildeHeight) - tildeHeight) / 2;
            }
        }

        bool centred = (adjustBottom && isBottomTilde) || (adjustAboveBottom && isAboveBottomTilde);
        long calculated = centred ? amount + centering : amount;
        if (calculated != 0 && calculated >= -2 && (calculated <= 66 || amount <= 66))
        {
            long limit = unchecked(lowMaximum + (lowHeight / 8));
            MoveContoursDown(hints, limit, amount);
            if (adjustAboveBottom && isBottomTilde)
            {
                MoveContoursDown(hints, unchecked(limit - lowHeight), centering);
            }
        }
    }
}
