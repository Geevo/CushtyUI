// Follows FreeType 2.14.3's src/autofit/afhints.c and afhints.h, with FT_Outline_Get_Orientation from
// src/base/ftoutln.c (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace CushtyUI.Text.Fonts;

/// <summary>AF_Direction: which way an outline's vector points, NONE where it is neither near enough.</summary>
internal static class HintDirection
{
    public const sbyte None = 4;
    public const sbyte Right = 1;
    public const sbyte Left = -1;
    public const sbyte Up = 2;
    public const sbyte Down = -2;

    /// <summary>
    /// The direction of each quarter ComputeDirections finds a vector in, by (dy >= dx) * 2 + (dy >= -dx), then
    /// None four times, for a vector in any quarter that is too near the diagonal.
    /// </summary>
    public static ReadOnlySpan<sbyte> QuarterDirections => [Down, Right, Left, Up, None, None, None, None];
}

/// <summary>AF_PointRec: a point of the outline being hinted. Next and Prev index the contour's points.</summary>
internal struct HintPoint
{
    public const ushort Conic = 1 << 0;
    public const ushort Cubic = 1 << 1;
    public const ushort Control = Conic | Cubic;
    public const ushort TouchX = 1 << 2;
    public const ushort TouchY = 1 << 3;
    public const ushort WeakInterpolation = 1 << 4;
    public const ushort Near = 1 << 5;

    // The fields the outline walks read most come first, and the record is 64 bytes, so a point is one cache line
    // and an index into the points a shift.
    public ushort Flags;
    public sbyte InDir;
    public sbyte OutDir;
    public short Fx;
    public short Fy;
    public int Next;
    public int Prev;
    public long Ox;
    public long Oy;
    public long X;
    public long Y;
    // FreeType's u and v, here only the links ComputeDirections leaves for MarkWeakPoints: the passes that
    // FreeType gives them coordinates for read the coordinates in place, through an IHintDimension.
    public long ScratchU;
    public long ScratchV;
}

/// <summary>
/// A point's coordinates in one dimension, for the passes compiled once for each, which read them in place where
/// FreeType copies them into u and v first: its font units across the dimension (u while segments are found) and
/// along it (v then), and its hinted and original positions (u and v while weak points are interpolated).
/// </summary>
internal interface IHintDimension
{
    static abstract int Across(in HintPoint point);

    static abstract int Along(in HintPoint point);

    static abstract ref long Hinted(ref HintPoint point);

    static abstract long Original(in HintPoint point);
}

/// <summary>The horizontal dimension: x is hinted, segments run up and down.</summary>
internal struct HorizontalDimension : IHintDimension
{
    public static int Across(in HintPoint point) => point.Fx;

    public static int Along(in HintPoint point) => point.Fy;

    public static ref long Hinted(ref HintPoint point) => ref point.X;

    public static long Original(in HintPoint point) => point.Ox;
}

/// <summary>The vertical dimension: y is hinted, segments run left and right.</summary>
internal struct VerticalDimension : IHintDimension
{
    public static int Across(in HintPoint point) => point.Fy;

    public static int Along(in HintPoint point) => point.Fx;

    public static ref long Hinted(ref HintPoint point) => ref point.Y;

    public static long Original(in HintPoint point) => point.Oy;
}

/// <summary>AF_SegmentRec: a run of points along one direction. -1 stands for a null link.</summary>
internal struct HintSegment
{
    public byte Flags;
    public sbyte Dir;
    public short Pos;
    public short Delta;
    public short MinCoord;
    public short MaxCoord;
    public short Height;
    public int Edge;
    public int EdgeNext;
    public int Link;
    public int Serif;
    public long Score;
    public long Len;
    public int First;
    public int Last;
}

/// <summary>AF_EdgeRec: segments at one position, to be moved together. -1 stands for a null link.</summary>
internal struct HintEdge
{
    public const byte Normal = 0;
    public const byte Round = 1 << 0;
    public const byte Serif = 1 << 1;
    public const byte Done = 1 << 2;
    public const byte Neutral = 1 << 3;
    public const byte NoBlue = 1 << 4;

    public short Fpos;
    public long Opos;
    public long Pos;
    public byte Flags;
    public sbyte Dir;
    public long Scale;

    /// <summary>The blue zone width the edge is aligned to, as StyleMetrics.BlueWidth indexes it, or -1.</summary>
    public int BlueEdge;
    public int Link;
    public int EdgeSerif;
    public int Score;
    public int First;
    public int Last;
}

/// <summary>AF_WidthRec: a width or position in font units, scaled, and fitted.</summary>
internal struct HintWidth
{
    public long Org;
    public long Cur;
    public long Fit;
}

/// <summary>AF_AxisHintsRec: the segments and edges of one dimension.</summary>
internal sealed class AxisHints
{
    public HintSegment[] Segments = new HintSegment[32];
    public int SegmentCount;
    public HintEdge[] Edges = new HintEdge[16];
    public int EdgeCount;
    public sbyte MajorDir;

    // What SegmentsGoing gives, kept so it allocates nothing once grown.
    private int[] _segmentsGoing = new int[32];

    /// <summary>
    /// The indices of the segments going <paramref name="direction"/>, in order. The link searches pair a segment
    /// only with one going the other way, so they look at these alone: the same pairs in the same order, without
    /// the ones they would pass over.
    /// </summary>
    public ReadOnlySpan<int> SegmentsGoing(sbyte direction)
    {
        ReadOnlySpan<HintSegment> segments = Segments.AsSpan(0, SegmentCount);
        if (_segmentsGoing.Length < segments.Length)
        {
            Array.Resize(ref _segmentsGoing, Math.Max(segments.Length, _segmentsGoing.Length * 2));
        }

        // Each index is written and kept by counting it only where it goes that way, as a branch on the
        // direction mispredicted; the indices have room for every segment.
        Span<int> indices = _segmentsGoing;
        int found = 0;
        for (int segment = 0; segment < segments.Length; segment++)
        {
            indices[found] = segment;
            found += segments[segment].Dir == direction ? 1 : 0;
        }

        return indices[..found];
    }

    /// <summary>af_axis_hints_new_segment: the index of a new segment, its fields left as they were.</summary>
    public int NewSegment()
    {
        if (SegmentCount >= Segments.Length)
        {
            Array.Resize(ref Segments, Segments.Length * 2);
        }

        return SegmentCount++;
    }

    /// <summary>
    /// af_axis_hints_new_edge: a new edge at its place in fpos order (descending for top to bottom hinting), the
    /// edges after it moved up one. Its fields are left as the moved edge's.
    /// </summary>
    /// <remarks>
    /// The place is found first, then the edges after it are moved up one from the end, each as four 16-byte
    /// quarters of a slice of the edge and the one after it, checked once: assigned, each 64-byte edge went through
    /// a copy on the stack, as the compiler can't tell that two edges of one array don't overlap, and a single copy
    /// of them all by Span.CopyTo cost more in its call than it saved. An edge is four quarters; were it not, they
    /// would be assigned.
    /// </remarks>
    public int NewEdge(int fpos, sbyte direction, bool topToBottom)
    {
        if (EdgeCount >= Edges.Length)
        {
            Array.Resize(ref Edges, Edges.Length * 2);
        }

        Span<HintEdge> edges = Edges.AsSpan(0, EdgeCount + 1);
        bool majorDirection = direction == MajorDir;
        int edge = EdgeCount;
        if (topToBottom)
        {
            while (edge > 0)
            {
                int before = edges[edge - 1].Fpos;
                if (before > fpos || (before == fpos && majorDirection))
                {
                    break;
                }

                edge--;
            }
        }
        else
        {
            while (edge > 0)
            {
                int before = edges[edge - 1].Fpos;
                if (before < fpos || (before == fpos && majorDirection))
                {
                    break;
                }

                edge--;
            }
        }

        Span<Vector128<byte>> quarters = MemoryMarshal.Cast<HintEdge, Vector128<byte>>(edges);
        if (quarters.Length == 4 * edges.Length)
        {
            for (int moved = EdgeCount; moved > edge; moved--)
            {
                Span<Vector128<byte>> pair = quarters.Slice(4 * (moved - 1), 8);
                pair[7] = pair[3];
                pair[6] = pair[2];
                pair[5] = pair[1];
                pair[4] = pair[0];
            }
        }
        else
        {
            for (int moved = EdgeCount; moved > edge; moved--)
            {
                edges[moved] = edges[moved - 1];
            }
        }

        EdgeCount++;
        return edge;
    }
}

/// <summary>
/// AF_GlyphHintsRec: one glyph's points, contours and both axes' segments and edges while it is hinted.
/// </summary>
internal sealed class GlyphHints
{
    public const int Horizontal = 0;
    public const int Vertical = 1;

    /// <summary>AF_SCALER_FLAG_NO_HORIZONTAL.</summary>
    public const uint NoHorizontal = 1;

    /// <summary>AF_SCALER_FLAG_NO_VERTICAL.</summary>
    public const uint NoVertical = 2;

    /// <summary>AF_SCALER_FLAG_NO_ADVANCE.</summary>
    public const uint NoAdvance = 4;

    public long XScale;
    public long XDelta;
    public long YScale;
    public long YDelta;

    public HintPoint[] Points = new HintPoint[128];
    public int PointCount;

    /// <summary>Each contour's first point.</summary>
    public int[] Contours = new int[16];
    public long[] ContourYMinima = new long[16];
    public long[] ContourYMaxima = new long[16];
    public int ContourCount;

    public readonly AxisHints[] Axis = [new AxisHints(), new AxisHints()];

    public uint ScalerFlags;
    public uint OtherFlags;
    public StyleMetrics? Metrics;

    public bool DoHorizontal => (ScalerFlags & NoHorizontal) == 0;

    public bool DoVertical => (ScalerFlags & NoVertical) == 0;

    /// <summary>af_glyph_hints_rescale.</summary>
    /// <remarks>The metrics are written only where they change, which leaves out a write barrier a glyph.</remarks>
    public void Rescale(StyleMetrics metrics)
    {
        if (!ReferenceEquals(Metrics, metrics))
        {
            Metrics = metrics;
        }

        ScalerFlags = metrics.Scaler.Flags;
    }

    /// <summary>
    /// af_glyph_hints_reload: takes in the outline (in font units), scaling its points and working out their
    /// directions and which are weak.
    /// </summary>
    public void Reload(GlyphOutline outline)
    {
        PointCount = 0;
        ContourCount = 0;
        Axis[0].SegmentCount = 0;
        Axis[0].EdgeCount = 0;
        Axis[1].SegmentCount = 0;
        Axis[1].EdgeCount = 0;
        if (Contours.Length < outline.ContourCount)
        {
            int size = Math.Max(outline.ContourCount, Contours.Length * 2);
            Array.Resize(ref Contours, size);
            Array.Resize(ref ContourYMinima, size);
            Array.Resize(ref ContourYMaxima, size);
        }

        if (Points.Length < outline.PointCount + 2)
        {
            Array.Resize(ref Points, Math.Max(outline.PointCount + 2, Points.Length * 2));
        }

        PointCount = outline.PointCount;
        ContourCount = outline.ContourCount;
        Axis[Horizontal].MajorDir = HintDirection.Up;
        Axis[Vertical].MajorDir = HintDirection.Left;
        int orientation = Orientation(outline);
        if (orientation == OrientationPostScript)
        {
            Axis[Horizontal].MajorDir = HintDirection.Down;
            Axis[Vertical].MajorDir = HintDirection.Right;
        }

        if (PointCount == 0)
        {
            return;
        }

        Span<HintPoint> points = Points.AsSpan(0, PointCount);
        int unitsPerEm = Metrics!.Globals.Font.UnitsPerEm;
        int nearLimit = 20 * unitsPerEm / 2048;
        LinkPoints(outline, nearLimit);
        for (int contour = 0, index = 0; contour < ContourCount; contour++)
        {
            Contours[contour] = index;
            index = (ushort)outline.ContourEnds[contour] + 1;
        }

        ComputeDirections(nearLimit);
        MarkWeakPoints(points);
    }

    /// <summary>The flags of a point by its tag's low two bits: conic, on, cubic, and the reserved one as on.</summary>
    private static ReadOnlySpan<byte> TagFlags => [(byte)HintPoint.Conic, 0, (byte)HintPoint.Cubic, 0];

    /// <summary>
    /// The first loop of af_glyph_hints_reload: each point's font units, scaled position and flags, the points
    /// linked round their contours, and a point marked near where the step from it to the next is short.
    /// </summary>
    /// <remarks>
    /// The outline's arrays and the points are spans of the point count. The point before is kept as a reference,
    /// the one the loop was last at or the contour's last, whose index is a contour end as FreeType reads it, an
    /// unsigned short, checked where its font units are read; those units are kept in locals, which the loop
    /// needn't read back from the point.
    /// </remarks>
    private void LinkPoints(GlyphOutline outline, int nearLimit)
    {
        int count = PointCount;
        Span<HintPoint> points = Points.AsSpan(0, count);
        ReadOnlySpan<long> xs = outline.X.AsSpan(0, count);
        ReadOnlySpan<long> ys = outline.Y.AsSpan(0, count);
        ReadOnlySpan<byte> tags = outline.Tags.AsSpan(0, count);
        ReadOnlySpan<int> ends = outline.ContourEnds.AsSpan(0, outline.ContourCount);
        long xScale = XScale;
        long xDelta = XDelta;
        long yScale = YScale;
        long yDelta = YDelta;
        int contourIndex = 0;
        int end = (ushort)ends[0];
        int previous = end;
        short previousX = unchecked((short)xs[end]);
        short previousY = unchecked((short)ys[end]);
        ref HintPoint before = ref points[end];
        for (int point = 0; point < points.Length; point++)
        {
            ref HintPoint current = ref points[point];
            long x = xs[point];
            long y = ys[point];
            short unitsX = unchecked((short)x);
            short unitsY = unchecked((short)y);
            long scaledX = unchecked(FixedMath.MulFix(x, xScale) + xDelta);
            long scaledY = unchecked(FixedMath.MulFix(y, yScale) + yDelta);
            current.InDir = HintDirection.None;
            current.OutDir = HintDirection.None;
            current.Fx = unitsX;
            current.Fy = unitsY;
            current.Ox = scaledX;
            current.X = scaledX;
            current.Oy = scaledY;
            current.Y = scaledY;
            current.Flags = TagFlags[tags[point] & 3];
            int outX = unitsX - previousX;
            int outY = unitsY - previousY;
            if (FixedMath.Abs(outX) + FixedMath.Abs(outY) < nearLimit)
            {
                before.Flags |= HintPoint.Near;
            }

            current.Prev = previous;
            before.Next = point;
            before = ref current;
            previous = point;
            previousX = unitsX;
            previousY = unitsY;
            if (point == end && ++contourIndex < ends.Length)
            {
                end = (ushort)ends[contourIndex];
                previous = end;
                previousX = unchecked((short)xs[end]);
                previousY = unchecked((short)ys[end]);
                before = ref points[end];
            }
        }
    }

    /// <summary>
    /// The second loop of af_glyph_hints_reload: each contour's in and out directions, near points marked weak, and
    /// links (in u and v) past the points whose segment is too short to have a direction.
    /// </summary>
    /// <remarks>
    /// FreeType adds up each step's difference until the run from the last point with a direction is long enough;
    /// the sum is the run's end less its start, which is what is taken here, in an int, as font units are shorts.
    /// The points are kept as references where the walk is at them, so each is indexed once.
    /// </remarks>
    private void ComputeDirections(int nearLimit)
    {
        Span<HintPoint> points = Points;
        int nearLimit2 = (2 * nearLimit) - 1;
        foreach (int contourFirst in Contours.AsSpan(0, ContourCount))
        {
            // Back from the contour's first point while the step to it is short: the first point with a direction.
            int first = contourFirst;
            ref HintPoint firstPoint = ref points[first];
            int previous = firstPoint.Prev;
            while (previous != contourFirst)
            {
                ref HintPoint previousPoint = ref points[previous];
                int stepX = firstPoint.Fx - previousPoint.Fx;
                int stepY = firstPoint.Fy - previousPoint.Fy;
                if (FixedMath.Abs(stepX) + FixedMath.Abs(stepY) >= nearLimit2)
                {
                    break;
                }

                first = previous;
                firstPoint = ref previousPoint;
                previous = previousPoint.Prev;
            }

            int current = first;
            ref HintPoint currentPoint = ref firstPoint;
            currentPoint.ScratchU = 0;
            currentPoint.ScratchV = 0;
            int next = first;
            do
            {
                next = points[next].Next;
                ref HintPoint nextPoint = ref points[next];
                int outX = nextPoint.Fx - currentPoint.Fx;
                int outY = nextPoint.Fy - currentPoint.Fy;
                int lengthX = FixedMath.Abs(outX);
                int lengthY = FixedMath.Abs(outY);
                if (lengthX + lengthY < nearLimit)
                {
                    nextPoint.Flags |= HintPoint.WeakInterpolation;
                    continue;
                }

                long forward = next - current;
                currentPoint.ScratchU = forward;
                nextPoint.ScratchV = -forward;
                // af_direction_compute: the vector's quarter is looked up from two comparisons, and it has no
                // direction where its long arm is not over 14 times its short. Each comparison is a 0 or a 1 put
                // together by shifts, and the long and short arm are taken by a mask of the sign of their
                // difference, so nothing branches on which way the outline turns; the index's mask says it is
                // under 8, which leaves out the bounds check.
                int aboveDiagonal = outY >= outX ? 1 : 0;
                int aboveAntidiagonal = outY >= -outX ? 1 : 0;
                int swap = (lengthX - lengthY) & ((lengthX - lengthY) >> 31);
                int longArm = lengthX - swap;
                int shortArm = lengthY + swap;
                int none = longArm <= 14 * shortArm ? 1 : 0;
                int quarter = ((none << 2) | (aboveDiagonal << 1) | aboveAntidiagonal) & 7;
                sbyte outDirection = HintDirection.QuarterDirections[quarter];
                currentPoint.OutDir = outDirection;
                for (current = currentPoint.Next; current != next; current = currentPoint.Next)
                {
                    currentPoint = ref points[current];
                    currentPoint.InDir = outDirection;
                    currentPoint.OutDir = outDirection;
                }

                currentPoint = ref nextPoint;
                nextPoint.InDir = outDirection;
                long backToFirst = first - current;
                nextPoint.ScratchU = backToFirst;
                firstPoint.ScratchV = -backToFirst;
            }
            while (next != first);
        }
    }

    private static void MarkWeakPoints(Span<HintPoint> points)
    {
        // Each pass tests a point once where FreeType's tests branch twice or three times, as each of those
        // branches mispredicted: the three tests of the first are put together without a branch, and in the
        // second a point already weak and a control point, made weak, are told apart from the rest at once.
        for (int point = 0; point < points.Length; point++)
        {
            ref HintPoint current = ref points[point];
            bool notWeak = (current.Flags & HintPoint.WeakInterpolation) == 0;
            if (notWeak & current.InDir == HintDirection.None & current.OutDir == HintDirection.None)
            {
                int nextU = point + (int)current.ScratchU;
                int previousV = point + (int)current.ScratchV;
                long inX = current.Fx - points[previousV].Fx;
                long inY = current.Fy - points[previousV].Fy;
                long outX = points[nextU].Fx - current.Fx;
                long outY = points[nextU].Fy - current.Fy;
                if ((inX ^ outX) >= 0 && (inY ^ outY) >= 0)
                {
                    current.Flags |= HintPoint.WeakInterpolation;
                    long forward = nextU - previousV;
                    points[previousV].ScratchU = forward;
                    points[nextU].ScratchV = -forward;
                }
            }
        }

        for (int point = 0; point < points.Length; point++)
        {
            ref HintPoint current = ref points[point];
            ushort flags = current.Flags;
            if ((flags & (HintPoint.WeakInterpolation | HintPoint.Control)) != 0)
            {
                current.Flags = (ushort)(flags | HintPoint.WeakInterpolation);
                continue;
            }

            bool weak = false;
            if (current.OutDir == current.InDir)
            {
                if (current.OutDir != HintDirection.None)
                {
                    weak = true;
                }
                else
                {
                    int nextU = point + (int)current.ScratchU;
                    int previousV = point + (int)current.ScratchV;
                    // ft_corner_is_flat: whether the in and out vectors make a nearly straight line. Each length
                    // is FT_HYPOT, alpha max plus beta min with alpha 1 and beta 3/8. The greater and lesser arm are
                    // taken by a mask of the sign of their difference, as a branch here mispredicts, and inside this
                    // loop the compiler makes Math.Max and Math.Min branches.
                    long inX = current.Fx - points[previousV].Fx;
                    long inY = current.Fy - points[previousV].Fy;
                    long outX = points[nextU].Fx - current.Fx;
                    long outY = points[nextU].Fy - current.Fy;
                    long inArmX = FixedMath.Abs(inX);
                    long inArmY = FixedMath.Abs(inY);
                    long outArmX = FixedMath.Abs(outX);
                    long outArmY = FixedMath.Abs(outY);
                    long sumArmX = FixedMath.Abs(inX + outX);
                    long sumArmY = FixedMath.Abs(inY + outY);
                    long inSwap = (inArmX - inArmY) & ((inArmX - inArmY) >> 63);
                    long outSwap = (outArmX - outArmY) & ((outArmX - outArmY) >> 63);
                    long sumSwap = (sumArmX - sumArmY) & ((sumArmX - sumArmY) >> 63);
                    long lengthIn = inArmX - inSwap + ((3 * (inArmY + inSwap)) >> 3);
                    long lengthOut = outArmX - outSwap + ((3 * (outArmY + outSwap)) >> 3);
                    long lengthSum = sumArmX - sumSwap + ((3 * (sumArmY + sumSwap)) >> 3);
                    bool flat = lengthIn + lengthOut - lengthSum < (lengthSum >> 4);
                    if (flat)
                    {
                        long forward = nextU - previousV;
                        points[previousV].ScratchU = forward;
                        points[nextU].ScratchV = -forward;
                        weak = true;
                    }
                }
            }
            else if (current.InDir == -current.OutDir)
            {
                weak = true;
            }

            if (weak)
            {
                current.Flags |= HintPoint.WeakInterpolation;
            }
        }
    }

    private const int OrientationTrueType = 0;
    private const int OrientationPostScript = 1;
    private const int OrientationNone = 2;

    /// <summary>FT_Outline_Get_Orientation: which way the outline's polygon of control points winds.</summary>
    private static int Orientation(GlyphOutline outline)
    {
        if (outline.PointCount <= 0)
        {
            return OrientationTrueType;
        }

        outline.GetControlBox(out long xMin, out long yMin, out long xMax, out long yMax);
        if (xMin == xMax || yMin == yMax)
        {
            return OrientationNone;
        }

        if (xMin < -0x1000000L || yMin < -0x1000000L || xMax > 0x1000000L || yMax > 0x1000000L)
        {
            return OrientationNone;
        }

        int xShift = Math.Max(FixedMath.Msb(unchecked((uint)(FixedMath.Abs(xMax) | FixedMath.Abs(xMin)))) - 14, 0);
        int yShift = Math.Max(FixedMath.Msb(unchecked((uint)(yMax - yMin))) - 14, 0);
        long area = 0;
        int last = -1;
        ReadOnlySpan<long> xs = outline.X;
        ReadOnlySpan<long> ys = outline.Y;
        ReadOnlySpan<int> ends = outline.ContourEnds.AsSpan(0, outline.ContourCount);
        foreach (int end in ends)
        {
            int first = last + 1;
            last = (ushort)end;
            long previousX = xs[last] >> xShift;
            long previousY = ys[last] >> yShift;
            for (int point = first; point <= last; point++)
            {
                long currentX = xs[point] >> xShift;
                long currentY = ys[point] >> yShift;
                area = unchecked(area + ((currentY - previousY) * (currentX + previousX)));
                previousX = currentX;
                previousY = currentY;
            }
        }

        if (area > 0)
        {
            return OrientationPostScript;
        }

        return area < 0 ? OrientationTrueType : OrientationNone;
    }

    /// <summary>The plain tag of a point by its flags' low two bits: on, conic, cubic, and conic for both.</summary>
    private static ReadOnlySpan<byte> SavedTags =>
        [GlyphOutline.TagOn, GlyphOutline.TagConic, GlyphOutline.TagCubic, GlyphOutline.TagConic];

    /// <summary>af_glyph_hints_save: writes the hinted points back, with plain tags.</summary>
    public void Save(GlyphOutline outline)
    {
        ReadOnlySpan<HintPoint> points = Points.AsSpan(0, PointCount);
        Span<long> xs = outline.X.AsSpan(0, points.Length);
        Span<long> ys = outline.Y.AsSpan(0, points.Length);
        Span<byte> tags = outline.Tags.AsSpan(0, points.Length);
        for (int point = 0; point < points.Length; point++)
        {
            ref readonly HintPoint current = ref points[point];
            xs[point] = current.X;
            ys[point] = current.Y;
            tags[point] = SavedTags[current.Flags & HintPoint.Control];
        }
    }

    /// <summary>af_glyph_hints_align_edge_points: moves each segment's points to its edge.</summary>
    public void AlignEdgePoints(int dimension)
    {
        AxisHints axis = Axis[dimension];
        ReadOnlySpan<HintSegment> segments = axis.Segments.AsSpan(0, axis.SegmentCount);
        ReadOnlySpan<HintEdge> edges = axis.Edges.AsSpan(0, axis.EdgeCount);
        Span<HintPoint> points = Points.AsSpan(0, PointCount);
        bool horizontal = dimension == Horizontal;
        foreach (ref readonly HintSegment segment in segments)
        {
            if (segment.Edge < 0)
            {
                continue;
            }

            long position = edges[segment.Edge].Pos;
            int last = segment.Last;
            int point = segment.First;
            for (; ; )
            {
                ref HintPoint current = ref points[point];
                if (horizontal)
                {
                    current.X = position;
                    current.Flags |= HintPoint.TouchX;
                }
                else
                {
                    current.Y = position;
                    current.Flags |= HintPoint.TouchY;
                }

                if (point == last)
                {
                    break;
                }

                point = current.Next;
            }
        }
    }

    /// <summary>af_glyph_hints_align_strong_points: places each strong point between the edges round it.</summary>
    /// <remarks>
    /// A loop for each dimension, with the edge search inlined as FreeType's is, and the edges a span of the edge
    /// count, so the search's reads of the first, the last and the ones it walks are checked against that.
    /// </remarks>
    public void AlignStrongPoints(int dimension)
    {
        AxisHints axis = Axis[dimension];
        Span<HintEdge> edges = axis.Edges.AsSpan(0, axis.EdgeCount);
        if (edges.IsEmpty)
        {
            return;
        }

        const ushort TouchedOrWeakY = HintPoint.TouchY | HintPoint.WeakInterpolation;
        const ushort TouchedOrWeakX = HintPoint.TouchX | HintPoint.WeakInterpolation;
        if (dimension == Vertical)
        {
            foreach (ref HintPoint current in Points.AsSpan(0, PointCount))
            {
                if ((current.Flags & TouchedOrWeakY) == 0)
                {
                    current.Flags |= HintPoint.TouchY;
                    current.Y = PlaceStrongPoint(edges, current.Fy, current.Oy);
                }
            }
        }
        else
        {
            foreach (ref HintPoint current in Points.AsSpan(0, PointCount))
            {
                if ((current.Flags & TouchedOrWeakX) == 0)
                {
                    current.Flags |= HintPoint.TouchX;
                    current.X = PlaceStrongPoint(edges, current.Fx, current.Ox);
                }
            }
        }
    }

    private static long PlaceStrongPoint(Span<HintEdge> edges, long position, long original)
    {
        long unscaled = position;
        if (edges[0].Fpos - position >= 0)
        {
            return edges[0].Pos - (edges[0].Opos - original);
        }

        ref HintEdge lastEdge = ref edges[^1];
        if (position - lastEdge.Fpos >= 0)
        {
            return lastEdge.Pos + (original - lastEdge.Opos);
        }

        int min = 0;
        int max = edges.Length;
        if (max <= 8)
        {
            int index = 0;
            for (; index < max; index++)
            {
                if (edges[index].Fpos >= position)
                {
                    break;
                }
            }

            if (edges[index].Fpos == position)
            {
                return edges[index].Pos;
            }

            min = index;
        }
        else
        {
            while (min < max)
            {
                int middle = (max + min) >> 1;
                long fpos = edges[middle].Fpos;
                if (position < fpos)
                {
                    max = middle;
                }
                else if (position > fpos)
                {
                    min = middle + 1;
                }
                else
                {
                    return edges[middle].Pos;
                }
            }
        }

        ref HintEdge before = ref edges[min - 1];
        ref HintEdge after = ref edges[min];
        if (before.Scale == 0)
        {
            before.Scale = FixedMath.DivFix(after.Pos - before.Pos, after.Fpos - before.Fpos);
        }

        return before.Pos + FixedMath.MulFix(unscaled - before.Fpos, before.Scale);
    }

    /// <summary>af_iup_shift: the points of a contour with one touched point moved as far as it was.</summary>
    /// <remarks>
    /// The runs either side of the reference are sliced once, which leaves no bounds check in the loops.
    /// </remarks>
    private static void Shift<TDimension>(Span<HintPoint> points, int first, int last, int reference)
        where TDimension : struct, IHintDimension
    {
        long delta = TDimension.Hinted(ref points[reference]) - TDimension.Original(points[reference]);
        if (delta == 0)
        {
            return;
        }

        foreach (ref HintPoint point in points[first..reference])
        {
            TDimension.Hinted(ref point) = TDimension.Original(point) + delta;
        }

        foreach (ref HintPoint point in points[(reference + 1)..(last + 1)])
        {
            TDimension.Hinted(ref point) = TDimension.Original(point) + delta;
        }
    }

    /// <summary>
    /// af_iup_interp: the points from <paramref name="first"/> to <paramref name="last"/> placed between two
    /// touched points, as their original positions are between the touched points' original positions.
    /// </summary>
    /// <remarks>
    /// The run is sliced once, which leaves no bounds check in the loop, and, as in FreeType, a loop is written for
    /// a flat run and one for a scaled one, so neither asks which it is at each point.
    /// </remarks>
    private static void Interpolate<TDimension>(
        Span<HintPoint> points,
        int first,
        int last,
        int reference1,
        int reference2)
        where TDimension : struct, IHintDimension
    {
        if (first > last)
        {
            return;
        }

        if (TDimension.Original(points[reference1]) > TDimension.Original(points[reference2]))
        {
            (reference1, reference2) = (reference2, reference1);
        }

        long v1 = TDimension.Original(points[reference1]);
        long v2 = TDimension.Original(points[reference2]);
        long u1 = TDimension.Hinted(ref points[reference1]);
        long u2 = TDimension.Hinted(ref points[reference2]);
        long delta1 = u1 - v1;
        long delta2 = u2 - v2;
        Span<HintPoint> run = points[first..(last + 1)];
        if (u1 == u2 || v1 == v2)
        {
            foreach (ref HintPoint point in run)
            {
                long position = TDimension.Original(point);
                if (position <= v1)
                {
                    position += delta1;
                }
                else if (position >= v2)
                {
                    position += delta2;
                }
                else
                {
                    position = u1;
                }

                TDimension.Hinted(ref point) = position;
            }

            return;
        }

        long scale = FixedMath.DivFix(u2 - u1, v2 - v1);
        foreach (ref HintPoint point in run)
        {
            long position = TDimension.Original(point);
            if (position <= v1)
            {
                position += delta1;
            }
            else if (position >= v2)
            {
                position += delta2;
            }
            else
            {
                position = u1 + FixedMath.MulFix(position - v1, scale);
            }

            TDimension.Hinted(ref point) = position;
        }
    }

    /// <summary>
    /// af_glyph_hints_align_weak_points: interpolates the untouched points between touched ones (IUP).
    /// </summary>
    /// <remarks>
    /// FreeType copies the hinted and original positions into u and v, interpolates those and copies u back; the
    /// passes here, compiled for each dimension, read and write the positions in place, which is the same, as
    /// each run's touched points, whose u is read, are never written.
    /// </remarks>
    public void AlignWeakPoints(int dimension)
    {
        Span<HintPoint> points = Points.AsSpan(0, PointCount);
        ReadOnlySpan<int> contours = Contours.AsSpan(0, ContourCount);
        if (dimension == Horizontal)
        {
            foreach (int first in contours)
            {
                AlignWeakContour<HorizontalDimension>(points, first, HintPoint.TouchX);
            }
        }
        else
        {
            foreach (int first in contours)
            {
                AlignWeakContour<VerticalDimension>(points, first, HintPoint.TouchY);
            }
        }
    }

    /// <summary>The contour loop of af_glyph_hints_align_weak_points.</summary>
    /// <remarks>
    /// The contour, from its first point to its last (the first's Prev), is sliced once and walked by indices into
    /// that, as are the runs interpolated in it. A contour whose last point comes before its first has none walked,
    /// as in FreeType.
    /// </remarks>
    private static void AlignWeakContour<TDimension>(Span<HintPoint> points, int firstPoint, ushort touchFlag)
        where TDimension : struct, IHintDimension
    {
        int endPoint = points[firstPoint].Prev;
        if (endPoint < firstPoint)
        {
            return;
        }

        Span<HintPoint> contour = points[firstPoint..(endPoint + 1)];
        int point = 0;
        while (point < contour.Length && (contour[point].Flags & touchFlag) == 0)
        {
            point++;
        }

        if (point == contour.Length)
        {
            return;
        }

        int firstTouched = point;
        int lastTouched;
        for (; ; )
        {
            while (point + 1 < contour.Length && (contour[point + 1].Flags & touchFlag) != 0)
            {
                point++;
            }

            lastTouched = point;
            point++;
            while (point < contour.Length && (contour[point].Flags & touchFlag) == 0)
            {
                point++;
            }

            if (point == contour.Length)
            {
                break;
            }

            Interpolate<TDimension>(contour, lastTouched + 1, point - 1, lastTouched, point);
        }

        int last = contour.Length - 1;
        if (lastTouched == firstTouched)
        {
            Shift<TDimension>(contour, 0, last, firstTouched);
        }
        else
        {
            if (lastTouched < last)
            {
                Interpolate<TDimension>(contour, lastTouched + 1, last, lastTouched, firstTouched);
            }

            if (firstTouched > 0)
            {
                Interpolate<TDimension>(contour, 0, firstTouched - 1, lastTouched, firstTouched);
            }
        }
    }

    /// <summary>af_sort_pos: an insertion sort.</summary>
    public static void SortPositions(Span<long> table)
    {
        for (int i = 1; i < table.Length; i++)
        {
            for (int j = i; j > 0; j--)
            {
                if (table[j] >= table[j - 1])
                {
                    break;
                }

                (table[j], table[j - 1]) = (table[j - 1], table[j]);
            }
        }
    }

    /// <summary>
    /// af_sort_and_quantize_widths: sorts the widths and merges those within <paramref name="threshold"/> of
    /// the first of a run into their average, returning how many are left.
    /// </summary>
    public static int SortAndQuantizeWidths(Span<HintWidth> table, int count, long threshold)
    {
        if (count == 1)
        {
            return count;
        }

        for (int i = 1; i < count; i++)
        {
            for (int j = i; j > 0; j--)
            {
                if (table[j].Org >= table[j - 1].Org)
                {
                    break;
                }

                (table[j], table[j - 1]) = (table[j - 1], table[j]);
            }
        }

        int currentIndex = 0;
        long currentValue = table[currentIndex].Org;
        for (int i = 1; i < count; i++)
        {
            if (table[i].Org - currentValue > threshold || i == count - 1)
            {
                long sum = 0;
                if (table[i].Org - currentValue <= threshold && i == count - 1)
                {
                    i++;
                }

                int end;
                for (end = currentIndex; end < i; end++)
                {
                    sum += table[end].Org;
                    table[end].Org = 0;
                }

                table[currentIndex].Org = sum / end;
                if (i < count - 1)
                {
                    currentIndex = i + 1;
                    currentValue = table[currentIndex].Org;
                }
            }
        }

        currentIndex = 1;
        for (int i = 1; i < count; i++)
        {
            if (table[i].Org != 0)
            {
                table[currentIndex++] = table[i];
            }
        }

        return currentIndex;
    }
}
