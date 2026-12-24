using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Hints a TrueType face's glyphs by the face's own instructions, as the OpenType specification lays out: the font
/// program once, the control value program at each size, and each glyph's program on its points scaled to the size,
/// a composite's components each with their own and then the composite's. The glyph is loaded from glyf as it is
/// for the unhinted outline, with its four phantom points (origin, advance, top and bottom) after its contours, so
/// that instructions can fit its side bearings too. Makes nothing per glyph once its buffers have grown. Not thread
/// safe.
/// </summary>
internal sealed class InstructionHinter
{
    // The most glyphs a composite loads, nested, and the deepest nesting, as for the unhinted outline.
    private const int MaximumLoads = 1 << 20;
    private const int MaximumDepth = 100;
    private const int MaximumPoints = 0xFFFF;
    private const int PhantomPoints = 4;
    private const int HeaderLength = 10;

    // What a glyph's instructions may spend between them, in instructions and the points, bytes and stack slots
    // they go through: some hundred times what the most heavily hinted glyphs of real fonts take.
    private const long GlyphWorkBudget = 10_000_000;

    // head's flag that asks for sizes in whole pixels per em, as hinting is designed for.
    private const int IntegerScalingFlag = 8;

    // A simple glyph's point flags.
    private const byte OnCurve = 0x01;
    private const byte XShort = 0x02;
    private const byte YShort = 0x04;
    private const byte Repeat = 0x08;
    private const byte XSameOrPositive = 0x10;
    private const byte YSameOrPositive = 0x20;
    private const byte OverlapSimple = 0x40;

    // Old CJK fonts that build their glyphs from strokes placed by instructions, and draw nonsense without them. A
    // family name with any of these in it is one; those with nothing to tell them by are not caught.
    private static readonly string[] TrickyFamilies =
    [
        "cpop", "DFGirl-W6-WIN-BF", "DFGothic-EB", "DFGyoSho-Lt", "DFHei", "DFHSGothic-W5", "DFHSMincho-W3",
        "DFHSMincho-W7", "DFKaiSho-SB", "DFKaiShu", "DFKai-SB", "DFMing", "DLC", "HuaTianKaiTi?", "HuaTianSongTi?",
        "Ming(for ISO10646)", "MingLiU", "MingMedium", "PMingLiU", "MingLi43",
    ];

    private readonly ReadOnlyMemory<byte> _file;
    private readonly GlyphLocations _locations;
    private readonly MetricsTable _horizontalMetrics;
    private readonly MetricsTable _verticalMetrics;
    private readonly bool _hasVerticalMetrics;
    private readonly int _verticalAscender;
    private readonly int _verticalDescender;
    private readonly uint _glyphCount;
    private readonly int _unitsPerEm;
    private readonly bool _integerScaling;
    private readonly short[] _controlValues;
    private byte[] _fontProgram;
    private readonly byte[] _controlProgram;
    private readonly InstructionInterpreter _interpreter;
    private readonly int[] _ancestors = new int[MaximumDepth + 1];

    // The glyph being loaded: its points scaled and hinted, in 26.6, and their contours, components after components.
    private int[] _x = new int[64];
    private int[] _y = new int[64];
    private byte[] _tags = new byte[64];
    private int[] _contourEnds = new int[16];
    private int _pointCount;
    private int _contourCount;
    private byte[] _glyphProgram = new byte[256];
    private int _loads;

    // The phantom points of the glyph being loaded, in 26.6: origin, advance, top and bottom.
    private Phantoms _phantoms;

    private bool _fontProgramRun;
    private bool _fontProgramFailed;
    private bool _ready;
    private int _ppem;
    private int _scale;

    private InstructionHinter(FontFace face, in MaximumProfile profile, short[] controlValues, byte[] fontProgram,
        byte[] controlProgram)
    {
        _file = face.FileMemory;
        _locations = face.Locations;
        _horizontalMetrics = face.HorizontalMetrics;
        _glyphCount = (uint)face.GlyphCount;
        _unitsPerEm = face.UnitsPerEm;
        _controlValues = controlValues;
        _fontProgram = fontProgram;
        _controlProgram = controlProgram;
        IsTricky = IsTrickyFamily(face.FamilyName);
        _interpreter = new InstructionInterpreter(profile, controlValues.Length, face.GlyphCount);

        ReadOnlySpan<byte> file = _file.Span;
        SfntDirectory directory = face.Directory!;
        if (directory.TryFind(SfntTag.Head, out SfntTable head) && BigEndian.Fits(file.Length, head.Offset, 18))
        {
            _integerScaling = (BigEndian.UInt16(file, (int)head.Offset + 16) & IntegerScalingFlag) != 0;
        }

        if (MetricsHeader.Read(file, directory, SfntTag.VerticalHeader, out MetricsHeader vertical) == FontError.None
            && directory.TryFind(SfntTag.VerticalMetrics, out SfntTable vmtx))
        {
            _hasVerticalMetrics = true;
            _verticalMetrics = new MetricsTable(vmtx.Offset, vmtx.Length, vertical.MetricCount);
        }
        else if (Os2Table.Read(file, directory, out Os2Table os2) == FontError.None)
        {
            _verticalAscender = os2.TypoAscender;
            _verticalDescender = os2.TypoDescender;
        }
        else if (MetricsHeader.Read(file, directory, SfntTag.HorizontalHeader, out MetricsHeader horizontal)
            == FontError.None)
        {
            _verticalAscender = horizontal.Ascender;
            _verticalDescender = horizontal.Descender;
        }
    }

    /// <summary>Whether the face is one of the old fonts whose glyphs are wrong without their instructions.</summary>
    public bool IsTricky { get; }

    /// <summary>
    /// Whether the glyph loaded last says its contours overlap: a simple glyph's first flags, any component's, or a
    /// composite's first component's, as <see cref="FontGlyphOutline.Overlap"/> reads them.
    /// </summary>
    public bool Overlap { get; private set; }

    /// <summary>Whether the face has instructions: a font program, a control value program or glyph ones.</summary>
    public bool HasInstructions { get; private set; }

    /// <summary>The interpreter, for tests.</summary>
    internal InstructionInterpreter Interpreter => _interpreter;

    /// <summary>
    /// A hinter for <paramref name="face"/>, or null where it has no glyf outlines, its maxp is too short to say
    /// what the instructions need, or it is set away from its default instance (its variations aren't applied yet).
    /// </summary>
    public static InstructionHinter? Create(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (face.OutlineFormat != FontOutlineFormat.TrueType || face.Directory is null
            || (face.FaceFlags & FontFaceFlags.Variation) != 0 || face.UnitsPerEm <= 0)
        {
            return null;
        }

        ReadOnlySpan<byte> file = face.FileSpan;
        SfntDirectory directory = face.Directory;
        if (!ReadProfile(file, directory, out MaximumProfile profile))
        {
            return null;
        }

        short[] controlValues = ReadControlValues(file, directory);
        byte[] fontProgram = ReadTable(file, directory, SfntTag.FontProgram);
        byte[] controlProgram = ReadTable(file, directory, SfntTag.ControlValueProgram);
        var hinter = new InstructionHinter(face, profile, controlValues, fontProgram, controlProgram)
        {
            HasInstructions = fontProgram.Length > 0 || controlProgram.Length > 0 || profile.MaxSizeOfInstructions > 0,
        };
        return hinter;
    }

    /// <summary>
    /// Sets the size, <paramref name="height"/> in 26.6 pixels per em: rounded to whole pixels where the font asks,
    /// as nearly all do. Runs the font program the first time and the control value program at each new size; false
    /// where either fails, and then no glyph is hinted at the size.
    /// </summary>
    public bool SetSize(long height)
    {
        int ppem = (int)Math.Clamp((height + 32) >> 6, 1, 0x7FFF);
        int scale = _integerScaling
            ? InstructionMath.DivFix(ppem << 6, _unitsPerEm)
            : (int)FixedMath.DivFix(height, _unitsPerEm);
        if (ppem == _ppem && scale == _scale)
        {
            return _ready;
        }

        _ppem = ppem;
        _scale = scale;
        InstructionInterpreter interpreter = _interpreter;
        interpreter.PixelsPerEm = ppem;
        interpreter.PointSize = ppem * 64;
        interpreter.Scale = scale;
        interpreter.UnscaledScale = scale;
        interpreter.WorkBudget = GlyphWorkBudget;
        if (!_fontProgramRun)
        {
            _fontProgramRun = true;
            interpreter.StartState = GraphicsState.Default;
            if (interpreter.RunFontProgram(_fontProgram) != InstructionError.None)
            {
                _fontProgram = [];
                _fontProgramFailed = true;
            }
        }

        if (_fontProgramFailed)
        {
            _ready = false;
            return false;
        }

        // The control value program starts from the default state, a cleared twilight zone and storage, and the
        // control values scaled to the size.
        interpreter.StartState = GraphicsState.Default;
        interpreter.Twilight.Clear(interpreter.TwilightCount);
        interpreter.SizeStorage.Clear();
        Span<int> values = interpreter.SizeControlValues;
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = InstructionMath.MulFix(_controlValues[i], scale);
        }

        interpreter.WorkBudget = GlyphWorkBudget;
        InstructionError error = interpreter.RunControlProgram(_controlProgram);
        GraphicsState state = GraphicsState.Default;
        if (error == InstructionError.None)
        {
            state.KeepFromControlProgram(interpreter.State);
        }

        interpreter.StartState = state;
        _ready = error == InstructionError.None;
        return _ready;
    }

    /// <summary>
    /// Loads <paramref name="glyph"/> hinted at the size set into <paramref name="outline"/>, in 26.6 pixels with its
    /// origin at 0: false, the outline empty, where it can't be read or the size couldn't be set. The outline's
    /// advance is the hinted one.
    /// </summary>
    public bool LoadGlyph(uint glyph, GlyphOutline outline)
    {
        outline.PointCount = 0;
        outline.ContourCount = 0;
        if (!_ready || glyph >= _glyphCount)
        {
            return false;
        }

        InstructionInterpreter interpreter = _interpreter;

        // The control value program may turn hinting off, or the glyph programs' own settings, for the size.
        int control = interpreter.StartState.InstructControl;
        if ((control & 1) != 0)
        {
            return false;
        }

        if ((control & 2) != 0)
        {
            interpreter.StartState = GraphicsState.Default;
        }

        // Backward compatibility, unless the font says it was hinted for it or needs its instructions whole.
        interpreter.BackwardCompatibility = IsTricky ? 0 : (interpreter.StartState.InstructControl & 4) ^ 4;
        interpreter.BeginGlyph();
        interpreter.WorkBudget = GlyphWorkBudget;
        _pointCount = 0;
        _contourCount = 0;
        _loads = 0;
        Overlap = false;
        if (!Load(glyph, 0))
        {
            return false;
        }

        int originX = _phantoms.OriginX;
        outline.Resize(_pointCount, _contourCount);
        for (int i = 0; i < _pointCount; i++)
        {
            outline.X[i] = unchecked(_x[i] - originX);
            outline.Y[i] = _y[i];
            outline.Tags[i] = (byte)(_tags[i] & OnCurve);
        }

        _contourEnds.AsSpan(0, _contourCount).CopyTo(outline.ContourEnds);
        outline.PointCount = _pointCount;
        outline.ContourCount = _contourCount;
        outline.AdvanceX = unchecked(_phantoms.AdvanceX - _phantoms.OriginX);
        return true;
    }

    // One glyph, simple or composite, its points added to those loaded.
    private bool Load(uint glyph, int depth)
    {
        if (depth > MaximumDepth || glyph >= _glyphCount || ++_loads > MaximumLoads)
        {
            return false;
        }

        ReadOnlySpan<byte> file = _file.Span;
        long offset = _locations.Get(file, glyph, out long length);
        int contours = 0;
        int xMin = 0;
        int yMax = 0;
        long start = 0;
        if (length > 0)
        {
            if (_locations.GlyphsOffset == 0)
            {
                return false;
            }

            start = _locations.GlyphsOffset + offset;
            if (!BigEndian.Fits(file.Length, start, length) || length < HeaderLength)
            {
                return false;
            }

            contours = BigEndian.Int16(file, (int)start);
            if (contours != 0)
            {
                xMin = BigEndian.Int16(file, (int)start + 2);
                yMax = BigEndian.Int16(file, (int)start + 8);
            }
        }

        _horizontalMetrics.Get(file, glyph, out short leftBearing, out ushort advance);
        short topBearing;
        int advanceHeight;
        if (_hasVerticalMetrics)
        {
            _verticalMetrics.Get(file, glyph, out topBearing, out ushort height);
            advanceHeight = height;
        }
        else
        {
            topBearing = unchecked((short)(_verticalAscender - yMax));
            advanceHeight = (ushort)Math.Abs(_verticalAscender - _verticalDescender);
        }

        // The phantom points in font units; a grayscale renderer centres the vertical two on the advance.
        var unscaled = new Phantoms
        {
            OriginX = xMin - leftBearing,
            AdvanceX = xMin - leftBearing + advance,
            TopX = advance / 2,
            TopY = yMax + topBearing,
            BottomX = advance / 2,
            BottomY = yMax + topBearing - advanceHeight,
        };

        if (contours > 0)
        {
            return LoadSimple(unscaled, contours, start + HeaderLength, start + length);
        }

        _phantoms = Scale(unscaled);
        return contours == 0 || LoadComposite(glyph, depth, start, length);
    }

    private Phantoms Scale(in Phantoms unscaled) => new()
    {
        OriginX = InstructionMath.MulFix(unscaled.OriginX, _scale),
        OriginY = InstructionMath.MulFix(unscaled.OriginY, _scale),
        AdvanceX = InstructionMath.MulFix(unscaled.AdvanceX, _scale),
        AdvanceY = InstructionMath.MulFix(unscaled.AdvanceY, _scale),
        TopX = InstructionMath.MulFix(unscaled.TopX, _scale),
        TopY = InstructionMath.MulFix(unscaled.TopY, _scale),
        BottomX = InstructionMath.MulFix(unscaled.BottomX, _scale),
        BottomY = InstructionMath.MulFix(unscaled.BottomY, _scale),
    };

    // A simple glyph: its points read into the interpreter's zone with the phantom points after them, scaled,
    // hinted by its program, and added to those loaded.
    private bool LoadSimple(in Phantoms unscaled, int contours, long cursor, long limit)
    {
        ReadOnlySpan<byte> file = _file.Span;
        if (contours >= 0xFFF || cursor + (2L * contours) + 2 > limit)
        {
            return false;
        }

        GlyphZone zone = _interpreter.Points;
        zone.Reserve(PhantomPoints, contours);
        int last = -1;
        for (int i = 0; i < contours; i++)
        {
            int end = BigEndian.UInt16(file, (int)cursor);
            cursor += 2;
            if (end <= last)
            {
                return false;
            }

            zone.ContourEnds[i] = end;
            last = end;
        }

        int points = last + 1;
        if (_pointCount + points + PhantomPoints > MaximumPoints)
        {
            return false;
        }

        int instructions = BigEndian.UInt16(file, (int)cursor);
        cursor += 2;
        if (cursor + instructions > limit)
        {
            return false;
        }

        if (_glyphProgram.Length < instructions)
        {
            _glyphProgram = new byte[Math.Max(instructions, _glyphProgram.Length * 2)];
        }

        file.Slice((int)cursor, instructions).CopyTo(_glyphProgram);
        cursor += instructions;
        int total = points + PhantomPoints;
        zone.Reserve(total, contours);
        if (!ReadOutline(file, zone, points, cursor, limit, out byte firstFlags))
        {
            return false;
        }

        Overlap |= (firstFlags & OverlapSimple) != 0;

        unscaled.CopyTo(zone.UnscaledX, zone.UnscaledY, points);
        zone.Flags.AsSpan(points, PhantomPoints).Clear();
        int scale = _scale;
        for (int i = 0; i < total; i++)
        {
            zone.CurrentX[i] = InstructionMath.MulFix(zone.UnscaledX[i], scale);
            zone.CurrentY[i] = InstructionMath.MulFix(zone.UnscaledY[i], scale);
        }

        // Kept unrounded, for where backward compatibility leaves the phantom points as they were.
        _phantoms = Phantoms.From(zone, points);
        zone.PointCount = total;
        zone.ContourCount = contours;
        _interpreter.UnscaledScale = scale;
        _interpreter.IsComposite = false;
        Hint(zone, instructions);
        return Append(zone, points, contours);
    }

    // Runs a glyph's program on the zone, its original positions where its current ones are now, the phantom points
    // rounded to the pixel first; then takes the phantom points as the program left them, unless in backward
    // compatibility mode. A program that fails leaves the points where it stopped, as the rasterisers do.
    private void Hint(GlyphZone zone, int instructions)
    {
        int total = zone.PointCount;
        if (instructions > 0)
        {
            zone.CurrentX.AsSpan(0, total).CopyTo(zone.OriginalX);
            zone.CurrentY.AsSpan(0, total).CopyTo(zone.OriginalY);
        }

        int points = total - PhantomPoints;
        zone.CurrentX[points] = InstructionMath.PixelRound(zone.CurrentX[points]);
        zone.CurrentX[points + 1] = InstructionMath.PixelRound(zone.CurrentX[points + 1]);
        zone.CurrentY[points + 2] = InstructionMath.PixelRound(zone.CurrentY[points + 2]);
        zone.CurrentY[points + 3] = InstructionMath.PixelRound(zone.CurrentY[points + 3]);
        if (instructions > 0)
        {
            _interpreter.RunGlyphProgram(_glyphProgram, instructions);
        }

        if (_interpreter.BackwardCompatibility == 0)
        {
            _phantoms = Phantoms.From(zone, points);
        }
    }

    // Adds the zone's points, but the phantom points, and its contours to those loaded.
    private bool Append(GlyphZone zone, int points, int contours)
    {
        int basePoints = _pointCount;
        ReservePoints(basePoints + points);
        ReserveContours(_contourCount + contours);
        zone.CurrentX.AsSpan(0, points).CopyTo(_x.AsSpan(basePoints));
        zone.CurrentY.AsSpan(0, points).CopyTo(_y.AsSpan(basePoints));
        zone.Flags.AsSpan(0, points).CopyTo(_tags.AsSpan(basePoints));
        for (int i = 0; i < contours; i++)
        {
            _contourEnds[_contourCount + i] = zone.ContourEnds[i] + basePoints;
        }

        _pointCount += points;
        _contourCount += contours;
        return true;
    }

    // A simple glyph's flags and coordinates, into the zone's unscaled positions and flags.
    private static bool ReadOutline(
        ReadOnlySpan<byte> file, GlyphZone zone, int points, long cursor, long limit, out byte firstFlags)
    {
        firstFlags = 0;
        ReadOnlySpan<byte> glyph = file[..(int)limit];
        Span<byte> flags = zone.Flags.AsSpan(0, points);
        int at = (int)cursor;
        int flag = 0;
        while (flag < points)
        {
            if ((uint)at >= (uint)glyph.Length)
            {
                return false;
            }

            byte value = glyph[at++];
            if (flag == 0)
            {
                firstFlags = value;
            }

            flags[flag++] = value;
            if ((value & Repeat) != 0)
            {
                if ((uint)at >= (uint)glyph.Length)
                {
                    return false;
                }

                int count = glyph[at++];
                if (flag + count > points)
                {
                    return false;
                }

                flags.Slice(flag, count).Fill(value);
                flag += count;
            }
        }

        if (!ReadCoordinates(glyph, flags, zone.UnscaledX, XShort, XSameOrPositive, ref at)
            || !ReadCoordinates(glyph, flags, zone.UnscaledY, YShort, YSameOrPositive, ref at))
        {
            return false;
        }

        for (int i = 0; i < flags.Length; i++)
        {
            flags[i] &= OnCurve;
        }

        return true;
    }

    // One axis of a simple glyph's points: each a byte with its sign in the flags, the same as the last, or a word.
    private static bool ReadCoordinates(
        ReadOnlySpan<byte> glyph, ReadOnlySpan<byte> flags, int[] values, byte shortFlag, byte sameOrPositive,
        ref int at)
    {
        int value = 0;
        for (int i = 0; i < flags.Length; i++)
        {
            byte flag = flags[i];
            int delta = 0;
            if ((flag & shortFlag) != 0)
            {
                if ((uint)at >= (uint)glyph.Length)
                {
                    return false;
                }

                delta = glyph[at++];
                if ((flag & sameOrPositive) == 0)
                {
                    delta = -delta;
                }
            }
            else if ((flag & sameOrPositive) == 0)
            {
                if ((uint)at + 1 >= (uint)glyph.Length)
                {
                    return false;
                }

                delta = (short)((glyph[at] << 8) | glyph[at + 1]);
                at += 2;
            }

            value += delta;
            values[i] = value;
        }

        return true;
    }

    // A composite: each component loaded and hinted on its own, placed by its offset (rounded to the grid where it
    // asks) or by matching points, then the composite's own program run on all their points.
    private bool LoadComposite(uint glyph, int depth, long start, long length)
    {
        ReadOnlySpan<byte> file = _file.Span;
        for (int i = 0; i < depth; i++)
        {
            if (_ancestors[i] == (int)glyph)
            {
                return false;
            }
        }

        _ancestors[depth] = (int)glyph;
        long limit = start + length;
        long cursor = start + HeaderLength;
        long at = cursor;
        ushort flags;
        int components = 0;
        do
        {
            if (at + 4 > limit)
            {
                return false;
            }

            flags = BigEndian.UInt16(file, (int)at);
            if (BigEndian.UInt16(file, (int)at + 2) >= _glyphCount)
            {
                return false;
            }

            at += 4;
            long size = GlyphLoader.ArgumentsLength(flags);
            if (at + size > limit)
            {
                return false;
            }

            at += size;
            components++;
        }
        while ((flags & GlyphLoader.MoreComponents) != 0);

        Overlap |= (BigEndian.UInt16(file, (int)cursor) & GlyphLoader.OverlapCompound) != 0;
        long instructionsAt = at;
        int startPoint = _pointCount;
        int startContour = _contourCount;
        at = cursor;
        GlyphLoader.Component component = default;
        for (int i = 0; i < components; i++)
        {
            component = GlyphLoader.Component.Read(file, ref at);
            Phantoms phantoms = _phantoms;
            int basePoints = _pointCount;
            if (!Load(component.Glyph, depth + 1))
            {
                return false;
            }

            if ((component.Flags & GlyphLoader.UseMyMetrics) == 0)
            {
                _phantoms = phantoms;
            }

            if (_pointCount != basePoints && !Place(component, startPoint, basePoints))
            {
                return false;
            }
        }

        if ((component.Flags & GlyphLoader.HasInstructions) == 0 || _pointCount <= startPoint)
        {
            return true;
        }

        if (instructionsAt + 2 > limit)
        {
            return false;
        }

        int instructions = BigEndian.UInt16(file, (int)instructionsAt);
        if (instructions == 0)
        {
            return true;
        }

        if (instructions > length || instructionsAt + 2 + instructions > file.Length)
        {
            return false;
        }

        if (_glyphProgram.Length < instructions)
        {
            _glyphProgram = new byte[Math.Max(instructions, _glyphProgram.Length * 2)];
        }

        file.Slice((int)instructionsAt + 2, instructions).CopyTo(_glyphProgram);
        HintComposite(startPoint, startContour, instructions);
        return true;
    }

    // Runs a composite's program on its components' hinted points: they are its original positions, at a scale
    // of 1, with the phantom points after them; and copies the points back.
    private void HintComposite(int startPoint, int startContour, int instructions)
    {
        GlyphZone zone = _interpreter.Points;
        int points = _pointCount - startPoint;
        int contours = _contourCount - startContour;
        int total = points + PhantomPoints;
        zone.Reserve(total, contours);
        _x.AsSpan(startPoint, points).CopyTo(zone.CurrentX);
        _y.AsSpan(startPoint, points).CopyTo(zone.CurrentY);
        _tags.AsSpan(startPoint, points).CopyTo(zone.Flags);
        for (int i = 0; i < points; i++)
        {
            zone.Flags[i] &= unchecked((byte)~GlyphZone.Touched);
        }

        for (int i = 0; i < contours; i++)
        {
            zone.ContourEnds[i] = _contourEnds[startContour + i] - startPoint;
        }

        _phantoms.CopyTo(zone.CurrentX, zone.CurrentY, points);
        zone.Flags.AsSpan(points, PhantomPoints).Clear();
        zone.CurrentX.AsSpan(0, total).CopyTo(zone.UnscaledX);
        zone.CurrentY.AsSpan(0, total).CopyTo(zone.UnscaledY);
        zone.PointCount = total;
        zone.ContourCount = contours;
        _interpreter.UnscaledScale = 0x10000;
        _interpreter.IsComposite = true;
        Hint(zone, instructions);
        zone.CurrentX.AsSpan(0, points).CopyTo(_x.AsSpan(startPoint));
        zone.CurrentY.AsSpan(0, points).CopyTo(_y.AsSpan(startPoint));
        zone.Flags.AsSpan(0, points).CopyTo(_tags.AsSpan(startPoint));
    }

    // Transforms the points a component added and moves them by its offset, scaled to the size, or so that its
    // point lands on the composite's.
    private bool Place(in GlyphLoader.Component component, int startPoint, int basePoints)
    {
        bool scaled = (component.Flags
            & (GlyphLoader.HasScale | GlyphLoader.HasXYScale | GlyphLoader.HasTwoByTwo)) != 0;
        if (scaled)
        {
            int xx = (int)component.XX;
            int xy = (int)component.XY;
            int yx = (int)component.YX;
            int yy = (int)component.YY;
            for (int i = basePoints; i < _pointCount; i++)
            {
                int x = _x[i];
                int y = _y[i];
                _x[i] = unchecked(InstructionMath.MulFix(x, xx) + InstructionMath.MulFix(y, xy));
                _y[i] = unchecked(InstructionMath.MulFix(x, yx) + InstructionMath.MulFix(y, yy));
            }
        }

        int offsetX;
        int offsetY;
        if ((component.Flags & GlyphLoader.ArgumentsAreOffsets) == 0)
        {
            uint parent = (uint)component.Argument1 + (uint)startPoint;
            uint child = (uint)component.Argument2 + (uint)basePoints;
            if (parent >= (uint)basePoints || child >= (uint)_pointCount)
            {
                return false;
            }

            offsetX = unchecked(_x[parent] - _x[child]);
            offsetY = unchecked(_y[parent] - _y[child]);
        }
        else
        {
            offsetX = component.Argument1;
            offsetY = component.Argument2;
            if (offsetX == 0 && offsetY == 0)
            {
                return true;
            }

            if (scaled && (component.Flags & GlyphLoader.ScaledComponentOffset) != 0)
            {
                offsetX = (int)FixedPoint.Multiply(offsetX, FixedPoint.Hypot(component.XX, component.XY));
                offsetY = (int)FixedPoint.Multiply(offsetY, FixedPoint.Hypot(component.YY, component.YX));
            }

            offsetX = InstructionMath.MulFix(offsetX, _scale);
            offsetY = InstructionMath.MulFix(offsetY, _scale);
            if ((component.Flags & GlyphLoader.RoundToGrid) != 0)
            {
                if (_interpreter.BackwardCompatibility == 0)
                {
                    offsetX = InstructionMath.PixelRound(offsetX);
                }

                offsetY = InstructionMath.PixelRound(offsetY);
            }
        }

        if (offsetX != 0 || offsetY != 0)
        {
            for (int i = basePoints; i < _pointCount; i++)
            {
                _x[i] = unchecked(_x[i] + offsetX);
                _y[i] = unchecked(_y[i] + offsetY);
            }
        }

        return true;
    }

    private void ReservePoints(int points)
    {
        if (_x.Length < points)
        {
            int length = Math.Max(points, _x.Length * 2);
            Array.Resize(ref _x, length);
            Array.Resize(ref _y, length);
            Array.Resize(ref _tags, length);
        }
    }

    private void ReserveContours(int contours)
    {
        if (_contourEnds.Length < contours)
        {
            Array.Resize(ref _contourEnds, Math.Max(contours, _contourEnds.Length * 2));
        }
    }

    // maxp version 1.0's limits; a version 0.5 table, for CFF, has none and isn't hinted so.
    private static bool ReadProfile(ReadOnlySpan<byte> file, SfntDirectory directory, out MaximumProfile profile)
    {
        profile = default;
        const int Length = 32;
        if (!directory.TryFind(SfntTag.MaximumProfile, out SfntTable maxp)
            || !BigEndian.Fits(file.Length, maxp.Offset, Length)
            || BigEndian.UInt32(file, (int)maxp.Offset) < 0x10000)
        {
            return false;
        }

        int at = (int)maxp.Offset;
        profile = new MaximumProfile(
            MaxTwilightPoints: Math.Min((int)BigEndian.UInt16(file, at + 16), 0xFFFF - 4),
            MaxStorage: BigEndian.UInt16(file, at + 18),
            MaxFunctionDefs: Math.Max((int)BigEndian.UInt16(file, at + 20), 64),
            MaxInstructionDefs: BigEndian.UInt16(file, at + 22),
            MaxStackElements: BigEndian.UInt16(file, at + 24),
            MaxSizeOfInstructions: BigEndian.UInt16(file, at + 26),
            MaxComponentDepth: BigEndian.UInt16(file, at + 30));
        return true;
    }

    // cvt: 16-bit values in font units.
    private static short[] ReadControlValues(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.ControlValues, out SfntTable cvt)
            || !BigEndian.Fits(file.Length, cvt.Offset, cvt.Length))
        {
            return [];
        }

        var values = new short[cvt.Length / 2];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BigEndian.Int16(file, (int)cvt.Offset + (2 * i));
        }

        return values;
    }

    private static byte[] ReadTable(ReadOnlySpan<byte> file, SfntDirectory directory, uint tag)
    {
        if (!directory.TryFind(tag, out SfntTable table) || !BigEndian.Fits(file.Length, table.Offset, table.Length))
        {
            return [];
        }

        return file.Slice((int)table.Offset, (int)table.Length).ToArray();
    }

    // Whether the family is one of the tricky fonts, past the six capitals and a plus a PDF puts before a subset's
    // name.
    internal static bool IsTrickyFamily(string? family)
    {
        if (family is null)
        {
            return false;
        }

        ReadOnlySpan<char> name = family;
        if (name.Length > 7 && name[6] == '+' && IsSubsetTag(name[..6]))
        {
            name = name[7..];
        }

        foreach (string tricky in TrickyFamilies)
        {
            if (name.Contains(tricky, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSubsetTag(ReadOnlySpan<char> tag)
    {
        foreach (char letter in tag)
        {
            if (letter is < 'A' or > 'Z')
            {
                return false;
            }
        }

        return true;
    }

    // The four phantom points: the origin and the advance, along x at y 0 as the font gives them, and the top and
    // bottom, along y; instructions may move any of them either way.
    private struct Phantoms
    {
        public int OriginX;
        public int OriginY;
        public int AdvanceX;
        public int AdvanceY;
        public int TopX;
        public int TopY;
        public int BottomX;
        public int BottomY;

        // The phantom points as they stand after a zone's first points.
        public static Phantoms From(GlyphZone zone, int points)
        {
            return new Phantoms
            {
                OriginX = zone.CurrentX[points],
                OriginY = zone.CurrentY[points],
                AdvanceX = zone.CurrentX[points + 1],
                AdvanceY = zone.CurrentY[points + 1],
                TopX = zone.CurrentX[points + 2],
                TopY = zone.CurrentY[points + 2],
                BottomX = zone.CurrentX[points + 3],
                BottomY = zone.CurrentY[points + 3],
            };
        }

        public readonly void CopyTo(int[] x, int[] y, int points)
        {
            x[points] = OriginX;
            y[points] = OriginY;
            x[points + 1] = AdvanceX;
            y[points + 1] = AdvanceY;
            x[points + 2] = TopX;
            y[points + 2] = TopY;
            x[points + 3] = BottomX;
            y[points + 3] = BottomY;
        }
    }
}
