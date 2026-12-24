namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// gvar's deltas for one glyph, applied as FreeType's TT_Vary_Apply_Glyph_Deltas (ttgxvar.c, FreeType License)
/// applies them: each tuple's share of the deltas at the coordinates, the points a tuple leaves out moved as IUP
/// moves them, the sums rounded to whole units only at the end, and the phantom points that place the origin and
/// the advance moved with the rest unless HVAR gives the advance. A tuple whose points or deltas can't be read is
/// left out; a glyph whose tuple headers can't be read is refused.
/// </summary>
internal static class GlyphVariations
{
    private const long One = 0x10000;

    // The phantom points follow the glyph's own: the origin, the advance, and the vertical two, which this
    // doesn't keep.
    private const int PhantomPoints = 4;

    // A glyph's variation data's header and each tuple's.
    private const int SharedPointNumbers = 0x8000;
    private const int TupleCountMask = 0x0FFF;
    private const int EmbeddedPeak = 0x8000;
    private const int IntermediateRegion = 0x4000;
    private const int PrivatePointNumbers = 0x2000;
    private const int TupleIndexMask = 0x0FFF;

    // Packed point numbers and deltas.
    private const int PointsAreWords = 0x80;
    private const int PointRunMask = 0x7F;
    private const int DeltasAreZero = 0x80;
    private const int DeltasAreWords = 0x40;
    private const int DeltaRunMask = 0x3F;

    // What ft_var_readpackedpoints gives besides a list: every point, or nothing it could read.
    private const int AllPoints = -1;
    private const int Unreadable = -2;

    /// <summary>
    /// Moves a glyph's points by gvar's deltas at the face's coordinates, and its origin, advance and linear
    /// advance by the phantom points' unless the face has HVAR. <paramref name="x"/> and <paramref name="y"/> are
    /// the glyph's own points, a composite's component offsets or none; <paramref name="contourEnds"/> its
    /// contours, from 0, or none where each point is its own.
    /// </summary>
    public static FontError Apply(
        ReadOnlySpan<byte> file,
        FaceVariations variations,
        GlyphVariationScratch scratch,
        uint glyph,
        Span<long> x,
        Span<long> y,
        ReadOnlySpan<ushort> contourEnds,
        ref GlyphPhantoms phantoms)
    {
        if (!variations.TryGetGlyphData(glyph, out long start, out long end))
        {
            return FontError.None;
        }

        var stream = new SfntStream(file, 0);
        if (!stream.Seek(start) || !stream.EnterFrame(end - start, out SfntFrame frame))
        {
            return FontError.Truncated;
        }

        long dataSize = end - start;
        int tupleCount = frame.GetUInt16();
        long offsetToData = frame.GetUInt16();
        if (offsetToData > dataSize || (tupleCount & TupleCountMask) * 4L > dataSize)
        {
            return FontError.InvalidTable;
        }

        int pointCount = x.Length + PhantomPoints;
        scratch.Reserve(pointCount, variations.AxisCount);
        Span<long> originalX = scratch.OriginalX.AsSpan(0, pointCount);
        Span<long> originalY = scratch.OriginalY.AsSpan(0, pointCount);
        for (int i = 0; i < x.Length; i++)
        {
            originalX[i] = unchecked(x[i] << 16);
            originalY[i] = unchecked(y[i] << 16);
        }

        originalX[x.Length] = unchecked(phantoms.OriginX << 16);
        originalX[x.Length + 1] = unchecked(phantoms.AdvanceX << 16);
        originalY[x.Length] = 0;
        originalY[x.Length + 1] = 0;
        originalX[(x.Length + 2)..].Clear();
        originalY[(x.Length + 2)..].Clear();
        Span<long> sumX = scratch.SumX.AsSpan(0, pointCount);
        Span<long> sumY = scratch.SumY.AsSpan(0, pointCount);
        sumX.Clear();
        sumY.Clear();

        offsetToData += start;
        int sharedCount = Unreadable;
        if ((tupleCount & SharedPointNumbers) != 0)
        {
            long here = frame.Cursor;
            frame.Seek(offsetToData);
            sharedCount = ReadPoints(ref frame, ref scratch.SharedPoints);
            offsetToData = frame.Cursor;
            frame.Seek(here);
        }

        var tuple = new Tuple(file, variations, scratch, pointCount, contourEnds);
        long header = frame.Cursor;
        tupleCount &= TupleCountMask;
        for (int i = 0; i < tupleCount; i++)
        {
            FontError error = tuple.ReadHeader(
                ref header, frame.Limit, out int dataLength, out int index, out long apply);
            if (error != FontError.None)
            {
                return error;
            }

            if (apply != 0)
            {
                frame.Seek(offsetToData);
                tuple.Add(ref frame, apply, (index & PrivatePointNumbers) != 0, sharedCount);
            }

            offsetToData += dataLength;
        }

        // HVAR gives the advance: the phantom points mustn't move it again.
        if (variations.HasAdvanceVariations)
        {
            sumX[x.Length] = 0;
            sumY[x.Length] = 0;
            sumX[x.Length + 1] = 0;
            sumY[x.Length + 1] = 0;
        }

        for (int i = 0; i < x.Length; i++)
        {
            x[i] = unchecked(x[i] + ToUnits(sumX[i]));
            y[i] = unchecked(y[i] + ToUnits(sumY[i]));
        }

        if (!variations.HasAdvanceVariations)
        {
            // The linear advance from the unrounded points, in 26.6, rounded to a whole unit.
            long origin = unchecked((phantoms.OriginX * 64) + ((sumX[x.Length] + 0x200) >> 10));
            long advance = unchecked((phantoms.AdvanceX * 64) + ((sumX[x.Length + 1] + 0x200) >> 10));
            phantoms.Linear = FixedMath.PixRound(unchecked(advance - origin)) / 64;
            phantoms.OriginX = unchecked(phantoms.OriginX + ToUnits(sumX[x.Length]));
            phantoms.AdvanceX = unchecked(phantoms.AdvanceX + ToUnits(sumX[x.Length + 1]));
        }

        return FontError.None;
    }

    // FT_fixedToInt: rounded to a whole unit, as a short.
    private static long ToUnits(long value) => unchecked((short)((value + 0x8000) >> 16));

    /// <summary>
    /// FreeType's ft_var_apply_tuple: how much of a tuple's deltas apply at the normalised coordinates, 16.16. An
    /// axis the tuple doesn't name leaves it be; one at 0 where the tuple names it stops it.
    /// </summary>
    public static long ApplyTuple(ReadOnlySpan<long> normalized, bool intermediate, ReadOnlySpan<long> peak,
        ReadOnlySpan<long> start, ReadOnlySpan<long> end)
    {
        long apply = One;
        for (int axis = 0; axis < normalized.Length; axis++)
        {
            long tuple = peak[axis];
            long coordinate = normalized[axis];
            if (tuple == 0)
            {
                continue;
            }

            if (coordinate == 0)
            {
                return 0;
            }

            if (tuple == coordinate)
            {
                continue;
            }

            if (!intermediate)
            {
                bool within = (tuple > coordinate && coordinate > 0) || (tuple < coordinate && coordinate < 0);
                if (!within)
                {
                    return 0;
                }

                apply = FixedMath.MulDiv(apply, coordinate, tuple);
                continue;
            }

            if (coordinate <= start[axis] || coordinate >= end[axis])
            {
                return 0;
            }

            apply = coordinate < tuple
                ? FixedMath.MulDiv(apply, coordinate - start[axis], tuple - start[axis])
                : FixedMath.MulDiv(apply, end[axis] - coordinate, end[axis] - tuple);
        }

        return apply;
    }

    // FreeType's ft_var_readpackedpoints: a count, 0 for every point, then runs of increments, bytes or words. The
    // count is the points read, AllPoints, or Unreadable for a run past the frame, the frame then left after the
    // count, or a count of 0 in its long form.
    private static int ReadPoints(ref SfntFrame frame, ref ushort[] points)
    {
        int count = frame.GetByte();
        if (count == 0)
        {
            return AllPoints;
        }

        if ((count & PointsAreWords) != 0)
        {
            count = ((count & PointRunMask) << 8) | frame.GetByte();
        }

        if (count == 0)
        {
            return Unreadable;
        }

        if (points.Length < count)
        {
            points = new ushort[Math.Max(count, points.Length * 2)];
        }

        SfntFrame runs = frame;
        ushort point = 0;
        int read = 0;
        while (read < count)
        {
            if (runs.Cursor >= runs.Limit)
            {
                return Unreadable;
            }

            int run = runs.NextByte();
            int length = Math.Min((run & PointRunMask) + 1, count - read);
            bool words = (run & PointsAreWords) != 0;
            if ((words ? 2L * length : length) > runs.Left)
            {
                return Unreadable;
            }

            for (int j = 0; j < length; j++)
            {
                point = unchecked((ushort)(point + (words ? runs.NextUInt16() : runs.NextByte())));
                points[read++] = point;
            }
        }

        frame.Cursor = runs.Cursor;
        return count;
    }

    // FreeType's ft_var_readpackeddeltas: runs of zeros, bytes or words, as 16.16; false for a run past the frame.
    private static bool ReadDeltas(ref SfntFrame frame, Span<long> deltas)
    {
        SfntFrame runs = frame;
        int read = 0;
        while (read < deltas.Length)
        {
            if (runs.Cursor >= runs.Limit)
            {
                return false;
            }

            int run = runs.NextByte();
            int length = Math.Min((run & DeltaRunMask) + 1, deltas.Length - read);
            if ((run & DeltasAreZero) != 0)
            {
                deltas.Slice(read, length).Clear();
                read += length;
                continue;
            }

            bool words = (run & DeltasAreWords) != 0;
            if ((words ? 2L * length : length) > runs.Left)
            {
                return false;
            }

            for (int j = 0; j < length; j++)
            {
                long delta = words ? runs.NextInt16() : (sbyte)runs.NextByte();
                deltas[read++] = delta << 16;
            }
        }

        frame.Cursor = runs.Cursor;
        return true;
    }

    // One glyph's tuples, read and added up one at a time.
    private readonly ref struct Tuple(
        ReadOnlySpan<byte> file,
        FaceVariations variations,
        GlyphVariationScratch scratch,
        int pointCount,
        ReadOnlySpan<ushort> contourEnds)
    {
        private readonly ReadOnlySpan<byte> _file = file;
        private readonly ReadOnlySpan<ushort> _contourEnds = contourEnds;

        // A tuple's header: its data's length, then its peak, from the shared tuples or its own, and the ends of
        // its region where it is an intermediate one; and from them how much of it applies.
        public FontError ReadHeader(ref long at, long limit, out int dataLength, out int index, out long apply)
        {
            dataLength = 0;
            index = 0;
            apply = 0;
            if (limit - at < 4)
            {
                return FontError.InvalidTable;
            }

            dataLength = BigEndian.UInt16(_file, (int)at);
            index = BigEndian.UInt16(_file, (int)at + 2);
            at += 4;
            bool intermediate = (index & IntermediateRegion) != 0;
            int axes = variations.AxisCount;
            ReadOnlySpan<long> peak;
            if ((index & EmbeddedPeak) != 0)
            {
                if (2L * axes > limit - at)
                {
                    return FontError.InvalidTable;
                }

                Span<long> own = scratch.Peak.AsSpan(0, axes);
                ReadTuple(ref at, own);
                peak = own;
            }
            else if ((index & TupleIndexMask) < variations.SharedTupleCount)
            {
                // A shared tuple's scalar is worked out when the coordinates are set, as FreeType keeps it once
                // worked out; an intermediate one has its own region, so it is worked out here.
                if (!intermediate)
                {
                    apply = variations.SharedScalar(index & TupleIndexMask);
                    return FontError.None;
                }

                peak = variations.SharedTuple(index & TupleIndexMask);
            }
            else
            {
                return FontError.InvalidTable;
            }

            Span<long> start = scratch.Start.AsSpan(0, axes);
            Span<long> end = scratch.End.AsSpan(0, axes);
            if (intermediate)
            {
                if (4L * axes > limit - at)
                {
                    return FontError.InvalidTable;
                }

                ReadTuple(ref at, start);
                ReadTuple(ref at, end);
            }

            apply = ApplyTuple(variations.Normalized, intermediate, peak, start, end);
            return FontError.None;
        }

        private void ReadTuple(ref long at, Span<long> values)
        {
            for (int axis = 0; axis < values.Length; axis++)
            {
                values[axis] = BigEndian.Int16(_file, (int)at) * 4L;
                at += 2;
            }
        }

        // A tuple's points and deltas, from the frame's cursor, added to the sums: every point's where it has
        // them all, else those it has, with the points between moved as IUP moves them.
        public void Add(ref SfntFrame frame, long apply, bool privatePoints, int sharedCount)
        {
            ReadOnlySpan<ushort> points = scratch.SharedPoints;
            int count = sharedCount;
            if (privatePoints)
            {
                count = ReadPoints(ref frame, ref scratch.LocalPoints);
                points = scratch.LocalPoints;
            }

            if (count == Unreadable)
            {
                return;
            }

            int deltaCount = count == AllPoints ? pointCount : count;
            scratch.ReserveDeltas(deltaCount);
            Span<long> deltasX = scratch.DeltasX.AsSpan(0, deltaCount);
            Span<long> deltasY = scratch.DeltasY.AsSpan(0, deltaCount);
            if (!ReadDeltas(ref frame, deltasX) || !ReadDeltas(ref frame, deltasY))
            {
                return;
            }

            Span<long> sumX = scratch.SumX.AsSpan(0, pointCount);
            Span<long> sumY = scratch.SumY.AsSpan(0, pointCount);
            if (count == AllPoints)
            {
                for (int j = 0; j < pointCount; j++)
                {
                    sumX[j] += FixedMath.MulFix(deltasX[j], apply);
                    sumY[j] += FixedMath.MulFix(deltasY[j], apply);
                }

                return;
            }

            ReadOnlySpan<long> originalX = scratch.OriginalX.AsSpan(0, pointCount);
            ReadOnlySpan<long> originalY = scratch.OriginalY.AsSpan(0, pointCount);
            Span<long> movedX = scratch.MovedX.AsSpan(0, pointCount);
            Span<long> movedY = scratch.MovedY.AsSpan(0, pointCount);
            Span<bool> hasDelta = scratch.HasDelta.AsSpan(0, pointCount);
            originalX.CopyTo(movedX);
            originalY.CopyTo(movedY);
            hasDelta.Clear();
            for (int j = 0; j < count; j++)
            {
                int point = points[j];
                if (point >= pointCount)
                {
                    continue;
                }

                hasDelta[point] = true;
                movedX[point] += FixedMath.MulFix(deltasX[j], apply);
                movedY[point] += FixedMath.MulFix(deltasY[j], apply);
            }

            Interpolate(_contourEnds, movedX, movedY, originalX, originalY, hasDelta);
            for (int j = 0; j < pointCount; j++)
            {
                sumX[j] += movedX[j] - originalX[j];
                sumY[j] += movedY[j] - originalY[j];
            }
        }
    }

    // FreeType's tt_interpolate_deltas, after its IUP: in each contour, the points between two that moved are
    // moved as those two were, and a contour with one point moved is shifted with it.
    private static void Interpolate(
        ReadOnlySpan<ushort> contourEnds,
        Span<long> movedX,
        Span<long> movedY,
        ReadOnlySpan<long> originalX,
        ReadOnlySpan<long> originalY,
        ReadOnlySpan<bool> hasDelta)
    {
        int point = 0;
        foreach (ushort contourEnd in contourEnds)
        {
            int last = contourEnd;
            int first = point;
            while (point <= last && !hasDelta[point])
            {
                point++;
            }

            if (point > last)
            {
                continue;
            }

            int firstDelta = point;
            int current = point;
            point++;
            while (point <= last)
            {
                if (hasDelta[point])
                {
                    Between(current + 1, point - 1, current, point, movedX, movedY, originalX, originalY);
                    current = point;
                }

                point++;
            }

            if (current == firstDelta)
            {
                Shift(first, last, current, movedX, movedY, originalX, originalY);
                continue;
            }

            Between(current + 1, last, current, firstDelta, movedX, movedY, originalX, originalY);

            // FreeType asks firstDelta > 0 here, not past the contour's first point: the same, as a run from
            // the first point to before it is then empty.
            if (firstDelta > 0)
            {
                Between(first, firstDelta - 1, current, firstDelta, movedX, movedY, originalX, originalY);
            }
        }
    }

    // FreeType's tt_delta_shift: a contour moved as its one moved point was.
    private static void Shift(
        int first,
        int last,
        int reference,
        Span<long> movedX,
        Span<long> movedY,
        ReadOnlySpan<long> originalX,
        ReadOnlySpan<long> originalY)
    {
        long deltaX = movedX[reference] - originalX[reference];
        long deltaY = movedY[reference] - originalY[reference];
        if (deltaX == 0 && deltaY == 0)
        {
            return;
        }

        for (int point = first; point <= last; point++)
        {
            if (point != reference)
            {
                movedX[point] += deltaX;
                movedY[point] += deltaY;
            }
        }
    }

    // FreeType's tt_delta_interpolate: the points from first to last moved between two references, x then y. The
    // references are put in order of their x, and stay so for y, before they are ordered by y.
    private static void Between(
        int first,
        int last,
        int reference1,
        int reference2,
        Span<long> movedX,
        Span<long> movedY,
        ReadOnlySpan<long> originalX,
        ReadOnlySpan<long> originalY)
    {
        if (first > last)
        {
            return;
        }

        BetweenOnAxis(first, last, ref reference1, ref reference2, movedX, originalX);
        BetweenOnAxis(first, last, ref reference1, ref reference2, movedY, originalY);
    }

    private static void BetweenOnAxis(
        int first, int last, ref int reference1, ref int reference2, Span<long> moved, ReadOnlySpan<long> original)
    {
        if (original[reference1] > original[reference2])
        {
            (reference1, reference2) = (reference2, reference1);
        }

        long in1 = original[reference1];
        long in2 = original[reference2];
        long out1 = moved[reference1];
        long out2 = moved[reference2];
        long delta1 = out1 - in1;
        long delta2 = out2 - in2;

        // References at one coordinate but moved apart give the points between no delta.
        if (in1 == in2 && out1 != out2)
        {
            return;
        }

        long scale = in1 != in2 ? FixedMath.DivFix(out2 - out1, in2 - in1) : 0;
        for (int point = first; point <= last; point++)
        {
            long value = original[point];
            if (value <= in1)
            {
                value += delta1;
            }
            else if (value >= in2)
            {
                value += delta2;
            }
            else
            {
                value = out1 + FixedMath.MulFix(value - in1, scale);
            }

            moved[point] = value;
        }
    }
}

/// <summary>
/// The phantom points a glyph's variations move: the x of FreeType's pp1 and pp2, the origin and the advance, and
/// the linear advance worked out from them.
/// </summary>
internal ref struct GlyphPhantoms
{
    public long OriginX;
    public long AdvanceX;
    public long Linear;
}

/// <summary>
/// What applying a glyph's variations works in, kept on the outline so a glyph varies without allocating once
/// these have grown to the largest glyph varied; and the varied offsets of the composites being loaded.
/// </summary>
internal sealed class GlyphVariationScratch
{
    public long[] OriginalX = [];
    public long[] OriginalY = [];
    public long[] SumX = [];
    public long[] SumY = [];
    public long[] MovedX = [];
    public long[] MovedY = [];
    public bool[] HasDelta = [];
    public long[] DeltasX = [];
    public long[] DeltasY = [];
    public ushort[] SharedPoints = [];
    public ushort[] LocalPoints = [];
    public long[] Peak = [];
    public long[] Start = [];
    public long[] End = [];

    // Each composite's component offsets as varied, its own run above its parent's.
    public long[] ComponentX = [];
    public long[] ComponentY = [];
    public int ComponentTop;

    public void Reserve(int points, int axes)
    {
        if (OriginalX.Length < points)
        {
            int length = Math.Max(points, OriginalX.Length * 2);
            OriginalX = new long[length];
            OriginalY = new long[length];
            SumX = new long[length];
            SumY = new long[length];
            MovedX = new long[length];
            MovedY = new long[length];
            HasDelta = new bool[length];
        }

        if (Peak.Length < axes)
        {
            Peak = new long[axes];
            Start = new long[axes];
            End = new long[axes];
        }
    }

    public void ReserveDeltas(int count)
    {
        if (DeltasX.Length < count)
        {
            int length = Math.Max(count, DeltasX.Length * 2);
            DeltasX = new long[length];
            DeltasY = new long[length];
        }
    }

    /// <summary>Room for a composite's <paramref name="count"/> offsets above its parents'.</summary>
    public void ReserveComponents(int count)
    {
        int needed = ComponentTop + count;
        if (ComponentX.Length < needed)
        {
            int length = Math.Max(needed, ComponentX.Length * 2);
            Array.Resize(ref ComponentX, length);
            Array.Resize(ref ComponentY, length);
        }
    }
}
