// Follows FreeType 2.14.3's src/autofit/afhints.c and afhints.h, with FT_Outline_Get_Orientation from
// src/base/ftoutln.c (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace GpuCs.Text.Fonts;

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
    // FreeType's u and v: scratch coordinates, each pass its own (the hinted dimension and the other while
    // segments are found, hinted and original positions while weak points are interpolated, links in between).
    public long ScratchU;
    public long ScratchV;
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

        Span<int> indices = _segmentsGoing;
        int found = 0;
        for (int segment = 0; segment < segments.Length; segment++)
        {
            if (segments[segment].Dir == direction)
            {
                indices[found] = segment;
                found++;
            }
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
    /// The place is found first, then the edges after it are moved up one by one in four vectors each: assigned,
    /// each 64-byte edge went through a copy on the stack, as the compiler can't tell that two edges of one array
    /// don't overlap, and a single copy of them all by Span.CopyTo cost more in its call than it saved.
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

        for (int moved = EdgeCount; moved > edge; moved--)
        {
            CopyEdge(ref edges[moved - 1], ref edges[moved]);
        }

        EdgeCount++;
        return edge;
    }

    /// <summary>Copies one edge over another, both in Edges, by its four 16-byte quarters.</summary>
    /// <remarks>
    /// The loads and stores stay inside the two edges, each a whole element of the array: a HintEdge is 64 bytes,
    /// and where it isn't the copy is a plain assignment, chosen when the method is compiled.
    /// </remarks>
    private static void CopyEdge(ref HintEdge from, ref HintEdge to)
    {
        if (Unsafe.SizeOf<HintEdge>() != 4 * Vector128<byte>.Count)
        {
            to = from;
            return;
        }

        ref byte source = ref Unsafe.As<HintEdge, byte>(ref from);
        ref byte destination = ref Unsafe.As<HintEdge, byte>(ref to);
        Vector128<byte> first = Vector128.LoadUnsafe(ref source);
        Vector128<byte> second = Vector128.LoadUnsafe(ref source, 16);
        Vector128<byte> third = Vector128.LoadUnsafe(ref source, 32);
        Vector128<byte> fourth = Vector128.LoadUnsafe(ref source, 48);
        first.StoreUnsafe(ref destination);
        second.StoreUnsafe(ref destination, 16);
        third.StoreUnsafe(ref destination, 32);
        fourth.StoreUnsafe(ref destination, 48);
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
    public void Rescale(StyleMetrics metrics)
    {
        Metrics = metrics;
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
    /// The outline's arrays are sliced to the point count once and read through references, the points too, with
    /// no bounds check in the loop: every index is the loop's point, under the count, a point before it, or a
    /// contour's end, which is checked against the count where it is read. Reload has grown Points past the count.
    /// These took the function from 10.8 to 9.0 million instructions a pass of NotoSans-Regular.
    /// </remarks>
    private void LinkPoints(GlyphOutline outline, int nearLimit)
    {
        int count = PointCount;
        ref HintPoint points = ref MemoryMarshal.GetArrayDataReference(Points);
        ref long xs = ref MemoryMarshal.GetReference(outline.X.AsSpan(0, count));
        ref long ys = ref MemoryMarshal.GetReference(outline.Y.AsSpan(0, count));
        ref byte tags = ref MemoryMarshal.GetReference(outline.Tags.AsSpan(0, count));
        ReadOnlySpan<int> ends = outline.ContourEnds.AsSpan(0, outline.ContourCount);
        long xScale = XScale;
        long xDelta = XDelta;
        long yScale = YScale;
        long yDelta = YDelta;
        int contourIndex = 0;
        int end = ContourEnd(ends[0], count);
        int previous = end;

        // The point before a contour's first is its last, whose font units are read before the loop reaches it;
        // the point before's units are kept in locals, which the loop needn't read back from the point.
        short previousX = unchecked((short)Unsafe.Add(ref xs, end));
        short previousY = unchecked((short)Unsafe.Add(ref ys, end));
        for (int point = 0; point < count; point++)
        {
            ref HintPoint current = ref Unsafe.Add(ref points, point);
            long x = Unsafe.Add(ref xs, point);
            long y = Unsafe.Add(ref ys, point);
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
            current.Flags = TagFlags[Unsafe.Add(ref tags, point) & 3];
            ref HintPoint before = ref Unsafe.Add(ref points, previous);
            int outX = unitsX - previousX;
            int outY = unitsY - previousY;
            if (FixedMath.Abs(outX) + FixedMath.Abs(outY) < nearLimit)
            {
                before.Flags |= HintPoint.Near;
            }

            current.Prev = previous;
            before.Next = point;
            previous = point;
            previousX = unitsX;
            previousY = unitsY;
            if (point == end && ++contourIndex < ends.Length)
            {
                end = ContourEnd(ends[contourIndex], count);
                previous = end;
                previousX = unchecked((short)Unsafe.Add(ref xs, end));
                previousY = unchecked((short)Unsafe.Add(ref ys, end));
            }
        }
    }

    /// <summary>A contour's end as FreeType reads it, an unsigned short, which must be one of the points.</summary>
    private static int ContourEnd(int end, int count)
    {
        int point = (ushort)end;
        if (point >= count)
        {
            throw new IndexOutOfRangeException();
        }

        return point;
    }

    /// <summary>
    /// The second loop of af_glyph_hints_reload: each contour's in and out directions, near points marked weak, and
    /// links (in u and v) past the points whose segment is too short to have a direction.
    /// </summary>
    /// <remarks>
    /// FreeType adds up each step's difference until the run from the last point with a direction is long enough;
    /// the sum is the run's end less its start, which is what is taken here, in an int, as font units are shorts.
    /// The points are reached without bounds checks: a contour's first is checked once, and every other index is a
    /// point's Prev or Next, which LinkPoints only ever sets to an index of Points, an array that only grows. These
    /// took the function from 13.4 to 9.8 million instructions a pass of NotoSans-Regular.
    /// </remarks>
    private void ComputeDirections(int nearLimit)
    {
        HintPoint[] pointArray = Points;
        ref HintPoint points = ref MemoryMarshal.GetArrayDataReference(pointArray);
        int nearLimit2 = (2 * nearLimit) - 1;
        foreach (int contourFirst in Contours.AsSpan(0, ContourCount))
        {
            if ((uint)contourFirst >= (uint)pointArray.Length)
            {
                throw new IndexOutOfRangeException();
            }

            // Back from the contour's first point while the step to it is short: the first point with a direction.
            int first = contourFirst;
            ref HintPoint firstPoint = ref Unsafe.Add(ref points, first);
            int previous = firstPoint.Prev;
            while (previous != contourFirst)
            {
                ref HintPoint previousPoint = ref Unsafe.Add(ref points, previous);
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
                next = Unsafe.Add(ref points, next).Next;
                ref HintPoint nextPoint = ref Unsafe.Add(ref points, next);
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
                    currentPoint = ref Unsafe.Add(ref points, current);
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
        for (int point = 0; point < points.Length; point++)
        {
            ref HintPoint current = ref points[point];
            if ((current.Flags & HintPoint.WeakInterpolation) != 0)
            {
                continue;
            }

            if (current.InDir == HintDirection.None && current.OutDir == HintDirection.None)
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
            if ((current.Flags & HintPoint.WeakInterpolation) != 0)
            {
                continue;
            }

            bool weak = false;
            if ((current.Flags & HintPoint.Control) != 0)
            {
                weak = true;
            }
            else if (current.OutDir == current.InDir)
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
    private static void Shift(Span<HintPoint> points, int first, int last, int reference)
    {
        long delta = points[reference].ScratchU - points[reference].ScratchV;
        if (delta == 0)
        {
            return;
        }

        foreach (ref HintPoint point in points[first..reference])
        {
            point.ScratchU = point.ScratchV + delta;
        }

        foreach (ref HintPoint point in points[(reference + 1)..(last + 1)])
        {
            point.ScratchU = point.ScratchV + delta;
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
    private static void Interpolate(Span<HintPoint> points, int first, int last, int reference1, int reference2)
    {
        if (first > last)
        {
            return;
        }

        if (points[reference1].ScratchV > points[reference2].ScratchV)
        {
            (reference1, reference2) = (reference2, reference1);
        }

        long v1 = points[reference1].ScratchV;
        long v2 = points[reference2].ScratchV;
        long u1 = points[reference1].ScratchU;
        long u2 = points[reference2].ScratchU;
        long delta1 = u1 - v1;
        long delta2 = u2 - v2;
        Span<HintPoint> run = points[first..(last + 1)];
        if (u1 == u2 || v1 == v2)
        {
            foreach (ref HintPoint point in run)
            {
                long position = point.ScratchV;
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

                point.ScratchU = position;
            }

            return;
        }

        long scale = FixedMath.DivFix(u2 - u1, v2 - v1);
        foreach (ref HintPoint point in run)
        {
            long position = point.ScratchV;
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

            point.ScratchU = position;
        }
    }

    /// <summary>
    /// af_glyph_hints_align_weak_points: interpolates the untouched points between touched ones (IUP).
    /// </summary>
    /// <remarks>
    /// The points' positions are copied into u and v and back by a loop for each dimension, which, unlike one loop
    /// asking which, is a load and a store a field.
    /// </remarks>
    public void AlignWeakPoints(int dimension)
    {
        Span<HintPoint> points = Points.AsSpan(0, PointCount);
        bool horizontal = dimension == Horizontal;
        ushort touchFlag = horizontal ? HintPoint.TouchX : HintPoint.TouchY;
        if (horizontal)
        {
            foreach (ref HintPoint point in points)
            {
                point.ScratchU = point.X;
                point.ScratchV = point.Ox;
            }
        }
        else
        {
            foreach (ref HintPoint point in points)
            {
                point.ScratchU = point.Y;
                point.ScratchV = point.Oy;
            }
        }

        foreach (int first in Contours.AsSpan(0, ContourCount))
        {
            AlignWeakContour(points, first, touchFlag);
        }

        if (horizontal)
        {
            foreach (ref HintPoint point in points)
            {
                point.X = point.ScratchU;
            }
        }
        else
        {
            foreach (ref HintPoint point in points)
            {
                point.Y = point.ScratchU;
            }
        }
    }

    /// <summary>The contour loop of af_glyph_hints_align_weak_points.</summary>
    /// <remarks>
    /// The touched flags are read without bounds checks: every index is from the contour's first point, checked
    /// where its Prev is read, to that Prev, its last point, which LinkPoints set to an index under the point count.
    /// </remarks>
    private static void AlignWeakContour(Span<HintPoint> points, int firstPoint, ushort touchFlag)
    {
        int point = firstPoint;
        int endPoint = points[point].Prev;
        ref HintPoint start = ref MemoryMarshal.GetReference(points);
        for (; ; )
        {
            if (point > endPoint)
            {
                return;
            }

            if ((Unsafe.Add(ref start, point).Flags & touchFlag) != 0)
            {
                break;
            }

            point++;
        }

        int firstTouched = point;
        int lastTouched;
        for (; ; )
        {
            while (point < endPoint && (Unsafe.Add(ref start, point + 1).Flags & touchFlag) != 0)
            {
                point++;
            }

            lastTouched = point;
            point++;
            bool ended = false;
            for (; ; )
            {
                if (point > endPoint)
                {
                    ended = true;
                    break;
                }

                if ((Unsafe.Add(ref start, point).Flags & touchFlag) != 0)
                {
                    break;
                }

                point++;
            }

            if (ended)
            {
                break;
            }

            Interpolate(points, lastTouched + 1, point - 1, lastTouched, point);
        }

        if (lastTouched == firstTouched)
        {
            Shift(points, firstPoint, endPoint, firstTouched);
        }
        else
        {
            if (lastTouched < endPoint)
            {
                Interpolate(points, lastTouched + 1, endPoint, lastTouched, firstTouched);
            }

            if (firstTouched > 0)
            {
                Interpolate(points, firstPoint, firstTouched - 1, lastTouched, firstTouched);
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
