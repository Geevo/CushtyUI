namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// What loading one glyph needs and keeps between its components: the file and its tables, the outline being
/// filled, and the phantom points that place the glyph's origin and advance.
/// </summary>
internal ref struct GlyphLoad
{
    public ReadOnlySpan<byte> File;
    public GlyphLocations Locations;
    public MetricsTable Metrics;
    public uint GlyphCount;
    public FontGlyphOutline Outline;

    // The face's variations where it is set away from its default instance, else null.
    public FaceVariations? Variations;

    // The x of the phantom points FreeType calls pp1 and pp2: the origin and the advance.
    public long OriginX;
    public long AdvanceX;

    // hmtx's advance for the glyph asked for, which a component doesn't replace.
    public long LinearAdvance;
    public bool LinearDefined;
}

/// <summary>
/// A glyf outline in font units: a simple glyph's contours, or a composite's components placed and transformed.
/// This one is laid out as FreeType's TrueType glyph loader (ttgload.c, FreeType License) is where the format leaves
/// a choice of how, so that the outline is the one FreeType loads with FT_LOAD_NO_SCALE: the same points from the
/// same bytes, a glyph FreeType refuses refused at the same check, a component placed by its offset or by matching
/// points, its offset scaled only when the font asks, and a component's metrics taken only when its flag says so.
/// It differs in one way: a composite whose components, nested, would be loaded more than about a million times
/// is refused, where FreeType loads them all however long that takes.
/// </summary>
internal static class GlyphLoader
{
    // The most components loaded for one glyph, against a composite that names one glyph many times at each depth.
    private const int MaximumLoads = 1 << 20;

    // An outline's counts are 16-bit in FreeType; a simple glyph also reserves four phantom points.
    private const int MaximumPoints = 0xFFFF;
    private const int MaximumContours = 0xFFFF;
    private const int PhantomPoints = 4;
    private const int MaximumSimpleContours = 0xFFF;
    private const int HeaderLength = 10;

    // A simple glyph's point flags.
    private const byte OnCurve = 0x01;
    private const byte XShort = 0x02;
    private const byte YShort = 0x04;
    private const byte Repeat = 0x08;
    private const byte XSameOrPositive = 0x10;
    private const byte YSameOrPositive = 0x20;
    private const byte OverlapSimple = 0x40;

    // A component's flags.
    internal const ushort ArgumentsAreWords = 0x0001;
    internal const ushort ArgumentsAreOffsets = 0x0002;
    internal const ushort RoundToGrid = 0x0004;
    internal const ushort HasScale = 0x0008;
    internal const ushort MoreComponents = 0x0020;
    internal const ushort HasXYScale = 0x0040;
    internal const ushort HasTwoByTwo = 0x0080;
    internal const ushort HasInstructions = 0x0100;
    internal const ushort UseMyMetrics = 0x0200;
    internal const ushort OverlapCompound = 0x0400;
    internal const ushort ScaledComponentOffset = 0x0800;

    /// <summary>Loads a glyph's outline and metrics into the load's outline, as FreeType's TT_Load_Glyph.</summary>
    public static FontError Load(ref GlyphLoad load, uint glyph)
    {
        FontGlyphOutline outline = load.Outline;
        outline.Clear();
        if (load.Variations is not null)
        {
            outline.VariationScratch.ComponentTop = 0;
        }

        if (glyph >= load.GlyphCount)
        {
            return FontError.InvalidArgument;
        }

        FontError error = LoadGlyph(ref load, glyph, 0);
        if (error != FontError.None)
        {
            outline.Clear();
            return error;
        }

        Span<long> x = outline.WritableX[..outline.PointCount];
        Span<long> y = outline.WritableY[..outline.PointCount];
        if (load.OriginX != 0)
        {
            for (int i = 0; i < x.Length; i++)
            {
                x[i] = unchecked(x[i] - load.OriginX);
            }
        }

        CoordinateRange.Of(x, out long xMin, out long xMax);
        CoordinateRange.Of(y, out long yMin, out long yMax);
        outline.LinearHorizontalAdvance = load.LinearAdvance;
        outline.HorizontalAdvance = unchecked(load.AdvanceX - load.OriginX);
        outline.BearingX = xMin;
        outline.BearingY = yMax;
        outline.Width = unchecked(xMax - xMin);
        outline.Height = unchecked(yMax - yMin);
        return FontError.None;
    }

    // FreeType's load_truetype_glyph.
    private static FontError LoadGlyph(ref GlyphLoad load, uint glyph, int depth)
    {
        if (depth > FontGlyphOutline.MaximumDepth)
        {
            return FontError.InvalidComposite;
        }

        if (glyph >= load.GlyphCount)
        {
            return FontError.InvalidGlyphIndex;
        }

        FontGlyphOutline outline = load.Outline;
        if (++outline.ComponentsLoaded > MaximumLoads)
        {
            return FontError.TooManyComponents;
        }

        ReadOnlySpan<byte> file = load.File;
        long offset = load.Locations.Get(file, glyph, out long length);
        int contours = 0;
        long xMin = 0;
        long start = 0;
        if (length > 0)
        {
            if (load.Locations.GlyphsOffset == 0)
            {
                return FontError.InvalidTable;
            }

            start = load.Locations.GlyphsOffset + offset;
            if (!BigEndian.Fits(file.Length, start, length))
            {
                return FontError.Truncated;
            }

            if (length < HeaderLength)
            {
                return FontError.InvalidOutline;
            }

            contours = BigEndian.Int16(file, (int)start);
            xMin = BigEndian.Int16(file, (int)start + 2);
        }

        if (contours == 0)
        {
            xMin = 0;
        }

        load.Metrics.Get(file, glyph, out short bearing, out ushort advance);
        if (load.Variations is not null)
        {
            // FreeType's tt_face_get_metrics varies the advance by HVAR, for each glyph and component loaded.
            advance = load.Variations.AdjustAdvance(file, glyph, advance);
        }

        if (!load.LinearDefined)
        {
            load.LinearDefined = true;
            load.LinearAdvance = advance;
        }

        load.OriginX = xMin - bearing;
        load.AdvanceX = load.OriginX + advance;
        if (contours == 0)
        {
            // An empty glyph's phantom points vary all the same.
            return Vary(ref load, glyph, [], [], []);
        }

        long cursor = start + HeaderLength;
        long limit = start + length;
        return contours > 0
            ? LoadSimple(ref load, glyph, contours, cursor, limit)
            : LoadComposite(ref load, glyph, depth, cursor, limit);
    }

    // FreeType's TT_Vary_Apply_Glyph_Deltas where the face is set away from its default instance: the points
    // given, and the origin, advance and linear advance, moved.
    private static FontError Vary(
        ref GlyphLoad load, uint glyph, Span<long> x, Span<long> y, ReadOnlySpan<ushort> contourEnds)
    {
        if (load.Variations is null)
        {
            return FontError.None;
        }

        var phantoms = new GlyphPhantoms
        {
            OriginX = load.OriginX,
            AdvanceX = load.AdvanceX,
            Linear = load.LinearAdvance,
        };
        FontError error = GlyphVariations.Apply(
            load.File, load.Variations, load.Outline.VariationScratch, glyph, x, y, contourEnds, ref phantoms);
        load.OriginX = phantoms.OriginX;
        load.AdvanceX = phantoms.AdvanceX;
        load.LinearAdvance = phantoms.Linear;
        return error;
    }

    // FreeType's TT_Load_Simple_Glyph, then TT_Process_Simple_Glyph's variations.
    private static FontError LoadSimple(ref GlyphLoad load, uint glyph, int contours, long cursor, long limit)
    {
        ReadOnlySpan<byte> file = load.File;
        FontGlyphOutline outline = load.Outline;
        int basePoints = outline.PointCount;
        int baseContours = outline.ContourCount;
        if (baseContours + contours > MaximumContours)
        {
            return FontError.ArrayTooLarge;
        }

        if (contours >= MaximumSimpleContours || cursor + (2L * contours) + 2 > limit)
        {
            return FontError.InvalidOutline;
        }

        outline.Reserve(basePoints, baseContours + contours);
        Span<ushort> ends = outline.WritableContourEnds.Slice(baseContours, contours);
        int last = -1;
        for (int i = 0; i < contours; i++)
        {
            ushort end = BigEndian.UInt16(file, (int)cursor);
            cursor += 2;
            if (end <= last)
            {
                return FontError.InvalidOutline;
            }

            ends[i] = end;
            last = end;
        }

        int points = last + 1;
        if (basePoints + points + PhantomPoints > MaximumPoints)
        {
            return FontError.ArrayTooLarge;
        }

        int instructions = BigEndian.UInt16(file, (int)cursor);
        cursor += 2;
        if (cursor + instructions > limit)
        {
            return FontError.TooManyHints;
        }

        cursor += instructions;
        outline.Reserve(basePoints + points, baseContours + contours);
        Span<byte> tags = outline.WritableTags.Slice(basePoints, points);
        FontError error = ReadFlags(file, tags, ref cursor, limit);
        if (error != FontError.None)
        {
            return error;
        }

        Span<long> xs = outline.WritableX.Slice(basePoints, points);
        error = ReadCoordinates(file, tags, xs, XShort, XSameOrPositive, ref cursor, limit);
        if (error != FontError.None)
        {
            return error;
        }

        Span<long> ys = outline.WritableY.Slice(basePoints, points);
        error = ReadCoordinates(file, tags, ys, YShort, YSameOrPositive, ref cursor, limit);
        if (error != FontError.None)
        {
            return error;
        }

        // FreeType keeps the overlap flag of a simple glyph's first point, a component's too.
        if (points > 0 && (tags[0] & OverlapSimple) != 0)
        {
            outline.Overlap = true;
        }

        for (int i = 0; i < tags.Length; i++)
        {
            tags[i] &= OnCurve;
        }

        error = Vary(ref load, glyph, xs, ys, ends);
        if (error != FontError.None)
        {
            return error;
        }

        for (int i = 0; i < ends.Length; i++)
        {
            ends[i] = unchecked((ushort)(ends[i] + basePoints));
        }

        outline.PointCount = basePoints + points;
        outline.ContourCount = baseContours + contours;
        return FontError.None;
    }

    // A simple glyph's point flags, each a byte that may say to repeat it, and how many times, in the next. The
    // glyph's bytes are read as its coordinates are, below.
    private static FontError ReadFlags(ReadOnlySpan<byte> file, Span<byte> tags, ref long cursor, long limit)
    {
        ReadOnlySpan<byte> glyph = file[..(int)limit];
        int at = (int)cursor;
        int flag = 0;
        while (flag < tags.Length)
        {
            if ((uint)at >= (uint)glyph.Length)
            {
                return FontError.InvalidOutline;
            }

            byte value = glyph[at];
            at++;
            tags[flag] = value;
            flag++;
            if ((value & Repeat) != 0)
            {
                if ((uint)at >= (uint)glyph.Length)
                {
                    return FontError.InvalidOutline;
                }

                int count = glyph[at];
                at++;
                if (flag + count > tags.Length)
                {
                    return FontError.InvalidOutline;
                }

                for (int repeated = 0; repeated < count; repeated++)
                {
                    tags[flag + repeated] = value;
                }

                flag += count;
            }
        }

        cursor = at;
        return FontError.None;
    }

    // One axis of a simple glyph's points: each a byte with its sign in the flags, the same as the last, or a word.
    // The glyph's bytes are sliced to its end and read from an int position, kept in a register rather than through
    // the cursor, so each read is checked against the slice once, by the test for the glyph's end before it.
    private static FontError ReadCoordinates(
        ReadOnlySpan<byte> file,
        ReadOnlySpan<byte> tags,
        Span<long> values,
        byte shortFlag,
        byte sameOrPositiveFlag,
        ref long cursor,
        long limit)
    {
        ReadOnlySpan<byte> glyph = file[..(int)limit];
        int at = (int)cursor;
        long value = 0;
        for (int i = 0; i < values.Length; i++)
        {
            byte flags = tags[i];
            long delta = 0;
            if ((flags & shortFlag) != 0)
            {
                if ((uint)at >= (uint)glyph.Length)
                {
                    return FontError.InvalidOutline;
                }

                delta = glyph[at];
                at++;
                if ((flags & sameOrPositiveFlag) == 0)
                {
                    delta = -delta;
                }
            }
            else if ((flags & sameOrPositiveFlag) == 0)
            {
                if ((uint)at + 1 >= (uint)glyph.Length)
                {
                    return FontError.InvalidOutline;
                }

                delta = (short)((glyph[at] << 8) | glyph[at + 1]);
                at += 2;
            }

            value += delta;
            values[i] = value;
        }

        cursor = at;
        return FontError.None;
    }

    // FreeType's TT_Load_Composite_Glyph, then the component loop of load_truetype_glyph. The records are all
    // checked before any component is loaded, as FreeType reads them all first; they are read again as each
    // component is placed, so that nothing is kept for them.
    private static FontError LoadComposite(ref GlyphLoad load, uint glyph, int depth, long cursor, long limit)
    {
        FontGlyphOutline outline = load.Outline;
        ReadOnlySpan<byte> file = load.File;
        for (int i = 0; i < depth; i++)
        {
            if (outline.Ancestors[i] == glyph)
            {
                return FontError.InvalidComposite;
            }
        }

        outline.Ancestors[depth] = (int)glyph;
        int components = 0;
        long at = cursor;
        ushort flags;
        do
        {
            if (at + 4 > limit)
            {
                return FontError.InvalidComposite;
            }

            flags = BigEndian.UInt16(file, (int)at);
            ushort index = BigEndian.UInt16(file, (int)at + 2);
            at += 4;
            if (index >= load.GlyphCount)
            {
                return FontError.InvalidComposite;
            }

            long size = ArgumentsLength(flags);
            if (at + size > limit)
            {
                return FontError.InvalidComposite;
            }

            at += size;
            components++;
        }
        while ((flags & MoreComponents) != 0);

        // And a composite's, from its first component's flags.
        if ((BigEndian.UInt16(file, (int)cursor) & OverlapCompound) != 0)
        {
            outline.Overlap = true;
        }

        // FreeType varies the components' offsets as points, the first 65535 of them, as its count is 16-bit.
        int varied = 0;
        int componentBase = 0;
        if (load.Variations is not null)
        {
            GlyphVariationScratch scratch = outline.VariationScratch;
            varied = (ushort)components;
            componentBase = scratch.ComponentTop;
            scratch.ReserveComponents(varied);
            at = cursor;
            for (int i = 0; i < varied; i++)
            {
                Component component = Component.Read(file, ref at);
                scratch.ComponentX[componentBase + i] = component.Argument1;
                scratch.ComponentY[componentBase + i] = component.Argument2;
            }

            Span<long> x = scratch.ComponentX.AsSpan(componentBase, varied);
            Span<long> y = scratch.ComponentY.AsSpan(componentBase, varied);
            FontError error = Vary(ref load, glyph, x, y, []);
            if (error != FontError.None)
            {
                return error;
            }

            scratch.ComponentTop = componentBase + varied;
        }

        int startPoint = outline.PointCount;
        at = cursor;
        for (int i = 0; i < components; i++)
        {
            Component component = Component.Read(file, ref at);
            if (i < varied && (component.Flags & ArgumentsAreOffsets) != 0)
            {
                GlyphVariationScratch scratch = outline.VariationScratch;
                component = component with
                {
                    Argument1 = (short)scratch.ComponentX[componentBase + i],
                    Argument2 = (short)scratch.ComponentY[componentBase + i],
                };
            }

            long originX = load.OriginX;
            long advanceX = load.AdvanceX;
            long linear = load.LinearAdvance;
            int basePoints = outline.PointCount;
            FontError error = LoadGlyph(ref load, component.Glyph, depth + 1);
            if (error != FontError.None)
            {
                return error;
            }

            if ((component.Flags & UseMyMetrics) == 0)
            {
                load.OriginX = originX;
                load.AdvanceX = advanceX;
                load.LinearAdvance = linear;
            }

            if (outline.PointCount == basePoints)
            {
                continue;
            }

            error = Place(outline, component, startPoint, basePoints);
            if (error != FontError.None)
            {
                return error;
            }
        }

        if (varied > 0)
        {
            outline.VariationScratch.ComponentTop = componentBase;
        }

        return FontError.None;
    }

    internal static long ArgumentsLength(ushort flags)
    {
        long size = 2;
        if ((flags & ArgumentsAreWords) != 0)
        {
            size += 2;
        }

        if ((flags & HasScale) != 0)
        {
            size += 2;
        }
        else if ((flags & HasXYScale) != 0)
        {
            size += 4;
        }
        else if ((flags & HasTwoByTwo) != 0)
        {
            size += 8;
        }

        return size;
    }

    // FreeType's TT_Process_Composite_Component: transforms the points the component added, then moves them by its
    // offset or so that its point lands on the composite's.
    private static FontError Place(FontGlyphOutline outline, Component component, int startPoint, int basePoints)
    {
        Span<long> xs = outline.WritableX[..outline.PointCount];
        Span<long> ys = outline.WritableY[..outline.PointCount];
        bool scaled = (component.Flags & (HasScale | HasXYScale | HasTwoByTwo)) != 0;
        if (scaled)
        {
            for (int i = basePoints; i < xs.Length; i++)
            {
                long x = xs[i];
                long y = ys[i];
                xs[i] = unchecked(FixedPoint.Multiply(x, component.XX) + FixedPoint.Multiply(y, component.XY));
                ys[i] = unchecked(FixedPoint.Multiply(x, component.YX) + FixedPoint.Multiply(y, component.YY));
            }
        }

        long dx;
        long dy;
        if ((component.Flags & ArgumentsAreOffsets) == 0)
        {
            uint parent = (uint)component.Argument1 + (uint)startPoint;
            uint child = (uint)component.Argument2 + (uint)basePoints;
            if (parent >= (uint)basePoints || child >= (uint)xs.Length)
            {
                return FontError.InvalidComposite;
            }

            dx = unchecked(xs[(int)parent] - xs[(int)child]);
            dy = unchecked(ys[(int)parent] - ys[(int)child]);
        }
        else
        {
            dx = component.Argument1;
            dy = component.Argument2;
            if (dx == 0 && dy == 0)
            {
                return FontError.None;
            }

            if (scaled && (component.Flags & ScaledComponentOffset) != 0)
            {
                dx = FixedPoint.Multiply(dx, FixedPoint.Hypot(component.XX, component.XY));
                dy = FixedPoint.Multiply(dy, FixedPoint.Hypot(component.YY, component.YX));
            }
        }

        if (dx != 0 || dy != 0)
        {
            for (int i = basePoints; i < xs.Length; i++)
            {
                xs[i] = unchecked(xs[i] + dx);
                ys[i] = unchecked(ys[i] + dy);
            }
        }

        return FontError.None;
    }

    // One component record: the glyph, its two arguments and its transform in 16.16.
    internal readonly record struct Component(
        ushort Flags, ushort Glyph, int Argument1, int Argument2, long XX, long YX, long XY, long YY)
    {
        private const long One = 0x10000;

        // A record already checked to lie within the glyph.
        public static Component Read(ReadOnlySpan<byte> file, ref long at)
        {
            int position = (int)at;
            ushort flags = BigEndian.UInt16(file, position);
            ushort glyph = BigEndian.UInt16(file, position + 2);
            position += 4;
            int argument1;
            int argument2;
            bool words = (flags & ArgumentsAreWords) != 0;
            bool offsets = (flags & ArgumentsAreOffsets) != 0;
            if (words)
            {
                argument1 = offsets ? BigEndian.Int16(file, position) : BigEndian.UInt16(file, position);
                argument2 = offsets ? BigEndian.Int16(file, position + 2) : BigEndian.UInt16(file, position + 2);
                position += 4;
            }
            else
            {
                argument1 = offsets ? (sbyte)file[position] : file[position];
                argument2 = offsets ? (sbyte)file[position + 1] : file[position + 1];
                position += 2;
            }

            long xx = One;
            long yy = One;
            long xy = 0;
            long yx = 0;
            if ((flags & HasScale) != 0)
            {
                xx = yy = Scale(file, position);
                position += 2;
            }
            else if ((flags & HasXYScale) != 0)
            {
                xx = Scale(file, position);
                yy = Scale(file, position + 2);
                position += 4;
            }
            else if ((flags & HasTwoByTwo) != 0)
            {
                xx = Scale(file, position);
                yx = Scale(file, position + 2);
                xy = Scale(file, position + 4);
                yy = Scale(file, position + 6);
                position += 8;
            }

            at = position;
            return new Component(flags, glyph, argument1, argument2, xx, yx, xy, yy);
        }

        // A 2.14 value as 16.16.
        private static long Scale(ReadOnlySpan<byte> file, int at) => BigEndian.Int16(file, at) * 4L;
    }
}
