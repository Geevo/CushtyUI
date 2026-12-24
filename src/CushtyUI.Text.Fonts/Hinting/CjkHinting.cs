// Follows FreeType 2.14.3's src/autofit/afcjk.c, the hinting of a glyph: segments, their links and serifs,
// edges, blue edges and the grid fitting of edges, as light hinting runs them (FreeType License; David Turner,
// Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts;

internal sealed partial class CjkMetrics
{
    // AF_LIGHT_MODE_MAX_HORZ_GAP, AF_LIGHT_MODE_MAX_VERT_GAP and AF_LIGHT_MODE_MAX_DELTA_ABS: how far light mode
    // lets a stem's edges sit from the pixel grid, and how far it moves a stem.
    private const long LightModeMaxHorizontalGap = 9;
    private const long LightModeMaxVerticalGap = 15;
    private const long LightModeMaxDelta = 14;

    // The lower ends of the linked pairs FindSerifs walks, kept so it allocates nothing once grown.
    private int[] _lowerEnds = new int[32];

    /// <summary>
    /// af_cjk_hints_init in light mode: both dimensions are hinted, unlike Latin's light mode, and no stem is
    /// snapped or adjusted (no AF_LATIN_HINTS_* flag is set). AF_SCALER_FLAG_NO_ADVANCE is set, which nothing
    /// after reads.
    /// </summary>
    public override void InitializeHints(GlyphHints hints)
    {
        hints.Rescale(this);
        hints.XScale = Axis[GlyphHints.Horizontal].Scale;
        hints.XDelta = Axis[GlyphHints.Horizontal].Delta;
        hints.YScale = Axis[GlyphHints.Vertical].Scale;
        hints.YDelta = Axis[GlyphHints.Vertical].Delta;
        hints.ScalerFlags |= GlyphHints.NoAdvance;
        hints.OtherFlags = 0;
    }

    /// <summary>af_cjk_hints_apply.</summary>
    public override bool Apply(uint glyph, GlyphHints hints, GlyphOutline outline)
    {
        hints.Reload(outline);
        if (hints.DoHorizontal)
        {
            DetectFeatures(hints, GlyphHints.Horizontal);
            ComputeBlueEdges(hints, GlyphHints.Horizontal);
        }

        if (hints.DoVertical)
        {
            DetectFeatures(hints, GlyphHints.Vertical);
            ComputeBlueEdges(hints, GlyphHints.Vertical);
        }

        for (int dimension = 0; dimension < 2; dimension++)
        {
            bool hinted = dimension == GlyphHints.Horizontal ? hints.DoHorizontal : hints.DoVertical;
            if (!hinted)
            {
                continue;
            }

            HintEdges(hints, dimension);
            AlignEdgePoints(hints, dimension);
            hints.AlignStrongPoints(dimension);
            hints.AlignWeakPoints(dimension);
        }

        hints.Save(outline);
        return true;
    }

    /// <summary>af_cjk_hints_detect_features.</summary>
    private void DetectFeatures(GlyphHints hints, int dimension)
    {
        ComputeSegments(hints, dimension);
        LinkSegments(hints, dimension);
        ComputeEdges(hints, dimension);
    }

    /// <summary>
    /// af_cjk_hints_compute_segments: Latin's segments, then each made round where it has no two on-curve points
    /// in a row. FreeType counts the segments for that second pass before the Latin code finds them, when there
    /// are none (af_glyph_hints_reload has just cleared them), so the pass never runs and the segments keep the
    /// Latin code's roundness; it is kept here as FreeType has it.
    /// </summary>
    private void ComputeSegments(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        int segmentCountBefore = axis.SegmentCount;
        LatinMetrics.ComputeSegments(hints, dimension, UnitsPerEm);
        HintSegment[] segments = axis.Segments;
        HintPoint[] points = hints.Points;
        for (int segment = 0; segment < segmentCountBefore; segment++)
        {
            int point = segments[segment].First;
            int last = segments[segment].Last;
            ushort previous = (ushort)(points[point].Flags & HintPoint.Control);
            segments[segment].Flags &= unchecked((byte)~HintEdge.Round);
            while (point != last)
            {
                point = points[point].Next;
                ushort current = (ushort)(points[point].Flags & HintPoint.Control);
                if (previous == 0 && current == 0)
                {
                    break;
                }

                if (point == last)
                {
                    segments[segment].Flags |= HintEdge.Round;
                }

                previous = current;
            }
        }
    }

    /// <summary>
    /// af_cjk_hints_link_segments: pairs each segment with the nearest opposite one it overlaps enough, then
    /// treats the wider ends some Hanzi strokes have as serifs, or unlinks them.
    /// </summary>
    private void LinkSegments(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintSegment[] segments = axis.Segments;
        int count = axis.SegmentCount;
        Span<HintSegment> used = segments.AsSpan(0, count);
        sbyte majorDirection = axis.MajorDir;
        long lengthThreshold = Constant(8);
        long scale = dimension == GlyphHints.Horizontal ? hints.XScale : hints.YScale;
        long distanceThreshold = FixedMath.DivFix(64 * 3, scale);

        // A first segment goes the major direction and a second one the other way (FreeType's seg1->dir +
        // seg2->dir == 0); the second ones are visited in the same order, those going any other way left out.
        ReadOnlySpan<int> opposites = axis.SegmentsGoing(unchecked((sbyte)-majorDirection));

        // The first's position, extent and best link so far are locals, as writing the second's link can't change
        // them (the second is never the first); its link is written back once all the seconds are seen.
        for (int first = 0; first < used.Length; first++)
        {
            ref HintSegment segment1 = ref used[first];
            if (segment1.Dir != majorDirection)
            {
                continue;
            }

            long position1 = segment1.Pos;
            long minCoord1 = segment1.MinCoord;
            long maxCoord1 = segment1.MaxCoord;
            long score1 = segment1.Score;
            long length1 = segment1.Len;
            int link1 = segment1.Link;
            foreach (int second in opposites)
            {
                // The overlap's ends are taken by masks of the signs of the differences, and the pair is passed
                // over by one test of the three conditions: in this loop the compiler makes Math.Max and Math.Min
                // branches, and those and a branch for each condition mispredicted.
                ref HintSegment segment2 = ref used[second];
                long distance = segment2.Pos - position1;
                long minDifference = minCoord1 - segment2.MinCoord;
                long maxDifference = maxCoord1 - segment2.MaxCoord;
                long min = minCoord1 - (minDifference & (minDifference >> 63));
                long max = maxCoord1 - (maxDifference & ~(maxDifference >> 63));
                long length = max - min;
                if ((second == first) | (distance < 0) | (length < lengthThreshold))
                {
                    continue;
                }

                // Each better link is taken by a mask, all ones where it is better, as a branch on it
                // mispredicted; the second's is written back either way.
                long better1 = -(IsBetterLink(distance, length, score1, length1) ? 1L : 0L);
                score1 ^= (score1 ^ distance) & better1;
                length1 ^= (length1 ^ length) & better1;
                link1 ^= (link1 ^ second) & (int)better1;
                long score2 = segment2.Score;
                long length2 = segment2.Len;
                long better2 = -(IsBetterLink(distance, length, score2, length2) ? 1L : 0L);
                segment2.Score = score2 ^ ((score2 ^ distance) & better2);
                segment2.Len = length2 ^ ((length2 ^ length) & better2);
                segment2.Link ^= (segment2.Link ^ first) & (int)better2;
            }

            segment1.Score = score1;
            segment1.Len = length1;
            segment1.Link = link1;
        }

        FindSerifs(segments, count, distanceThreshold);
        for (int first = 0; first < count; first++)
        {
            int second = segments[first].Link;
            if (second < 0 || segments[second].Link == first)
            {
                continue;
            }

            segments[first].Link = -1;
            if (segments[second].Score < distanceThreshold || segments[first].Score < segments[second].Score * 4)
            {
                segments[first].Serif = segments[second].Link;
            }
        }
    }

    /// <summary>Whether a stem this far across and this long beats the one the segment has.</summary>
    /// <remarks>The tests are put together without a branch, as the link searches take the answer so.</remarks>
    private static bool IsBetterLink(long distance, long length, long score, long linkLength) =>
        (distance * 8 < score * 9) & ((distance * 8 < score * 7) | (linkLength < length));

    /// <summary>
    /// The serif part of af_cjk_hints_link_segments: where a stem (seg1 to link1) lies within a wider one (seg2 to
    /// link2), the wider one's ends become serifs of the stem if the stem is long enough, or else the stem is
    /// unlinked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both segments of a pair FreeType looks at are the lower end of a linked pair (linked both ways, the link
    /// above it): the first is so tested, and the second lies below the first, whose link lies at or below the
    /// second's link. This pass only ever unlinks, so a segment that is such an end at any step was one at the
    /// start: the ends found then, in order, are walked in place of every segment, each tested again as FreeType
    /// tests it, which visits the same pairs in the same order.
    /// </para>
    /// <para>
    /// The segments are a span of the count, and the first segment's position, score and length and its link's
    /// position are locals while the second ones are walked: they change only where the walk ends, unlinking it.
    /// </para>
    /// </remarks>
    private void FindSerifs(HintSegment[] segmentArray, int count, long distanceThreshold)
    {
        Span<HintSegment> segments = segmentArray.AsSpan(0, count);
        if (_lowerEnds.Length < count)
        {
            Array.Resize(ref _lowerEnds, Math.Max(count, _lowerEnds.Length * 2));
        }

        int endCount = 0;
        for (int segment = 0; segment < segments.Length; segment++)
        {
            int link = segments[segment].Link;
            if (link >= 0 && segments[link].Link == segment && segments[link].Pos > segments[segment].Pos)
            {
                _lowerEnds[endCount] = segment;
                endCount++;
            }
        }

        ReadOnlySpan<int> lowerEnds = _lowerEnds.AsSpan(0, endCount);
        foreach (int first in lowerEnds)
        {
            int link1 = segments[first].Link;
            if (link1 < 0 || segments[link1].Link != first || segments[link1].Pos <= segments[first].Pos)
            {
                continue;
            }

            long score1 = segments[first].Score;
            if (score1 >= distanceThreshold)
            {
                continue;
            }

            int position1 = segments[first].Pos;
            int linkPosition1 = segments[link1].Pos;
            long length1 = segments[first].Len;
            foreach (int second in lowerEnds)
            {
                ref readonly HintSegment segment2 = ref segments[second];
                if (segment2.Pos > position1 || first == second)
                {
                    continue;
                }

                int link2 = segment2.Link;
                if (link2 < 0 || segments[link2].Link != second || segments[link2].Pos < linkPosition1)
                {
                    continue;
                }

                if (position1 == segment2.Pos && linkPosition1 == segments[link2].Pos)
                {
                    continue;
                }

                long score2 = segment2.Score;
                if (score2 <= score1 || score1 * 4 <= score2)
                {
                    continue;
                }

                if (length1 >= segment2.Len * 3)
                {
                    foreach (ref HintSegment segment in segments)
                    {
                        int link = segment.Link;
                        if (link == second)
                        {
                            segment.Link = -1;
                            segment.Serif = link1;
                        }
                        else if (link == link2)
                        {
                            segment.Link = -1;
                            segment.Serif = first;
                        }
                    }
                }
                else
                {
                    segments[link1].Link = -1;
                    segments[first].Link = -1;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// af_cjk_hints_compute_edges: gathers segments at about the same position whose links are also close into
    /// edges, sorted by position, and works out each edge's roundness, its stem partner and its serif.
    /// </summary>
    private void ComputeEdges(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintSegment[] segments = axis.Segments;
        int segmentCount = axis.SegmentCount;
        CjkAxis cjkAxis = Axis[dimension];
        axis.EdgeCount = 0;
        long scale = dimension == GlyphHints.Horizontal ? hints.XScale : hints.YScale;
        long threshold = FixedMath.MulFix(cjkAxis.EdgeDistanceThreshold, scale);
        threshold = threshold > 64 / 4 ? FixedMath.DivFix(64 / 4, scale) : cjkAxis.EdgeDistanceThreshold;
        for (int index = 0; index < segmentCount; index++)
        {
            ref HintSegment segment = ref segments[index];
            int found = FindEdge(axis, index, threshold);
            if (found < 0)
            {
                int created = axis.NewEdge(segment.Pos, segment.Dir, topToBottom: false);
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
                ref HintEdge edge = ref axis.Edges[found];
                segment.EdgeNext = edge.First;
                segments[edge.Last].EdgeNext = index;
                edge.Last = index;
            }
        }

        SetEdgeProperties(axis);
    }

    /// <summary>
    /// The nearest edge of the segment's direction within the threshold all of whose segments' links are within
    /// it of the segment's link, if it has one; -1 for none.
    /// </summary>
    /// <remarks>
    /// The edges are in fpos order, as NewEdge keeps them, so those within the threshold are a run, found by a
    /// binary search for the first above the segment less the threshold: the edges before it and after the run
    /// FreeType passes over. The edges and segments are spans of their counts.
    /// </remarks>
    private static int FindEdge(AxisHints axis, int index, long threshold)
    {
        ReadOnlySpan<HintSegment> segments = axis.Segments.AsSpan(0, axis.SegmentCount);
        ReadOnlySpan<HintEdge> edges = axis.Edges.AsSpan(0, axis.EdgeCount);
        ref readonly HintSegment segment = ref segments[index];
        long position = segment.Pos;
        long lowest = position - threshold;
        int start = 0;
        int end = edges.Length;
        while (start < end)
        {
            int middle = (start + end) >> 1;
            if (edges[middle].Fpos <= lowest)
            {
                start = middle + 1;
            }
            else
            {
                end = middle;
            }
        }

        int found = -1;
        long best = 0xFFFF;
        for (int edge = start; edge < edges.Length; edge++)
        {
            long distance = edges[edge].Fpos - position;
            if (distance >= threshold)
            {
                break;
            }

            if (edges[edge].Dir != segment.Dir)
            {
                continue;
            }

            distance = FixedMath.Abs(distance);
            if (distance >= best)
            {
                continue;
            }

            int link = segment.Link;
            if (link >= 0)
            {
                long linkDistance = 0;
                int member = edges[edge].First;
                do
                {
                    int memberLink = segments[member].Link;
                    if (memberLink >= 0)
                    {
                        linkDistance = FixedMath.Abs((long)segments[link].Pos - segments[memberLink].Pos);
                        if (linkDistance >= threshold)
                        {
                            break;
                        }
                    }

                    member = segments[member].EdgeNext;
                }
                while (member != edges[edge].First);
                if (linkDistance >= threshold)
                {
                    continue;
                }
            }

            best = distance;
            found = edge;
        }

        return found;
    }

    /// <summary>
    /// The second half of af_cjk_hints_compute_edges: each segment's edge, then each edge's flags, link and serif.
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
            int roundCount = 0;
            int straightCount = 0;
            int first = current.First;
            int segment = first;
            do
            {
                ref HintSegment item = ref segments[segment];

                // Counted without a branch, which mispredicted often: Round is the flags' lowest bit.
                int isRound = item.Flags & HintEdge.Round;
                roundCount += isRound;
                straightCount += 1 - isRound;

                // Where the segment has a serif, its link is passed over.
                bool isSerif = item.Serif >= 0 && segments[item.Serif].Edge != edge;
                if (item.Link >= 0 || isSerif)
                {
                    int edge2 = isSerif ? current.EdgeSerif : current.Link;
                    int segment2 = isSerif ? item.Serif : item.Link;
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
            if (roundCount > 0 && roundCount >= straightCount)
            {
                current.Flags |= HintEdge.Round;
            }

            if (current.EdgeSerif >= 0 && current.Link >= 0)
            {
                current.EdgeSerif = -1;
            }
        }
    }

    /// <summary>
    /// af_cjk_hints_compute_blue_edges: each edge within half a pixel (or 1/40 em, if less) of an active zone of
    /// its side gets the nearest such zone's reference or overshoot, whichever it is nearer.
    /// </summary>
    private void ComputeBlueEdges(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintEdge[] edges = axis.Edges;
        CjkAxis cjk = Axis[dimension];
        long scale = cjk.Scale;
        long initialDistance = Math.Min(FixedMath.MulFix(UnitsPerEm / 40, scale), 64 / 2);
        for (int index = 0; index < axis.EdgeCount; index++)
        {
            ref HintEdge edge = ref edges[index];
            int bestBlue = -1;
            long bestDistance = initialDistance;
            for (int blueIndex = 0; blueIndex < cjk.BlueCount; blueIndex++)
            {
                ref CjkBlue blue = ref cjk.Blues[blueIndex];
                if ((blue.Flags & CjkBlue.Active) == 0)
                {
                    continue;
                }

                // A top zone takes edges against the major direction, a bottom zone edges along it.
                bool isTopOrRight = (blue.Flags & CjkBlue.Top) != 0;
                bool isMajorDirection = edge.Dir == axis.MajorDir;
                if (isTopOrRight == isMajorDirection)
                {
                    continue;
                }

                long fromReference = FixedMath.Abs(edge.Fpos - blue.Reference.Org);
                bool overshoot = fromReference > FixedMath.Abs(edge.Fpos - blue.Overshoot.Org);
                long compared = overshoot ? blue.Overshoot.Org : blue.Reference.Org;
                long distance = FixedMath.MulFix(FixedMath.Abs(edge.Fpos - compared), scale);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestBlue = (blueIndex * 2) + (overshoot ? 1 : 0);
                }
            }

            if (bestBlue >= 0)
            {
                edge.BlueEdge = bestBlue;
            }
        }
    }

    /// <summary>
    /// af_cjk_hint_edges: edges in blue zones go to the zones, then stems are fitted, edges too close to the stem
    /// before them left; the m symmetry fix; then serifs follow their stems and the rest are interpolated.
    /// </summary>
    private void HintEdges(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintEdge[] edges = axis.Edges;
        int edgeCount = axis.EdgeCount;
        int anchor = AlignBlueEdges(edges, edgeCount, dimension);
        long delta = 0;
        int skipped = 0;
        bool hasLastStem = false;
        long lastStemPosition = 0;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            int edge2 = edges[edge].Link;
            if (edge2 < 0)
            {
                skipped++;
                continue;
            }

            // Where a CJK character has many stems, two close ones would merge; the edges of the second are
            // interpolated at the end instead, so the space between the two stays.
            if (hasLastStem
                && (edges[edge].Pos < lastStemPosition + 64 || edges[edge2].Pos < lastStemPosition + 64))
            {
                skipped++;
                continue;
            }

            if (edges[edge2].BlueEdge >= 0)
            {
                AlignLinkedEdge(edges, edge2, edge);
                edges[edge].Flags |= HintEdge.Done;
                continue;
            }

            if (edge2 < edge)
            {
                AlignLinkedEdge(edges, edge2, edge);
                edges[edge].Flags |= HintEdge.Done;
                hasLastStem = true;
                lastStemPosition = edges[edge].Pos;
                continue;
            }

            if (dimension != GlyphHints.Vertical && anchor < 0)
            {
                delta = HintNormalStem(edges, edge, edge2, 0, GlyphHints.Horizontal);
            }
            else
            {
                HintNormalStem(edges, edge, edge2, delta, dimension);
            }

            anchor = edge;
            edges[edge].Flags |= HintEdge.Done;
            edges[edge2].Flags |= HintEdge.Done;
            hasLastStem = true;
            lastStemPosition = edges[edge2].Pos;
        }

        if (dimension == GlyphHints.Horizontal && (edgeCount == 6 || edgeCount == 12))
        {
            KeepMSymmetric(edges, edgeCount);
        }

        if (skipped == 0)
        {
            return;
        }

        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            int serif = edges[edge].EdgeSerif;
            if (serif >= 0)
            {
                AlignSerifEdge(edges, serif, edge);
                edges[edge].Flags |= HintEdge.Done;
                skipped--;
            }
        }

        if (skipped == 0)
        {
            return;
        }

        InterpolateRemainingEdges(edges, edgeCount);
    }

    /// <summary>
    /// The blue zone pass of af_cjk_hint_edges: each edge, or else its stem partner, in a blue zone is put at the
    /// zone's fitted position, and the other edge of the stem aligned to it. Returns the first such edge, the
    /// anchor, or -1.
    /// </summary>
    private int AlignBlueEdges(HintEdge[] edges, int edgeCount, int dimension)
    {
        int anchor = -1;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

            int blue = edges[edge].BlueEdge;
            int edge1 = -1;
            int edge2 = edges[edge].Link;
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

            edges[edge1].Pos = BlueWidth(dimension, blue).Fit;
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

    /// <summary>
    /// The m symmetry fix of af_cjk_hint_edges: where the six edges of a sans serif m (twelve with serifs) make
    /// three stems evenly spaced, the third stem is moved to keep them so.
    /// </summary>
    private static void KeepMSymmetric(HintEdge[] edges, int edgeCount)
    {
        bool sixEdges = edgeCount == 6;
        int edge1 = sixEdges ? 0 : 1;
        int edge2 = sixEdges ? 2 : 5;
        int edge3 = sixEdges ? 4 : 9;
        long distance1 = edges[edge2].Opos - edges[edge1].Opos;
        long distance2 = edges[edge3].Opos - edges[edge2].Opos;
        long span = FixedMath.Abs(distance1 - distance2);
        bool stems = edges[edge1].Link == edge1 + 1
            && edges[edge2].Link == edge2 + 1
            && edges[edge3].Link == edge3 + 1;
        if (!stems || span >= 8)
        {
            return;
        }

        long delta = edges[edge3].Pos - ((2 * edges[edge2].Pos) - edges[edge1].Pos);
        edges[edge3].Pos -= delta;
        int link = edges[edge3].Link;
        if (link >= 0)
        {
            edges[link].Pos -= delta;
        }

        // The serifs move with the stem.
        if (!sixEdges)
        {
            edges[8].Pos -= delta;
            edges[11].Pos -= delta;
        }

        edges[edge3].Flags |= HintEdge.Done;
        if (link >= 0)
        {
            edges[link].Flags |= HintEdge.Done;
        }
    }

    /// <summary>
    /// The last pass of af_cjk_hint_edges: each edge not yet placed is interpolated between the placed edges
    /// before and after it, or moved with the one there is.
    /// </summary>
    private static void InterpolateRemainingEdges(HintEdge[] edges, int edgeCount)
    {
        for (int edge = 0; edge < edgeCount; edge++)
        {
            if ((edges[edge].Flags & HintEdge.Done) != 0)
            {
                continue;
            }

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

            if (before < 0 && after >= edgeCount)
            {
                continue;
            }

            if (before < 0)
            {
                AlignSerifEdge(edges, after, edge);
            }
            else if (after >= edgeCount)
            {
                AlignSerifEdge(edges, before, edge);
            }
            else if (edges[after].Fpos == edges[before].Fpos)
            {
                edges[edge].Pos = edges[before].Pos;
            }
            else
            {
                edges[edge].Pos = edges[before].Pos + FixedMath.MulDiv(
                    edges[edge].Fpos - edges[before].Fpos,
                    edges[after].Pos - edges[before].Pos,
                    edges[after].Fpos - edges[before].Fpos);
            }
        }
    }

    /// <summary>
    /// af_cjk_align_linked_edge: the stem edge put its original distance from the base edge, which light mode
    /// keeps (af_cjk_compute_stem_width gives back the width it is given without AF_LATIN_HINTS_STEM_ADJUST).
    /// </summary>
    private static void AlignLinkedEdge(HintEdge[] edges, int baseEdge, int stemEdge)
    {
        long distance = edges[stemEdge].Opos - edges[baseEdge].Opos;
        edges[stemEdge].Pos = edges[baseEdge].Pos + distance;
    }

    /// <summary>af_cjk_align_serif_edge: the serif moved as far as its base edge has been.</summary>
    private static void AlignSerifEdge(HintEdge[] edges, int baseEdge, int serif)
    {
        edges[serif].Pos = edges[baseEdge].Pos + (edges[serif].Opos - edges[baseEdge].Opos);
    }

    /// <summary>
    /// af_hint_normal_stem in light mode: the stem, kept its width, moved by <paramref name="anchor"/> and then by
    /// at most 14/64 pixel so its edges fall on the grid where they nearly do. Returns that move.
    /// </summary>
    private static long HintNormalStem(HintEdge[] edges, int edge, int edge2, long anchor, int dimension)
    {
        ref HintEdge first = ref edges[edge];
        ref HintEdge second = ref edges[edge2];
        bool bothRound = (first.Flags & HintEdge.Round) != 0 && (second.Flags & HintEdge.Round) != 0;
        long gap = dimension == GlyphHints.Vertical ? LightModeMaxHorizontalGap : LightModeMaxVerticalGap;
        long threshold = bothRound ? 64 - gap : 64 - (gap / 3);
        long length = second.Opos - first.Opos;
        long center = ((first.Opos + second.Opos) / 2) + anchor;
        long position1 = center - (length / 2);
        long position2 = position1 + length;
        long delta = StemDelta(position1, position2, length, threshold);
        delta = Math.Clamp(delta, -LightModeMaxDelta, LightModeMaxDelta);
        position1 += delta;
        if (first.Opos < second.Opos)
        {
            first.Pos = position1;
            second.Pos = position1 + length;
        }
        else
        {
            first.Pos = position1 + length;
            second.Pos = position1;
        }

        return delta;
    }

    /// <summary>The move af_hint_normal_stem works out for a stem from one position to the other.</summary>
    private static long StemDelta(long position1, long position2, long length, long threshold)
    {
        long down1 = position1 - FixedMath.PixFloor(position1);
        long down2 = position2 - FixedMath.PixFloor(position2);
        long up1 = 64 - down1;
        long up2 = 64 - down2;
        if (down1 == 0 || down2 == 0)
        {
            return 0;
        }

        if (length <= threshold)
        {
            if (down2 >= length)
            {
                return 0;
            }

            return up1 <= down2 ? up1 : -down2;
        }

        if (threshold < 64 && (down1 >= threshold || up1 >= threshold || down2 >= threshold || up2 >= threshold))
        {
            return 0;
        }

        long offset = length & 63;
        if (offset < 32)
        {
            if (up1 <= offset || down2 <= offset)
            {
                return 0;
            }
        }
        else
        {
            offset = 64 - threshold;
        }

        down1 = threshold - up1;
        up1 -= offset;
        up2 = threshold - down2;
        down2 -= offset;
        if (down1 <= up1)
        {
            up1 = -down1;
        }

        if (down2 <= up2)
        {
            up2 = -down2;
        }

        return FixedMath.Abs(up1) <= FixedMath.Abs(up2) ? up1 : up2;
    }

    /// <summary>
    /// af_cjk_align_edge_points without snapping, as light mode has it: each segment's points moved as far as
    /// its edge has.
    /// </summary>
    private static void AlignEdgePoints(GlyphHints hints, int dimension)
    {
        AxisHints axis = hints.Axis[dimension];
        HintSegment[] segments = axis.Segments;
        HintEdge[] edges = axis.Edges;
        HintPoint[] points = hints.Points;
        for (int edge = 0; edge < axis.EdgeCount; edge++)
        {
            long delta = edges[edge].Pos - edges[edge].Opos;
            int segment = edges[edge].First;
            do
            {
                int point = segments[segment].First;
                for (; ; )
                {
                    if (dimension == GlyphHints.Horizontal)
                    {
                        points[point].X += delta;
                        points[point].Flags |= HintPoint.TouchX;
                    }
                    else
                    {
                        points[point].Y += delta;
                        points[point].Flags |= HintPoint.TouchY;
                    }

                    if (point == segments[segment].Last)
                    {
                        break;
                    }

                    point = points[point].Next;
                }

                segment = segments[segment].EdgeNext;
            }
            while (segment != edges[edge].First);
        }
    }
}
