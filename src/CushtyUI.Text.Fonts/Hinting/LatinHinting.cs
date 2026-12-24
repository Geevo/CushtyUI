// Follows FreeType 2.14.3's src/autofit/aflatin.c, the hinting of a glyph: segments, edges, blue edges, the
// grid fitting of edges and the tilde and accent adjustments, as light hinting runs them (FreeType License; David
// Turner, Robert Wilhelm and Werner Lemberg).

using System.Numerics;

namespace CushtyUI.Text.Fonts;

internal sealed partial class LatinMetrics
{
    // AF_ADJUST_* and AF_IGNORE_*, the adjustment database's flags.
    internal const uint AdjustUp = 0x01;
    internal const uint AdjustDown = 0x02;
    internal const uint AdjustUp2 = 0x04;
    internal const uint AdjustDown2 = 0x08;
    internal const uint AdjustTildeTop = 0x10;
    internal const uint AdjustTildeBottom = 0x20;
    internal const uint AdjustTildeTop2 = 0x40;
    internal const uint AdjustTildeBottom2 = 0x80;
    internal const uint IgnoreCapitalTop = 0x100;
    internal const uint IgnoreCapitalBottom = 0x200;
    internal const uint IgnoreSmallTop = 0x400;
    internal const uint IgnoreSmallBottom = 0x800;
    internal const uint AdjustNoHeightCheck = 0x1000;

    /// <summary>AF_FLAG_IGNORE, a point the segment search passes over.</summary>
    internal const ushort PointIgnore = 1 << 6;

    /// <summary>af_latin_hints_apply in light mode: only the vertical dimension is hinted.</summary>
    public override bool Apply(uint glyph, GlyphHints hints, GlyphOutline outline)
    {
        hints.Reload(outline);
        uint adjustment = Globals.AdjustmentOf(glyph);
        long accentHeightLimit = 0;
        if (hints.DoHorizontal)
        {
            LatinAxis horizontal = Axis[GlyphHints.Horizontal];
            DetectFeatures(hints, horizontal.WidthCount, horizontal.Widths, GlyphHints.Horizontal);
        }

        if (hints.DoVertical)
        {
            accentHeightLimit = AnalyseVertical(glyph, adjustment, hints);
        }

        for (int dimension = 0; dimension < 2; dimension++)
        {
            bool hinted = dimension == GlyphHints.Horizontal ? hints.DoHorizontal : hints.DoVertical;
            if (!hinted)
            {
                continue;
            }

            HintEdges(hints, dimension);
            hints.AlignEdgePoints(dimension);
            hints.AlignStrongPoints(dimension);
            hints.AlignWeakPoints(dimension);
            if (dimension == GlyphHints.Vertical)
            {
                ApplyVerticalSeparation(hints, adjustment, accentHeightLimit);
            }
        }

        hints.Save(outline);
        return true;
    }

    /// <summary>The vertical half of af_latin_hints_apply's analysis; returns the accent height limit.</summary>
    private long AnalyseVertical(uint glyph, uint adjustment, GlyphHints hints)
    {
        bool haveFlags = adjustment != 0;
        bool isTopTilde = (adjustment & AdjustTildeTop) != 0;
        bool isBottomTilde = (adjustment & AdjustTildeBottom) != 0;
        bool isBelowTopTilde = (adjustment & AdjustTildeTop2) != 0;
        bool isAboveBottomTilde = (adjustment & AdjustTildeBottom2) != 0;
        bool doHeightCheck = (adjustment & AdjustNoHeightCheck) == 0;
        if (isTopTilde || isBottomTilde || isBelowTopTilde || isAboveBottomTilde)
        {
            ComputeVerticalExtrema(hints);
        }

        if (isBelowTopTilde)
        {
            int contour = FindSecondHighestContour(hints);
            long offset = StretchTopTilde(hints, contour);
            offset += AlignTopTilde(hints, contour);
            MoveContoursUp(hints, hints.ContourYMinima[contour], offset);
        }

        if (isAboveBottomTilde)
        {
            int contour = FindSecondLowestContour(hints);
            long offset = StretchBottomTilde(hints, contour);
            offset -= AlignBottomTilde(hints, contour);
            MoveContoursDown(hints, hints.ContourYMaxima[contour], offset);
        }

        if (isTopTilde)
        {
            int contour = FindHighestContour(hints);
            StretchTopTilde(hints, contour);
            AlignTopTilde(hints, contour);
        }

        if (isBottomTilde)
        {
            int contour = FindLowestContour(hints);
            StretchBottomTilde(hints, contour);
            AlignBottomTilde(hints, contour);
        }

        LatinAxis vertical = Axis[GlyphHints.Vertical];
        DetectFeatures(hints, vertical.WidthCount, vertical.Widths, GlyphHints.Vertical);
        int capitalTop = -1;
        int capitalBottom = -1;
        int smallTop = -1;
        int smallBottom = -1;
        long accentHeightLimit = 0;
        if (haveFlags)
        {
            GetBaseGlyphBlues(capital: true, ref capitalTop, ref capitalBottom);
            GetBaseGlyphBlues(capital: false, ref smallTop, ref smallBottom);
            if (doHeightCheck)
            {
                LatinBlue[] blues = vertical.Blues;
                if (smallTop >= 0 && smallBottom >= 0)
                {
                    accentHeightLimit = 2 * (blues[smallTop].Overshoot.Cur - blues[smallBottom].Overshoot.Cur) / 3;
                }
                else if (capitalTop >= 0 && capitalBottom >= 0)
                {
                    accentHeightLimit = (blues[capitalTop].Overshoot.Cur - blues[capitalBottom].Overshoot.Cur) / 2;
                }
                else
                {
                    accentHeightLimit = FixedMath.MulFix(UnitsPerEm * 4 / 10, Scaler.YScale);
                }
            }
        }

        if (capitalTop >= 0 && capitalBottom >= 0)
        {
            if ((adjustment & IgnoreCapitalTop) != 0)
            {
                IgnoreTop(hints, capitalTop, capitalBottom);
            }

            if ((adjustment & IgnoreCapitalBottom) != 0)
            {
                IgnoreBottom(hints, capitalTop, capitalBottom);
            }
        }

        if (smallTop >= 0 && smallBottom >= 0)
        {
            if ((adjustment & IgnoreSmallTop) != 0)
            {
                IgnoreTop(hints, smallTop, smallBottom);
            }

            if ((adjustment & IgnoreSmallBottom) != 0)
            {
                IgnoreBottom(hints, smallTop, smallBottom);
            }
        }

        if ((Globals.GlyphStyles[glyph] & FaceGlobals.Nonbase) == 0)
        {
            ComputeBlueEdges(hints);
        }

        return accentHeightLimit;
    }

    /// <summary>af_latin_hints_detect_features.</summary>
    private void DetectFeatures(GlyphHints hints, int widthCount, HintWidth[] widths, int dimension)
    {
        ComputeSegments(hints, dimension, UnitsPerEm);
        LinkSegments(hints, dimension, widthCount, widths, UnitsPerEm);
        ComputeEdges(hints, dimension);
    }

    /// <summary>
    /// af_latin_hints_compute_segments: runs of points along the dimension's major direction, each with its
    /// position across it (u) and extent along it (v), in font units.
    /// </summary>
    /// <remarks>
    /// FreeType copies each point's font units into u and v first; here they are read in place, by a pass compiled
    /// for each dimension.
    /// </remarks>
    internal static void ComputeSegments(GlyphHints hints, int dimension, int unitsPerEm)
    {
        if (dimension == GlyphHints.Horizontal)
        {
            ComputeSegments<HorizontalDimension>(hints, hints.Axis[dimension], unitsPerEm);
        }
        else
        {
            ComputeSegments<VerticalDimension>(hints, hints.Axis[dimension], unitsPerEm);
        }
    }

    private static void ComputeSegments<TDimension>(GlyphHints hints, AxisHints axis, int unitsPerEm)
        where TDimension : struct, IHintDimension
    {
        int flatThreshold = unitsPerEm / 14;
        int majorDirection = FixedMath.Abs(axis.MajorDir);
        axis.SegmentCount = 0;
        foreach (int contourFirst in hints.Contours.AsSpan(0, hints.ContourCount))
        {
            if (!ComputeContourSegments<TDimension>(hints, axis, contourFirst, majorDirection, flatThreshold))
            {
                axis.SegmentCount = 0;
                return;
            }
        }

        ExtendSegmentHeights<TDimension>(axis, hints.Points);
    }

    /// <summary>
    /// compute_segments' bounds of a run of points, kept for the run before the current one; positions and
    /// coordinates are font units, so an int holds each and the 32000 FreeType starts them at.
    /// </summary>
    private struct SegmentBounds
    {
        public int MinPos;
        public int MaxPos;
        public int MinCoord;
        public int MaxCoord;
        public ushort MinFlags;
        public ushort MaxFlags;
        public int MinOnCoord;
        public int MaxOnCoord;

        public static readonly SegmentBounds Empty = new()
        {
            MinPos = 32000,
            MaxPos = -32000,
            MinCoord = 32000,
            MaxCoord = -32000,
            MinOnCoord = 32000,
            MaxOnCoord = -32000,
        };
    }

    // A segment as compute_segments starts one, copied in rather than made by a call for each.
    private static readonly HintSegment FreshSegment = new()
    {
        Score = 32000,
        Edge = -1,
        EdgeNext = -1,
        Link = -1,
        Serif = -1,
    };

    /// <summary>
    /// The contour loop of af_latin_hints_compute_segments for one contour; false where the glyph has more than
    /// 1000 segments, which FreeType doesn't hint.
    /// </summary>
    /// <remarks>
    /// The current run's bounds are locals, which stay in registers, and are put in a SegmentBounds only when the
    /// run ends.
    /// </remarks>
    private static bool ComputeContourSegments<TDimension>(
        GlyphHints hints,
        AxisHints axis,
        int contourFirst,
        int majorDirection,
        int flatThreshold)
        where TDimension : struct, IHintDimension
    {
        HintPoint[] pointArray = hints.Points;
        Span<HintPoint> points = pointArray;
        int point = contourFirst;
        ref HintPoint start = ref points[point];
        int last = start.Prev;
        if ((start.Flags & PointIgnore) == 0
            && FixedMath.Abs(points[last].OutDir) == majorDirection
            && FixedMath.Abs(start.OutDir) == majorDirection)
        {
            // Already on an edge: find where it starts.
            last = point;
            for (; ; )
            {
                point = points[point].Prev;
                if (FixedMath.Abs(points[point].OutDir) != majorDirection)
                {
                    point = points[point].Next;
                    break;
                }

                if (point == last)
                {
                    break;
                }
            }
        }

        last = point;
        SegmentBounds previousBounds = SegmentBounds.Empty;
        int previousSegment = -1;

        // FreeType walks the contour once, with an on_edge flag; here the walk along a segment is a loop of its
        // own, so the bounds it keeps are live only there and fit in registers with what it reads. It ends where
        // FreeType's on_edge would be cleared, and that point is looked at again as FreeType goes on to look at it.
        // FreeType's walk starts at last, marks it passed, and stops when it comes back to it, before looking for
        // a segment there; here that is a return wherever the walk comes to last again.
        for (; ; )
        {
            ref HintPoint current = ref points[point];
            ushort flags = current.Flags;
            if ((flags & PointIgnore) != 0
                || (FixedMath.Abs(current.OutDir) != majorDirection && point != current.Prev))
            {
                point = current.Next;
                if (point == last)
                {
                    return true;
                }

                continue;
            }

            if (axis.SegmentCount > 1000)
            {
                return false;
            }

            sbyte segmentDirection = current.OutDir;
            int segment = axis.NewSegment();
            ref HintSegment started = ref axis.Segments[segment];
            started = FreshSegment;
            started.Dir = segmentDirection;
            started.First = point;
            started.Last = point;
            if (previousSegment >= 0)
            {
                previousSegment = segment - 1;
            }

            int position = TDimension.Across(current);
            int coordinate = TDimension.Along(current);
            if (point == current.Prev)
            {
                // A contour of one point, with no direction in or out.
                started.Pos = unchecked((short)position);
                if ((flags & HintPoint.Control) != 0)
                {
                    started.Flags |= HintEdge.Round;
                }

                started.MinCoord = unchecked((short)coordinate);
                started.MaxCoord = unchecked((short)coordinate);
                started.Height = 0;
                point = current.Next;
                if (point == last)
                {
                    return true;
                }

                continue;
            }

            int minPos = position;
            int maxPos = position;
            int minCoord = coordinate;
            int maxCoord = coordinate;
            ushort minFlags = flags;
            ushort maxFlags = flags;
            int minOnCoord = 32000;
            int maxOnCoord = -32000;
            if ((flags & HintPoint.Control) == 0)
            {
                minOnCoord = coordinate;
                maxOnCoord = coordinate;
            }

            for (; ; )
            {
                point = current.Next;
                current = ref points[point];
                flags = current.Flags;
                position = TDimension.Across(current);
                if (position < minPos)
                {
                    minPos = position;
                }

                if (position > maxPos)
                {
                    maxPos = position;
                }

                coordinate = TDimension.Along(current);
                if (coordinate < minCoord)
                {
                    minCoord = coordinate;
                    minFlags = flags;
                }

                if (coordinate > maxCoord)
                {
                    maxCoord = coordinate;
                    maxFlags = flags;
                }

                if ((flags & HintPoint.Control) == 0)
                {
                    if (coordinate < minOnCoord)
                    {
                        minOnCoord = coordinate;
                    }

                    if (coordinate > maxOnCoord)
                    {
                        maxOnCoord = coordinate;
                    }
                }

                if ((flags & PointIgnore) != 0 || current.OutDir != segmentDirection || point == last)
                {
                    break;
                }
            }

            SegmentBounds bounds = new()
            {
                MinPos = minPos,
                MaxPos = maxPos,
                MinCoord = minCoord,
                MaxCoord = maxCoord,
                MinFlags = minFlags,
                MaxFlags = maxFlags,
                MinOnCoord = minOnCoord,
                MaxOnCoord = maxOnCoord,
            };
            HintSegment[] segments = axis.Segments;
            if ((flags & PointIgnore) != 0
                || previousSegment < 0
                || segments[segment].First != segments[previousSegment].Last)
            {
                // Leaving an edge: record the segment.
                ref HintSegment recorded = ref segments[segment];
                recorded.Last = point;
                SetPositionAndExtent(ref recorded, bounds, flatThreshold, clearRound: false);
                previousSegment = segment;
                previousBounds = bounds;
            }
            else
            {
                // The bounds are started again with the next segment, so what the merge leaves in them isn't
                // wanted here.
                MergeWithPrevious(
                    axis,
                    pointArray,
                    point,
                    segment,
                    previousSegment,
                    ref bounds,
                    ref previousBounds,
                    flatThreshold);
                axis.SegmentCount--;
            }

            if (point == last)
            {
                return true;
            }
        }
    }

    /// <summary>Sets a segment's pos, delta, roundness, coordinates and height from its bounds.</summary>
    private static void SetPositionAndExtent(
        ref HintSegment segment,
        in SegmentBounds bounds,
        int flatThreshold,
        bool clearRound)
    {
        segment.Pos = unchecked((short)((bounds.MinPos + bounds.MaxPos) >> 1));
        segment.Delta = unchecked((short)((bounds.MaxPos - bounds.MinPos) >> 1));
        if (((bounds.MinFlags | bounds.MaxFlags) & HintPoint.Control) != 0
            && bounds.MaxOnCoord - bounds.MinOnCoord < flatThreshold)
        {
            segment.Flags |= HintEdge.Round;
        }
        else if (clearRound)
        {
            segment.Flags = (byte)(segment.Flags & ~HintEdge.Round);
        }

        segment.MinCoord = unchecked((short)bounds.MinCoord);
        segment.MaxCoord = unchecked((short)bounds.MaxCoord);
        segment.Height = unchecked((short)(segment.MaxCoord - segment.MinCoord));
    }

    /// <summary>
    /// A segment starting where the one before ended, which compute_segments merges into it, or, going the other
    /// way, keeps the longer of.
    /// </summary>
    private static void MergeWithPrevious(
        AxisHints axis,
        HintPoint[] points,
        int point,
        int segment,
        int previousSegment,
        ref SegmentBounds bounds,
        ref SegmentBounds previousBounds,
        int flatThreshold)
    {
        HintSegment[] segments = axis.Segments;
        ref HintSegment previous = ref segments[previousSegment];
        ref HintSegment current = ref segments[segment];
        if (points[previous.Last].InDir == points[point].InDir)
        {
            // The same direction: unify them.
            bounds.MinPos = Math.Min(bounds.MinPos, previousBounds.MinPos);
            bounds.MaxPos = Math.Max(bounds.MaxPos, previousBounds.MaxPos);
            if (previousBounds.MinCoord < bounds.MinCoord)
            {
                bounds.MinCoord = previousBounds.MinCoord;
                bounds.MinFlags = previousBounds.MinFlags;
            }

            if (previousBounds.MaxCoord > bounds.MaxCoord)
            {
                bounds.MaxCoord = previousBounds.MaxCoord;
                bounds.MaxFlags = previousBounds.MaxFlags;
            }

            bounds.MinOnCoord = Math.Min(bounds.MinOnCoord, previousBounds.MinOnCoord);
            bounds.MaxOnCoord = Math.Max(bounds.MaxOnCoord, previousBounds.MaxOnCoord);
            previous.Last = point;
            SetPositionAndExtent(ref previous, bounds, flatThreshold, clearRound: true);
        }
        else if (FixedMath.Abs(previousBounds.MaxCoord - previousBounds.MinCoord)
            > FixedMath.Abs(bounds.MaxCoord - bounds.MinCoord))
        {
            // Keep the previous segment.
            previousBounds.MinPos = Math.Min(previousBounds.MinPos, bounds.MinPos);
            previousBounds.MaxPos = Math.Max(previousBounds.MaxPos, bounds.MaxPos);
            previous.Last = point;
            previous.Pos = unchecked((short)((previousBounds.MinPos + previousBounds.MaxPos) >> 1));
            previous.Delta = unchecked((short)((previousBounds.MaxPos - previousBounds.MinPos) >> 1));
        }
        else
        {
            // Keep the current segment, in the previous one's place.
            bounds.MinPos = Math.Min(bounds.MinPos, previousBounds.MinPos);
            bounds.MaxPos = Math.Max(bounds.MaxPos, previousBounds.MaxPos);
            current.Last = point;
            SetPositionAndExtent(ref current, bounds, flatThreshold, clearRound: false);
            previous = current;
            previousBounds = bounds;
        }
    }

    /// <summary>The end of compute_segments: a little more height where the outline goes on past a segment.</summary>
    /// <remarks>
    /// FreeType asks which way the segment goes and whether each neighbour is past its end; whichever way an
    /// outline goes, a segment is as likely to go one way as the other, so those branches mispredict. Here the
    /// differences are turned round for a segment going down, by a mask of its sign, and what isn't past is masked
    /// to 0, so nothing branches: half of each overshoot, 0 where there is none, which FreeType adds one at a time
    /// and a short's wrap makes the same.
    /// </remarks>
    private static void ExtendSegmentHeights<TDimension>(AxisHints axis, HintPoint[] points)
        where TDimension : struct, IHintDimension
    {
        foreach (ref HintSegment segment in axis.Segments.AsSpan(0, axis.SegmentCount))
        {
            ref HintPoint first = ref points[segment.First];
            ref HintPoint last = ref points[segment.Last];
            long firstV = TDimension.Along(first);
            long lastV = TDimension.Along(last);
            long before = TDimension.Along(points[first.Prev]);
            long after = TDimension.Along(points[last.Next]);

            // All ones for a segment whose v doesn't grow from first to last, to turn the differences round.
            long goingDown = ~((firstV - lastV) >> 63);
            long beforeOvershoot = ((firstV - before) ^ goingDown) - goingDown;
            long afterOvershoot = ((after - lastV) ^ goingDown) - goingDown;
            long added = ((beforeOvershoot & ~(beforeOvershoot >> 63)) >> 1)
                + ((afterOvershoot & ~(afterOvershoot >> 63)) >> 1);
            segment.Height = unchecked((short)(segment.Height + added));
        }
    }

    /// <summary>
    /// af_latin_hints_link_segments: pairs each segment with the opposite one it best makes a stem with; one whose
    /// partner pairs with another becomes a serif of that one.
    /// </summary>
    internal static void LinkSegments(
        GlyphHints hints,
        int dimension,
        int widthCount,
        HintWidth[]? widths,
        int unitsPerEm)
    {
        AxisHints axis = hints.Axis[dimension];
        int count = axis.SegmentCount;
        Span<HintSegment> segments = axis.Segments.AsSpan(0, count);
        long maxWidth = widthCount > 0 ? widths![widthCount - 1].Org : 0;

        // The two divisions in the loop are done in 32 bits, which take a third less time than 64: a distance is
        // a difference of shorts, so it times 1024 fits, as does the length score of a ushort units per em
        // divided by a length, a difference of shorts too. A width past an int's range gives a quotient of 0 for
        // any such distance, as the clamped one does. The distance is over 0 and under 2^16, so it times 1024 is
        // under 2^26, and as the width is the same for every pair, the first division is by its magnitude as an
        // InvariantDivisor, the quotient negated for a negative width, as C's truncated division gives it.
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)unitsPerEm, ushort.MaxValue, nameof(unitsPerEm));
        int maxWidth32 = (int)Math.Clamp(maxWidth, -int.MaxValue, int.MaxValue);
        var widthDivisor = new InvariantDivisor(maxWidth32 == 0 ? 1 : (uint)Math.Abs(maxWidth32));
        long widthSign = maxWidth32 >> 31;
        long lengthThreshold = 8L * unitsPerEm / 2048;
        if (lengthThreshold == 0)
        {
            lengthThreshold = 1;
        }

        int lengthScore = 6000 * unitsPerEm / 2048;
        const long DistanceScore = 3000;
        sbyte majorDirection = axis.MajorDir;

        // A first segment goes the major direction and a second one the other way (FreeType's seg1->dir +
        // seg2->dir == 0); the second ones are visited in the same order, those going any other way left out.
        ReadOnlySpan<int> opposites = axis.SegmentsGoing(unchecked((sbyte)-majorDirection));
        for (int first = 0; first < count; first++)
        {
            ref HintSegment segment1 = ref segments[first];
            if (segment1.Dir != majorDirection)
            {
                continue;
            }

            // The first's score and link are locals, written back after its seconds, as no second is a first.
            long position1 = segment1.Pos;
            long minCoord1 = segment1.MinCoord;
            long maxCoord1 = segment1.MaxCoord;
            long score1 = segment1.Score;
            int link1 = segment1.Link;
            foreach (int second in opposites)
            {
                ref HintSegment segment2 = ref segments[second];
                // The overlap's ends are taken by masks of the signs of the differences, and the pair is passed
                // over by one test of both conditions: in this loop the compiler makes Math.Max and Math.Min
                // branches, and those and a branch for each condition mispredicted.
                long position2 = segment2.Pos;
                long minDifference = minCoord1 - segment2.MinCoord;
                long maxDifference = maxCoord1 - segment2.MaxCoord;
                long min = minCoord1 - (minDifference & (minDifference >> 63));
                long max = maxCoord1 - (maxDifference & ~(maxDifference >> 63));
                long length = max - min;
                if ((position2 <= position1) | (length < lengthThreshold))
                {
                    continue;
                }

                long distance = position2 - position1;
                long distanceDemerit;
                if (maxWidth != 0)
                {
                    long quotient = widthDivisor.Divide((uint)distance << 10);
                    long delta = ((quotient ^ widthSign) - widthSign) - (1 << 10);
                    if (delta > 10000)
                    {
                        distanceDemerit = 32000;
                    }
                    else if (delta > 0)
                    {
                        distanceDemerit = delta * delta / DistanceScore;
                    }
                    else
                    {
                        distanceDemerit = 0;
                    }
                }
                else
                {
                    distanceDemerit = distance;
                }

                long score = distanceDemerit + (lengthScore / (int)length);
                // Each better link is taken by a mask of the sign of the difference, all ones where the score is
                // lower, as a branch on it mispredicted; the second's is written back either way.
                long better1 = (score - score1) >> 63;
                score1 ^= (score1 ^ score) & better1;
                link1 ^= (link1 ^ second) & (int)better1;
                long score2 = segment2.Score;
                long better2 = (score - score2) >> 63;
                segment2.Score = score2 ^ ((score2 ^ score) & better2);
                segment2.Link ^= (segment2.Link ^ first) & (int)better2;
            }

            segment1.Score = score1;
            segment1.Link = link1;
        }

        for (int index = 0; index < count; index++)
        {
            int link = segments[index].Link;
            if (link >= 0 && segments[link].Link != index)
            {
                segments[index].Link = -1;
                segments[index].Serif = segments[link].Link;
            }
        }
    }

    /// <summary>
    /// af_latin_hints_compute_edges: gathers segments at about the same position into edges, sorted by position,
    /// and works out each edge's roundness, its stem partner and its serif.
    /// </summary>
    private void ComputeEdges(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintSegment[] segments = axis.Segments;
        int segmentCount = axis.SegmentCount;
        LatinAxis latinAxis = Axis[dimension];
        axis.EdgeCount = 0;
        long scale = dimension == GlyphHints.Horizontal ? hints.XScale : hints.YScale;
        bool topToBottom = dimension == GlyphHints.Vertical && Script.TopToBottom;
        long lengthThreshold = dimension == GlyphHints.Horizontal ? FixedMath.DivFix(64, hints.YScale) : 0;
        long widthThreshold = FixedMath.DivFix(32, scale);
        long distanceThreshold = FixedMath.MulFix(latinAxis.EdgeDistanceThreshold, scale);
        if (distanceThreshold > 64 / 4)
        {
            distanceThreshold = 64 / 4;
        }

        distanceThreshold = FixedMath.DivFix(distanceThreshold, scale);
        for (int index = 0; index < segmentCount; index++)
        {
            ref HintSegment segment = ref segments[index];
            if (segment.Height < lengthThreshold
                || segment.Delta > widthThreshold
                || segment.Dir == HintDirection.None)
            {
                continue;
            }

            if (segment.Serif >= 0 && 2 * segment.Height < 3 * lengthThreshold)
            {
                continue;
            }

            int found = FindEdge(axis, segment.Pos, segment.Dir, distanceThreshold, matchDirection: true);
            if (found < 0)
            {
                int created = axis.NewEdge(segment.Pos, segment.Dir, topToBottom);
                long originalPosition = FixedMath.MulFix(segment.Pos, scale);
                axis.Edges[created] = new HintEdge
                {
                    First = index,
                    Last = index,
                    Dir = segment.Dir,
                    Fpos = segment.Pos,
                    Opos = originalPosition,
                    Pos = originalPosition,
                    BlueEdge = -1,
                    Link = -1,
                    EdgeSerif = -1,
                };
                segment.EdgeNext = index;
            }
            else
            {
                AddToEdge(axis, found, index);
            }
        }

        // One-point segments with no direction join an edge near them, if there is one.
        for (int index = 0; index < segmentCount; index++)
        {
            if (segments[index].Dir != HintDirection.None)
            {
                continue;
            }

            int found = FindEdge(axis, segments[index].Pos, 0, distanceThreshold, matchDirection: false);
            if (found >= 0)
            {
                AddToEdge(axis, found, index);
            }
        }

        SetEdgeProperties(axis);
    }

    /// <summary>
    /// The first edge within <paramref name="threshold"/> of <paramref name="position"/>, going
    /// <paramref name="direction"/> where <paramref name="matchDirection"/>, as compute_edges' two searches look.
    /// </summary>
    /// <remarks>Inlined, so each search is compiled with or without the direction test.</remarks>
    private static int FindEdge(AxisHints axis, long position, sbyte direction, long threshold, bool matchDirection)
    {
        ReadOnlySpan<HintEdge> edges = axis.Edges.AsSpan(0, axis.EdgeCount);
        for (int edge = 0; edge < edges.Length; edge++)
        {
            long distance = FixedMath.Abs(position - edges[edge].Fpos);
            if (distance < threshold && (!matchDirection || edges[edge].Dir == direction))
            {
                return edge;
            }
        }

        return -1;
    }

    private static void AddToEdge(AxisHints axis, int edge, int segment)
    {
        ref HintEdge found = ref axis.Edges[edge];
        HintSegment[] segments = axis.Segments;
        segments[segment].EdgeNext = found.First;
        segments[found.Last].EdgeNext = segment;
        found.Last = segment;
    }

    /// <summary>
    /// The second half of compute_edges: each segment's edge, then each edge's flags, link and serif.
    /// </summary>
    /// <remarks>
    /// Each loop's count and first segment are kept in locals: read through the arrays, they would be read again
    /// after every store to a segment or an edge.
    /// </remarks>
    private static void SetEdgeProperties(AxisHints axis)
    {
        HintSegment[] segments = axis.Segments;
        HintEdge[] edges = axis.Edges;
        int edgeCount = axis.EdgeCount;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            int first = edges[edge].First;
            if (first < 0)
            {
                continue;
            }

            int segment = first;
            do
            {
                ref HintSegment item = ref segments[segment];
                item.Edge = edge;
                segment = item.EdgeNext;
            }
            while (segment != first);
        }

        for (int edge = 0; edge < edgeCount; edge++)
        {
            ref HintEdge current = ref edges[edge];
            int round = 0;
            int straight = 0;
            int first = current.First;
            int segment = first;
            do
            {
                ref HintSegment item = ref segments[segment];

                // Counted without a branch, which mispredicted often: Round is the flags' lowest bit.
                int isRound = item.Flags & HintEdge.Round;
                round += isRound;
                straight += 1 - isRound;

                bool isSerif = item.Serif >= 0 && segments[item.Serif].Edge >= 0 && segments[item.Serif].Edge != edge;
                if ((item.Link >= 0 && segments[item.Link].Edge >= 0) || isSerif)
                {
                    int edge2 = current.Link;
                    int segment2 = item.Link;
                    if (isSerif)
                    {
                        segment2 = item.Serif;
                        edge2 = current.EdgeSerif;
                    }

                    if (edge2 >= 0)
                    {
                        long edgeDelta = FixedMath.Abs((long)current.Fpos - edges[edge2].Fpos);
                        long segmentDelta = FixedMath.Abs((long)item.Pos - segments[segment2].Pos);
                        if (segmentDelta < edgeDelta)
                        {
                            edge2 = segments[segment2].Edge;
                        }
                    }
                    else
                    {
                        edge2 = segments[segment2].Edge;
                    }

                    if (isSerif)
                    {
                        current.EdgeSerif = edge2;
                        edges[edge2].Flags |= HintEdge.Serif;
                    }
                    else
                    {
                        current.Link = edge2;
                    }
                }

                segment = item.EdgeNext;
            }
            while (segment != first);

            current.Flags = HintEdge.Normal;
            if (round > 0 && round >= straight)
            {
                current.Flags |= HintEdge.Round;
            }

            if (current.EdgeSerif >= 0 && current.Link >= 0)
            {
                current.EdgeSerif = -1;
            }
        }
    }

    /// <summary>af_latin_hints_compute_blue_edges: the blue zone width each horizontal edge snaps to, if any.</summary>
    /// <remarks>
    /// The edges and blues are spans of their counts, and what doesn't change from one blue to the next (the
    /// distance to beat at first and whether the edge goes the major direction) is worked out before the blues are
    /// walked: written through a reference, an edge's fields could, for all the compiler knows, be the counts, so
    /// they were read again at every step. The blues FreeType passes over for the edge's direction (inactive, or
    /// a top zone for a major edge and a bottom one for the other, neither neutral) are left out by the bits
    /// worked out where they were scaled; the rest are walked in order.
    /// </remarks>
    private void ComputeBlueEdges(GlyphHints hints)
    {
        AxisHints axis = hints.Axis[GlyphHints.Vertical];
        LatinAxis latin = Axis[GlyphHints.Vertical];
        Span<HintEdge> edges = axis.Edges.AsSpan(0, axis.EdgeCount);
        ReadOnlySpan<LatinBlue> blues = latin.Blues.AsSpan(0, latin.BlueCount);
        long scale = latin.Scale;
        sbyte majorDirection = axis.MajorDir;
        long initialDistance = FixedMath.MulFix(UnitsPerEm / 40, scale);
        if (initialDistance > 64 / 2)
        {
            initialDistance = 64 / 2;
        }

        foreach (ref HintEdge edge in edges)
        {
            if ((edge.Flags & HintEdge.NoBlue) != 0)
            {
                continue;
            }

            int bestBlue = -1;
            bool bestIsNeutral = false;
            long bestDistance = initialDistance;
            long position = edge.Fpos;
            bool isRound = (edge.Flags & HintEdge.Round) != 0;
            uint eligible = edge.Dir == majorDirection ? latin.MajorEdgeBlues : latin.MinorEdgeBlues;
            while (eligible != 0)
            {
                int blueIndex = BitOperations.TrailingZeroCount(eligible);
                eligible &= eligible - 1;
                ref readonly LatinBlue blue = ref blues[blueIndex];
                bool isTop = (blue.Flags & (LatinBlue.Top | LatinBlue.SubTop)) != 0;
                bool isNeutral = (blue.Flags & LatinBlue.Neutral) != 0;

                long distance = FixedMath.MulFix(FixedMath.Abs(position - blue.Reference.Org), scale);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestBlue = blueIndex * 2;
                    bestIsNeutral = isNeutral;
                }

                if (isRound && distance != 0 && !isNeutral)
                {
                    bool isUnderReference = position < blue.Reference.Org;
                    if (isTop ^ isUnderReference)
                    {
                        distance = FixedMath.MulFix(FixedMath.Abs(position - blue.Overshoot.Org), scale);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            bestBlue = (blueIndex * 2) + 1;
                            bestIsNeutral = isNeutral;
                        }
                    }
                }
            }

            if (bestBlue >= 0)
            {
                edge.BlueEdge = bestBlue;
                if (bestIsNeutral)
                {
                    edge.Flags |= HintEdge.Neutral;
                }
            }
        }
    }

    /// <summary>
    /// af_latin_hint_edges, where light hinting runs it, vertically: edges in blue zones go to the zones, stems
    /// keep their widths and round their centres to the grid, and the rest follow the edges round them.
    /// </summary>
    private void HintEdges(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintEdge[] edges = axis.Edges;
        int edgeCount = axis.EdgeCount;
        int anchor = -1;
        bool hasNonStemEdges = false;
        bool topToBottom = dimension == GlyphHints.Vertical && Script.TopToBottom;
        if (dimension == GlyphHints.Vertical)
        {
            anchor = AlignBlueEdges(edges, edgeCount);
        }

        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            int edge2 = edges[edge].Link;
            if (edge2 < 0)
            {
                hasNonStemEdges = true;
                continue;
            }

            if (edges[edge2].BlueEdge >= 0)
            {
                AlignLinkedEdge(edges, edge2, edge);
                edges[edge].Flags |= HintEdge.Done;
                continue;
            }

            if (anchor < 0)
            {
                PlaceFirstStem(edges, edge, edge2);
                anchor = edge;
                edges[edge].Flags |= HintEdge.Done;
                AlignLinkedEdge(edges, edge, edge2);
            }
            else
            {
                PlaceStem(edges, edge, edge2, anchor);
                edges[edge].Flags |= HintEdge.Done;
                edges[edge2].Flags |= HintEdge.Done;
                KeepAfterPrevious(edges, edge, topToBottom);
            }
        }

        // The m symmetry pass is for vertical edges, which light hinting doesn't hint.
        if (hasNonStemEdges || anchor < 0)
        {
            HintRemainingEdges(axis, ref anchor, topToBottom, hints.Points);
        }
    }

    /// <summary>The blue zone pass of hint_edges; returns the anchor it sets, or -1.</summary>
    private int AlignBlueEdges(HintEdge[] edges, int edgeCount)
    {
        int anchor = -1;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            int edge1 = -1;
            int edge2 = edges[edge].Link;
            if (edges[edge].BlueEdge >= 0 && edge2 >= 0 && edges[edge2].BlueEdge >= 0)
            {
                // A stem in a neutral zone and another zone keeps the other; of two neutral zones, the first.
                bool neutral = (edges[edge].Flags & HintEdge.Neutral) != 0;
                bool neutral2 = (edges[edge2].Flags & HintEdge.Neutral) != 0;
                if (neutral2)
                {
                    edges[edge2].BlueEdge = -1;
                    edges[edge2].Flags = (byte)(edges[edge2].Flags & ~HintEdge.Neutral);
                }
                else if (neutral)
                {
                    edges[edge].BlueEdge = -1;
                    edges[edge].Flags = (byte)(edges[edge].Flags & ~HintEdge.Neutral);
                }
            }

            int blue = edges[edge].BlueEdge;
            if (blue >= 0)
            {
                edge1 = edge;
            }
            else if (edge2 >= 0 && edges[edge2].BlueEdge >= 0)
            {
                blue = edges[edge2].BlueEdge;
                edge1 = edge2;
                edge2 = edge;
            }

            if (edge1 < 0)
            {
                continue;
            }

            edges[edge1].Pos = BlueWidth(blue).Fit;
            edges[edge1].Flags |= HintEdge.Done;
            if (edge2 >= 0 && edges[edge2].BlueEdge < 0)
            {
                AlignLinkedEdge(edges, edge1, edge2);
                edges[edge2].Flags |= HintEdge.Done;
            }

            if (anchor < 0)
            {
                anchor = edge;
            }
        }

        return anchor;
    }

    /// <summary>af_latin_align_linked_edge with light hinting's stem width, the original one.</summary>
    private static void AlignLinkedEdge(HintEdge[] edges, int baseEdge, int stemEdge)
    {
        long distance = edges[stemEdge].Opos - edges[baseEdge].Opos;
        edges[stemEdge].Pos = edges[baseEdge].Pos + distance;
    }

    /// <summary>
    /// The first stem hint_edges places with no anchor: a stem under 1.5 pixels has its centre put by the
    /// pixel grid, a wider one its first edge rounded.
    /// </summary>
    private static void PlaceFirstStem(HintEdge[] edges, int edge, int edge2)
    {
        long originalLength = edges[edge2].Opos - edges[edge].Opos;
        long length = originalLength;
        if (length < 96)
        {
            long originalCenter = edges[edge].Opos + (originalLength >> 1);
            long center = CenterStem(originalCenter, length);
            edges[edge].Pos = center - (length / 2);
            edges[edge2].Pos = edges[edge].Pos + length;
        }
        else
        {
            edges[edge].Pos = FixedMath.PixRound(edges[edge].Opos);
        }
    }

    /// <summary>
    /// hint_edges' rounding of a narrow stem's centre: 32 either way under a pixel, 38 up or 26 down.
    /// </summary>
    private static long CenterStem(long originalCenter, long length)
    {
        long upOffset = length <= 64 ? 32 : 38;
        long downOffset = length <= 64 ? 32 : 26;
        long center = FixedMath.PixRound(originalCenter);
        long error1 = FixedMath.Abs(originalCenter - (center - upOffset));
        long error2 = FixedMath.Abs(originalCenter - (center + downOffset));
        return error1 < error2 ? center - upOffset : center + downOffset;
    }

    /// <summary>A stem hint_edges places after the anchor, keeping its distance from the anchor near.</summary>
    private static void PlaceStem(HintEdge[] edges, int edge, int edge2, int anchor)
    {
        long originalPosition = edges[anchor].Pos + (edges[edge].Opos - edges[anchor].Opos);
        long originalLength = edges[edge2].Opos - edges[edge].Opos;
        long originalCenter = originalPosition + (originalLength >> 1);
        long length = originalLength;
        if ((edges[edge2].Flags & HintEdge.Done) != 0)
        {
            edges[edge].Pos = edges[edge2].Pos - length;
        }
        else if (length < 96)
        {
            long center = CenterStem(originalCenter, length);
            edges[edge].Pos = center - (length / 2);
            edges[edge2].Pos = center + (length / 2);
        }
        else
        {
            long position1 = FixedMath.PixRound(originalPosition);
            long delta1 = FixedMath.Abs(position1 + (length >> 1) - originalCenter);
            long position2 = FixedMath.PixRound(originalPosition + originalLength) - length;
            long delta2 = FixedMath.Abs(position2 + (length >> 1) - originalCenter);
            edges[edge].Pos = delta1 < delta2 ? position1 : position2;
            edges[edge2].Pos = edges[edge].Pos + length;
        }
    }

    /// <summary>
    /// hint_edges' check that an edge hasn't passed the one before it, which puts it back unless its stem would
    /// (almost) disappear.
    /// </summary>
    private static void KeepAfterPrevious(HintEdge[] edges, int edge, bool topToBottom)
    {
        if (edge == 0)
        {
            return;
        }

        long position = edges[edge].Pos;
        long previous = edges[edge - 1].Pos;
        bool passed = topToBottom ? position > previous : position < previous;
        int link = edges[edge].Link;
        if (passed && link >= 0 && FixedMath.Abs(edges[link].Pos - previous) > 16)
        {
            edges[edge].Pos = previous;
        }
    }

    /// <summary>The last pass of hint_edges: serifs follow their stems, and lone edges the edges round them.</summary>
    private static void HintRemainingEdges(AxisHints axis, ref int anchor, bool topToBottom, HintPoint[] points)
    {
        HintEdge[] edges = axis.Edges;
        HintSegment[] segments = axis.Segments;
        int edgeCount = axis.EdgeCount;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            long delta = 1000;
            int serif = edges[edge].EdgeSerif;
            if (serif >= 0)
            {
                delta = edges[serif].Opos - edges[edge].Opos;
                int top;
                int bottom;
                if (delta < 0)
                {
                    delta = -delta;
                    top = edge;
                    bottom = serif;
                }
                else
                {
                    top = serif;
                    bottom = edge;
                }

                if (delta < 64 + 32 && !IsRealSerif(edges, segments, top, bottom, points))
                {
                    continue;
                }
            }

            if (delta < 64 + 16)
            {
                edges[edge].Pos = edges[serif].Pos + (edges[edge].Opos - edges[serif].Opos);
            }
            else if (anchor < 0)
            {
                edges[edge].Pos = FixedMath.PixRound(edges[edge].Opos);
                anchor = edge;
            }
            else
            {
                PlaceBetweenDoneEdges(edges, edgeCount, edge, anchor);
            }

            edges[edge].Flags |= HintEdge.Done;
            KeepAfterPrevious(edges, edge, topToBottom);
            KeepBeforeNext(edges, edgeCount, edge, topToBottom);
        }
    }

    /// <summary>
    /// hint_edges' test of a serif: no edge between it and its stem may have segments overlapping theirs.
    /// </summary>
    /// <remarks>
    /// FreeType compares the points' v, which compute_segments last set, for the vertical segments, the only ones
    /// light hinting finds: their font units along the dimension, x.
    /// </remarks>
    private static bool IsRealSerif(
        HintEdge[] edges,
        HintSegment[] segments,
        int top,
        int bottom,
        HintPoint[] points)
    {
        long minimum = Math.Min(
            EdgeMinimum(edges[top], segments, points),
            EdgeMinimum(edges[bottom], segments, points));
        long maximum = Math.Max(
            EdgeMaximum(edges[top], segments, points),
            EdgeMaximum(edges[bottom], segments, points));
        for (int between = bottom + 1; between < top; between++)
        {
            long betweenMinimum = EdgeMinimum(edges[between], segments, points);
            long betweenMaximum = EdgeMaximum(edges[between], segments, points);
            bool below = betweenMinimum < minimum && betweenMaximum < minimum;
            bool above = betweenMinimum > maximum && betweenMaximum > maximum;
            if (!(below || above))
            {
                return false;
            }
        }

        return true;
    }

    private static long EdgeMinimum(in HintEdge edge, HintSegment[] segments, HintPoint[] points)
    {
        ref HintSegment first = ref segments[edge.First];
        ref HintSegment last = ref segments[edge.Last];
        return Math.Min(
            Math.Min(points[first.First].Fx, points[first.Last].Fx),
            Math.Min(points[last.First].Fx, points[last.Last].Fx));
    }

    private static long EdgeMaximum(in HintEdge edge, HintSegment[] segments, HintPoint[] points)
    {
        ref HintSegment first = ref segments[edge.First];
        ref HintSegment last = ref segments[edge.Last];
        return Math.Max(
            Math.Max(points[first.First].Fx, points[first.Last].Fx),
            Math.Max(points[last.First].Fx, points[last.Last].Fx));
    }

    /// <summary>A lone edge between two placed ones is put in proportion; one with none, by the anchor.</summary>
    private static void PlaceBetweenDoneEdges(HintEdge[] edges, int edgeCount, int edge, int anchor)
    {
        int before = edge - 1;
        while (before >= 0 && (edges[before].Flags & HintEdge.Done) == 0)
        {
            before--;
        }

        int after = edge + 1;
        while (after < edgeCount && (edges[after].Flags & HintEdge.Done) == 0)
        {
            after++;
        }

        ref HintEdge current = ref edges[edge];
        if (before >= 0 && after < edgeCount)
        {
            ref HintEdge beforeEdge = ref edges[before];
            ref HintEdge afterEdge = ref edges[after];
            if (afterEdge.Opos == beforeEdge.Opos)
            {
                current.Pos = beforeEdge.Pos;
            }
            else
            {
                current.Pos = beforeEdge.Pos + FixedMath.MulDiv(
                    current.Opos - beforeEdge.Opos,
                    afterEdge.Pos - beforeEdge.Pos,
                    afterEdge.Opos - beforeEdge.Opos);
            }
        }
        else
        {
            current.Pos = edges[anchor].Pos + ((current.Opos - edges[anchor].Opos + 16) & ~31L);
        }
    }

    /// <summary>
    /// The second check of hint_edges' last pass, which compares the link with the edge before, as FreeType's
    /// does, and needs a link, which no edge this pass places has.
    /// </summary>
    private static void KeepBeforeNext(HintEdge[] edges, int edgeCount, int edge, bool topToBottom)
    {
        if (edge + 1 >= edgeCount || (edges[edge + 1].Flags & HintEdge.Done) == 0)
        {
            return;
        }

        long position = edges[edge].Pos;
        long next = edges[edge + 1].Pos;
        bool passed = topToBottom ? position < next : position > next;
        int link = edges[edge].Link;
        if (passed && link >= 0 && edge > 0 && FixedMath.Abs(edges[link].Pos - edges[edge - 1].Pos) > 16)
        {
            edges[edge].Pos = next;
        }
    }
}
