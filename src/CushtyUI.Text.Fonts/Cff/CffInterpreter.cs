// Follows FreeType 2.14.3's src/psaux/psintrp.c, the Adobe engine's charstring interpreter; src/psaux/psft.c and
// psfont.c, which set it up for a glyph; the outline builder of src/psaux/psobjs.c; and src/cff/cffgload.c's
// cff_slot_load (FreeType License; Adobe Systems Incorporated, David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// Runs a glyph's Type 2 charstring into an outline as FreeType's CFF driver does with the Adobe engine (CF2_Font):
/// the operators, the subroutines, seac's accented characters, CFF2's blends, the stem hints and the outline
/// builder's points, then cff_slot_load's metrics and font matrix. Kept on the font, with the state FreeType keeps
/// there, so a glyph's load allocates nothing once the arrays have grown.
/// </summary>
/// <remarks>
/// FreeType's build has stem darkening off and no synthetic emboldening, so the darkening, the offset of each
/// element and the winding check are not ported. Its random operator starts from a seed FreeType takes from
/// memory addresses, so a glyph that uses it can't come out as FreeType's.
/// </remarks>
internal sealed class CffInterpreter(CffFont font)
{
    // CF2_OPERAND_STACK_SIZE: a CFF charstring's stack; a CFF2 one's is the Top DICT's maxstack.
    private const int OperandStackSize = 48;

    // CF2_MAX_SUBR: subroutine calls nest at most this deep.
    private const int MaximumSubroutineDepth = 16;

    // FreeType's limit on the operators a charstring runs, against endless loops.
    private const uint InstructionLimit = 20_000_000;

    // The outline's limits, FT_OUTLINE_POINTS_MAX and FT_OUTLINE_CONTOURS_MAX.
    private const int MaximumPoints = ushort.MaxValue;
    private const int MaximumContours = ushort.MaxValue;

    // The unhinted engine works at 1/64 of a unit and the builder keeps a point in whole units, shifted by 10.
    private const int UnhintedScale = 0x400;
    private const int PointShift = 10;

    // CF2_MAX_SIZE: the engine's 16.16 numbers hold a glyph of at most 2000 pixels an em.
    private const int MaximumSize = 2000 << 16;

    // FT_CURVE_TAG_ON and FT_CURVE_TAG_CUBIC.
    private const byte OnCurve = 1;
    private const byte CubicControl = 2;

    // The one-byte Type 2 operators.
    private const byte Reserved0 = 0;
    private const byte HorizontalStem = 1;
    private const byte Reserved2 = 2;
    private const byte VerticalStem = 3;
    private const byte VerticalMoveTo = 4;
    private const byte RelativeLineTo = 5;
    private const byte HorizontalLineTo = 6;
    private const byte VerticalLineTo = 7;
    private const byte RelativeCurveTo = 8;
    private const byte ClosePath = 9;
    private const byte CallSubroutine = 10;
    private const byte Return = 11;
    private const byte Escape = 12;
    private const byte SideBearingAndWidth = 13;
    private const byte EndCharacter = 14;
    private const byte VariationIndex = 15;
    private const byte Blend = 16;
    private const byte Reserved17 = 17;
    private const byte HorizontalStemWithMask = 18;
    private const byte HintMask = 19;
    private const byte CounterMask = 20;
    private const byte RelativeMoveTo = 21;
    private const byte HorizontalMoveTo = 22;
    private const byte VerticalStemWithMask = 23;
    private const byte CurveThenLine = 24;
    private const byte LinesThenCurve = 25;
    private const byte VerticalCurves = 26;
    private const byte HorizontalCurves = 27;
    private const byte ShortInteger = 28;
    private const byte CallGlobalSubroutine = 29;
    private const byte VerticalHorizontalCurves = 30;
    private const byte HorizontalVerticalCurves = 31;

    // The escaped operators, after 12.
    private const byte DotSection = 0;
    private const byte And = 3;
    private const byte Or = 4;
    private const byte Not = 5;
    private const byte Reserved8 = 8;
    private const byte Absolute = 9;
    private const byte Add = 10;
    private const byte Subtract = 11;
    private const byte Divide = 12;
    private const byte Reserved13 = 13;
    private const byte Negate = 14;
    private const byte EqualTo = 15;
    private const byte Pop = 17;
    private const byte Drop = 18;
    private const byte Reserved19 = 19;
    private const byte Put = 20;
    private const byte Get = 21;
    private const byte IfElse = 22;
    private const byte Random = 23;
    private const byte Multiply = 24;
    private const byte Reserved25 = 25;
    private const byte SquareRoot = 26;
    private const byte Duplicate = 27;
    private const byte Exchange = 28;
    private const byte Index = 29;
    private const byte Roll = 30;
    private const byte Reserved31 = 31;
    private const byte Reserved32 = 32;
    private const byte HorizontalFlex = 34;
    private const byte Flex = 35;
    private const byte HorizontalFlex1 = 36;
    private const byte Flex1 = 37;
    private const byte FirstReservedEscape = 38;

    // The size of the transient array put and get use, CF2_STORAGE_SIZE.
    private const int StorageSize = 32;

    private readonly CffFont _font = font;
    private readonly CffCharstringRun _glyphRun = new();
    private readonly CffCharstringRun _componentRun = new();

    // The interpreter's own blend vector, CF2_Font's blend, apart from the Private DICT's.
    private readonly CffBlend _blend = new();
    private long[] _normalized = new long[4];
    private int _normalizedLength;
    private bool _isCff2;
    private bool _hasVariations;
    private uint _variationIndex;

    private CffSubFont _subFont = null!;
    private long[] _localSubroutines = [];
    private uint _localSubroutineCount;
    private int _localBias;
    private int _globalBias;
    private int _nominalWidth;
    private int _defaultWidth;
    private int _stackSize;

    // The outline builder, PS_Builder.
    private FontGlyphOutline _outline = null!;
    private bool _pathBegun;

    public readonly CffBlues Blues = new();

    /// <summary>The first error of the glyph's run, CF2_Font's error; the run stops at it.</summary>
    public FontError Error { get; private set; }

    /// <summary>Whether the hint maps move the points, CF2_Font's hinted.</summary>
    public bool Hinted { get; private set; }

    /// <summary>The scale from character space to the engine's device space, its transform's a.</summary>
    public int ScaleX { get; private set; }

    /// <summary>The vertical scale, its transform's d.</summary>
    public int ScaleY { get; private set; }

    private ReadOnlySpan<long> Normalized => _normalized.AsSpan(0, _normalizedLength);

    /// <summary>Records an error, unless one is already recorded.</summary>
    public void SetError(FontError error)
    {
        if (Error == FontError.None)
        {
            Error = error;
        }
    }

    /// <summary>
    /// cff_slot_load: the glyph's outline, then its advance from hmtx, varied by HVAR, or from the charstring, the
    /// font matrix applied, and the box round it. In font units where the load has no scales (FT_LOAD_NO_SCALE);
    /// else in 26.6 pixels, hinted by the engine where the load asks for it.
    /// </summary>
    public FontError Load(ReadOnlySpan<byte> file, uint glyph, in CffGlyphLoad load)
    {
        FontGlyphOutline outline = load.Outline;
        outline.Clear();
        if (glyph >= load.GlyphCount)
        {
            return FontError.InvalidGlyphIndex;
        }

        // A pure CID-keyed font's glyphs are asked for by CID; CID 0 is glyph 0.
        if (_font.IsCidKeyed && _font.CidGlyphs is { } cids)
        {
            if (glyph != 0)
            {
                glyph = glyph < cids.Length ? cids[glyph] : 0U;
                if (glyph == 0)
                {
                    return FontError.InvalidGlyphIndex;
                }
            }
        }
        else if (glyph >= _font.GlyphCount)
        {
            return FontError.InvalidGlyphIndex;
        }

        // The size's scales, and a Font DICT's matrix, already multiplied by the Top DICT's, and its scale where its
        // units differ.
        bool scaled = load.XScale != 0;
        bool hinting = scaled && load.Hinting;
        long xScale = scaled ? load.XScale : 0x10000;
        long yScale = scaled ? load.YScale : 0x10000;
        bool forceScaling = false;
        CffFontDict matrix = _font.TopFont.FontDict;
        CffSubFont[] subFonts = _font.SubFonts;
        if (subFonts.Length != 0)
        {
            int fd = Math.Min(_font.FontDictOf(file, glyph), subFonts.Length - 1);
            long topUnits = (long)_font.TopFont.FontDict.UnitsPerEm;
            long subUnits = (long)subFonts[fd].FontDict.UnitsPerEm;
            matrix = subFonts[fd].FontDict;
            if (topUnits != subUnits)
            {
                xScale = FixedMath.MulDiv(xScale, topUnits, subUnits);
                yScale = FixedMath.MulDiv(yScale, topUnits, subUnits);
                forceScaling = true;
            }
        }

        FontError error = Prepare(file, glyph);
        if (error != FontError.None)
        {
            return error;
        }

        error = _font.Charstrings.Element(file, glyph, out long at, out long length);
        if (error != FontError.None)
        {
            return error;
        }

        _outline = outline;
        var scales = new CffScales(xScale, yScale, hinting, scaled, load.UnitsPerEm);
        error = ParseCharstrings(file, at, length, load.Normalized, scales, out int glyphWidth);

        // The engine's 16.16 numbers can't hold a glyph past 2000 pixels an em: unhinted, the outline is scaled
        // up after.
        if (error == FontError.GlyphTooBig)
        {
            hinting = false;
            forceScaling = true;
            scales = scales with { Hinting = false };
            error = ParseCharstrings(file, at, length, load.Normalized, scales, out glyphWidth);
        }

        if (error != FontError.None)
        {
            outline.Clear();
            return error;
        }

        var metrics = new CffMetricsScale(xScale, yScale, scaled || forceScaling, hinting);
        SetMetrics(file, glyph, in load, glyphWidth, matrix, metrics);
        return FontError.None;
    }

    // cff_decoder_prepare: the glyph's Font DICT, its local subroutines and its widths.
    private FontError Prepare(ReadOnlySpan<byte> file, uint glyph)
    {
        CffSubFont subFont = _font.TopFont;
        CffSubFont[] subFonts = _font.SubFonts;
        if (subFonts.Length != 0)
        {
            byte fd = _font.FontDictOf(file, glyph);
            if (fd >= subFonts.Length)
            {
                return FontError.InvalidFileFormat;
            }

            subFont = subFonts[fd];
        }

        int charstringType = _font.TopFont.FontDict.CharstringType;
        _subFont = subFont;
        _localSubroutines = subFont.LocalSubroutines;
        _localSubroutineCount = subFont.LocalSubroutineCount;
        _localBias = ComputeBias(charstringType, _localSubroutineCount);
        _globalBias = ComputeBias(charstringType, _font.GlobalSubroutineCount);
        return FontError.None;
    }

    // cff_compute_bias: what a subroutine's number is offset by.
    private static int ComputeBias(int charstringType, uint count)
    {
        if (charstringType == 1)
        {
            return 0;
        }

        if (count < 1240)
        {
            return 107;
        }

        return count < 33900 ? 1131 : 32768;
    }

    // cf2_decoder_parse_charstrings, cf2_getScaleAndHintFlag and cf2_getGlyphOutline: the outline, closed, and the
    // charstring's width. Hinted, the engine works in pixels, at the size's scale divided by 64 and rounded; else
    // at 1/64 of a font unit, which cff_slot_load scales. Any error in the run is FreeType's Invalid_File_Format.
    private FontError ParseCharstrings(
        ReadOnlySpan<byte> file,
        long at,
        long length,
        ReadOnlySpan<long> normalized,
        in CffScales scales,
        out int glyphWidth)
    {
        glyphWidth = 0;
        Hinted = scales.Hinting;
        if (Hinted)
        {
            ScaleX = unchecked((int)scales.X + 32) / 64;
            ScaleY = unchecked((int)scales.Y + 32) / 64;
        }
        else
        {
            ScaleX = UnhintedScale;
            ScaleY = UnhintedScale;
        }

        if (scales.Scaled)
        {
            FontError error = CheckTransform(ScaleX, ScaleY, scales.UnitsPerEm);
            if (error != FontError.None)
            {
                return error;
            }
        }

        SetUp(file, normalized);
        var charstring = new CffBuffer { Start = at, Position = at, End = at + length };
        _outline.PointCount = 0;
        _outline.ContourCount = 0;
        _pathBegun = false;
        int width = 0;
        Run(file, _glyphRun, charstring, false, 0, 0, ref width);
        if (Error != FontError.None)
        {
            return FontError.InvalidFileFormat;
        }

        CloseContour();
        glyphWidth = CffFixed.ToInt(width);
        return FontError.None;
    }

    // cf2_checkTransform: a scale the engine's 16.16 numbers can hold.
    private static FontError CheckTransform(int scaleX, int scaleY, int unitsPerEm)
    {
        if (scaleX <= 0 || scaleY <= 0)
        {
            return FontError.InvalidSizeHandle;
        }

        if (unitsPerEm > 0x7FFF)
        {
            return FontError.GlyphTooBig;
        }

        int maximumScale = CffFixed.DivFix(MaximumSize, CffFixed.FromInt(unitsPerEm));
        return scaleX > maximumScale || scaleY > maximumScale ? FontError.GlyphTooBig : FontError.None;
    }

    // cf2_font_setup: a CFF2 font's Private DICT read again at the face's coordinates where its blend wasn't built
    // for them, whose error FreeType ignores; the blues of the subfont at the scale. FreeType keeps the blues from
    // glyph to glyph until the subfont, size or scale changes; made again each glyph, they come out the same.
    private void SetUp(ReadOnlySpan<byte> file, ReadOnlySpan<long> normalized)
    {
        Error = FontError.None;
        _isCff2 = _font.IsCff2;
        _hasVariations = _font.VariationStore.Data.Length != 0;
        if (_hasVariations)
        {
            CffPrivateDict priv = _subFont.PrivateDict;
            if (_subFont.Blend.NeedsBuilding(priv.VariationIndex, normalized))
            {
                _ = _font.LoadPrivateDict(file, _subFont, normalized);
            }

            _blend.Used = false;
            _variationIndex = _subFont.PrivateDict.VariationIndex;
            if (normalized.Length > _normalized.Length)
            {
                _normalized = new long[normalized.Length];
            }

            normalized.CopyTo(_normalized);
            _normalizedLength = normalized.Length;
        }

        CffPrivateDict privateDict = _subFont.PrivateDict;
        _nominalWidth = CffFixed.FromInt(privateDict.NominalWidth);
        _defaultWidth = CffFixed.FromInt(privateDict.DefaultWidth);
        _stackSize = _isCff2 ? (int)_font.TopFont.FontDict.MaximumStack : OperandStackSize;
        Blues.Init(privateDict, ScaleY);
    }

    // cf2_interpT2CharString: one charstring, the glyph's or, for seac, a component's at an offset.
    private void Run(
        ReadOnlySpan<byte> file,
        CffCharstringRun run,
        CffBuffer charstring,
        bool doingSeac,
        int x,
        int y,
        ref int width)
    {
        run.Init(this, _stackSize, y);
        CffOperandStack stack = run.Stack;
        bool haveWidth = _isCff2;
        width = _defaultWidth;
        if (Error != FontError.None)
        {
            return;
        }

        run.Subroutines[0] = charstring;
        int depth = 0;
        uint instructionsLeft = InstructionLimit;
        while (true)
        {
            ref CffBuffer buffer = ref run.Subroutines[depth];
            byte operation;
            if (buffer.IsEnd)
            {
                // The end of a subroutine returns from it, and the end of the charstring ends the glyph.
                operation = depth != 0 ? Return : EndCharacter;
            }
            else
            {
                operation = buffer.ReadByte(file);
                if ((operation == Return || operation == EndCharacter) && _isCff2)
                {
                    operation = Reserved0;
                }
            }

            if (Error != FontError.None)
            {
                return;
            }

            instructionsLeft--;
            if (instructionsLeft == 0)
            {
                SetError(FontError.InvalidOutline);
                return;
            }

            switch (operation)
            {
                case Reserved0:
                case Reserved2:
                case Reserved17:
                case ClosePath:
                case SideBearingAndWidth:
                    break;
                case VariationIndex:
                    if (!_isCff2)
                    {
                        break;
                    }

                    if (_blend.Used)
                    {
                        SetError(FontError.InvalidOutline);
                        return;
                    }

                    int index = stack.PopInt();
                    if (index >= 0)
                    {
                        _variationIndex = (uint)index;
                    }

                    break;
                case Blend:
                    if (!_isCff2)
                    {
                        break;
                    }

                    if (!DoBlend(stack))
                    {
                        return;
                    }

                    continue;
                case HorizontalStemWithMask:
                case HorizontalStem:
                    if (!run.HintMask.IsValid)
                    {
                        DoStems(stack, run.HorizontalStems, ref width, ref haveWidth);
                    }

                    break;
                case VerticalStemWithMask:
                case VerticalStem:
                    if (!run.HintMask.IsValid)
                    {
                        DoStems(stack, run.VerticalStems, ref width, ref haveWidth);
                    }

                    break;
                case VerticalMoveTo:
                    TakeWidth(stack, 1, ref width, ref haveWidth);
                    y = unchecked(y + stack.PopFixed());
                    run.MoveTo(x, y);
                    break;
                case HorizontalMoveTo:
                    TakeWidth(stack, 1, ref width, ref haveWidth);
                    x = unchecked(x + stack.PopFixed());
                    run.MoveTo(x, y);
                    break;
                case RelativeMoveTo:
                    TakeWidth(stack, 2, ref width, ref haveWidth);
                    y = unchecked(y + stack.PopFixed());
                    x = unchecked(x + stack.PopFixed());
                    run.MoveTo(x, y);
                    break;
                case RelativeLineTo:
                    RelativeLines(stack, run, ref x, ref y);
                    break;
                case HorizontalLineTo:
                case VerticalLineTo:
                    AlternatingLines(stack, run, operation == HorizontalLineTo, ref x, ref y);
                    break;
                case CurveThenLine:
                case RelativeCurveTo:
                    RelativeCurves(stack, run, operation == CurveThenLine, ref x, ref y);
                    break;
                case LinesThenCurve:
                    LinesAndCurve(stack, run, ref x, ref y);
                    break;
                case VerticalCurves:
                case HorizontalCurves:
                    AlignedCurves(stack, run, operation == HorizontalCurves, ref x, ref y);
                    break;
                case VerticalHorizontalCurves:
                case HorizontalVerticalCurves:
                    AlternatingCurves(stack, run, operation == HorizontalVerticalCurves, ref x, ref y);
                    break;
                case CallGlobalSubroutine:
                case CallSubroutine:
                    if (!Call(stack, run, depth, operation == CallGlobalSubroutine))
                    {
                        return;
                    }

                    depth++;
                    continue;
                case Return:
                    if (depth < 1)
                    {
                        SetError(FontError.InvalidOutline);
                        return;
                    }

                    depth--;
                    continue;
                case Escape:
                    if (RunEscape(file, ref buffer, stack, run, ref x, ref y))
                    {
                        break;
                    }

                    continue;
                case EndCharacter:
                    EndGlyph(file, stack, run, doingSeac, ref width, ref haveWidth);
                    return;
                case CounterMask:
                case HintMask:
                    ReadMask(file, ref buffer, stack, run, operation == HintMask, ref width, ref haveWidth);
                    break;
                case ShortInteger:
                    int high = buffer.ReadByte(file);
                    int low = buffer.ReadByte(file);
                    stack.PushInt((short)((high << 8) | low));
                    continue;
                default:
                    PushNumber(file, ref buffer, stack, operation);
                    continue;
            }

            stack.Clear();
        }
    }

    // A moveto's operands past the count it takes start with the width, which only the first stack-clearing
    // operator may give.
    private void TakeWidth(CffOperandStack stack, int operands, ref int width, ref bool haveWidth)
    {
        if (stack.Count > operands && !haveWidth)
        {
            width = unchecked(stack.GetReal(0) + _nominalWidth);
        }

        haveWidth = true;
    }

    // cf2_doStems: pairs of edges, each relative to the one before, after the width if the count is odd.
    private void DoStems(CffOperandStack stack, CffStemHints stems, ref int width, ref bool haveWidth)
    {
        uint count = (uint)stack.Count;
        bool hasWidth = (count & 1) != 0;
        if (hasWidth && !haveWidth)
        {
            width = unchecked(stack.GetReal(0) + _nominalWidth);
        }

        int position = 0;
        for (uint i = hasWidth ? 1U : 0U; i < count; i += 2)
        {
            var stem = default(CffStemHint);
            position = unchecked(position + stack.GetReal(i));
            stem.Min = position;
            position = unchecked(position + stack.GetReal(i + 1));
            stem.Max = position;
            stems.Push(stem);
        }

        stack.Clear();
        haveWidth = true;
    }

    // The blend operator: the vector built for the coordinates and vsindex, then cf2_doBlend, which leaves each
    // default value plus its deltas, each times its region's weight.
    private bool DoBlend(CffOperandStack stack)
    {
        if (!_hasVariations)
        {
            SetError(FontError.InvalidOutline);
            return false;
        }

        if (_blend.NeedsBuilding(_variationIndex, Normalized))
        {
            FontError error = _blend.Build(_font.VariationStore, _variationIndex, Normalized);
            if (error != FontError.None)
            {
                SetError(error);
                return false;
            }
        }

        uint blends = unchecked((uint)stack.PopInt());
        if (blends > (uint)_stackSize)
        {
            SetError(FontError.InvalidOutline);
            return false;
        }

        ReadOnlySpan<int> weights = _blend.Vector;
        unchecked
        {
            uint operands = blends * (uint)weights.Length;
            uint first = (uint)stack.Count - operands;
            uint delta = first + blends;
            for (uint i = 0; i < blends; i++)
            {
                int sum = stack.GetReal(i + first);
                for (int j = 1; j < weights.Length; j++)
                {
                    sum += CffFixed.MulFix(weights[j], stack.GetReal(delta++));
                }

                stack.SetReal(i + first, sum);
            }

            stack.Pop(operands - blends);
        }

        _blend.Used = true;
        return true;
    }

    // rlineto: lines by pairs of deltas.
    private static void RelativeLines(CffOperandStack stack, CffCharstringRun run, ref int x, ref int y)
    {
        uint count = (uint)stack.Count;
        for (uint i = 0; i < count; i += 2)
        {
            x = unchecked(x + stack.GetReal(i));
            y = unchecked(y + stack.GetReal(i + 1));
            run.LineTo(x, y);
        }

        stack.Clear();
    }

    // hlineto and vlineto: lines turning between horizontal and vertical.
    private static void AlternatingLines(
        CffOperandStack stack, CffCharstringRun run, bool horizontal, ref int x, ref int y)
    {
        uint count = (uint)stack.Count;
        for (uint i = 0; i < count; i++)
        {
            int delta = stack.GetReal(i);
            if (horizontal)
            {
                x = unchecked(x + delta);
            }
            else
            {
                y = unchecked(y + delta);
            }

            horizontal = !horizontal;
            run.LineTo(x, y);
        }

        stack.Clear();
    }

    // rrcurveto, and rcurveline, which ends with a line.
    private static void RelativeCurves(
        CffOperandStack stack, CffCharstringRun run, bool endsWithLine, ref int x, ref int y)
    {
        uint count = (uint)stack.Count;
        uint operand = 0;
        while (operand + 6 <= count)
        {
            Curve(stack, run, operand, ref x, ref y);
            operand += 6;
        }

        if (endsWithLine)
        {
            x = unchecked(x + stack.GetReal(operand));
            y = unchecked(y + stack.GetReal(operand + 1));
            run.LineTo(x, y);
        }

        stack.Clear();
    }

    // A curve of three relative points from the operands at i.
    private static void Curve(CffOperandStack stack, CffCharstringRun run, uint operand, ref int x, ref int y)
    {
        unchecked
        {
            int x1 = stack.GetReal(operand) + x;
            int y1 = stack.GetReal(operand + 1) + y;
            int x2 = stack.GetReal(operand + 2) + x1;
            int y2 = stack.GetReal(operand + 3) + y1;
            int x3 = stack.GetReal(operand + 4) + x2;
            int y3 = stack.GetReal(operand + 5) + y2;
            run.CurveTo(x1, y1, x2, y2, x3, y3);
            x = x3;
            y = y3;
        }
    }

    // rlinecurve: lines, then a curve of the last six operands.
    private static void LinesAndCurve(CffOperandStack stack, CffCharstringRun run, ref int x, ref int y)
    {
        uint count = (uint)stack.Count;
        uint operand = 0;
        while (operand + 6 < count)
        {
            x = unchecked(x + stack.GetReal(operand));
            y = unchecked(y + stack.GetReal(operand + 1));
            run.LineTo(x, y);
            operand += 2;
        }

        while (operand < count)
        {
            Curve(stack, run, operand, ref x, ref y);
            operand += 6;
        }

        stack.Clear();
    }

    // vvcurveto and hhcurveto: curves starting and ending in one direction, the first perhaps with a delta across.
    private static void AlignedCurves(
        CffOperandStack stack, CffCharstringRun run, bool horizontal, ref int x, ref int y)
    {
        uint countGiven = (uint)stack.Count;
        uint count = countGiven & ~2U;
        uint operand = countGiven - count;
        unchecked
        {
            while (operand < count)
            {
                int across = horizontal ? y : x;
                if (((count - operand) & 1) != 0)
                {
                    across += stack.GetReal(operand);
                    operand++;
                }

                int x1;
                int y1;
                int x2;
                int y2;
                int x3;
                int y3;
                if (horizontal)
                {
                    y1 = across;
                    x1 = stack.GetReal(operand) + x;
                    x2 = stack.GetReal(operand + 1) + x1;
                    y2 = stack.GetReal(operand + 2) + y1;
                    x3 = stack.GetReal(operand + 3) + x2;
                    y3 = y2;
                }
                else
                {
                    x1 = across;
                    y1 = stack.GetReal(operand) + y;
                    x2 = stack.GetReal(operand + 1) + x1;
                    y2 = stack.GetReal(operand + 2) + y1;
                    x3 = x2;
                    y3 = stack.GetReal(operand + 3) + y2;
                }

                run.CurveTo(x1, y1, x2, y2, x3, y3);
                x = x3;
                y = y3;
                operand += 4;
            }
        }

        stack.Clear();
    }

    // vhcurveto and hvcurveto: curves turning between horizontal and vertical, the last perhaps with a delta across.
    private static void AlternatingCurves(
        CffOperandStack stack, CffCharstringRun run, bool horizontal, ref int x, ref int y)
    {
        uint countGiven = (uint)stack.Count;
        uint count = countGiven & ~2U;
        uint operand = countGiven - count;
        unchecked
        {
            while (operand < count)
            {
                int x1;
                int y1;
                int x2;
                int y2;
                int x3;
                int y3;
                if (horizontal)
                {
                    x1 = stack.GetReal(operand) + x;
                    y1 = y;
                    x2 = stack.GetReal(operand + 1) + x1;
                    y2 = stack.GetReal(operand + 2) + y1;
                    y3 = stack.GetReal(operand + 3) + y2;
                    x3 = x2;
                    if (count - operand == 5)
                    {
                        x3 = stack.GetReal(operand + 4) + x2;
                        operand++;
                    }
                }
                else
                {
                    x1 = x;
                    y1 = stack.GetReal(operand) + y;
                    x2 = stack.GetReal(operand + 1) + x1;
                    y2 = stack.GetReal(operand + 2) + y1;
                    x3 = stack.GetReal(operand + 3) + x2;
                    y3 = y2;
                    if (count - operand == 5)
                    {
                        y3 = stack.GetReal(operand + 4) + y2;
                        operand++;
                    }
                }

                horizontal = !horizontal;
                run.CurveTo(x1, y1, x2, y2, x3, y3);
                x = x3;
                y = y3;
                operand += 4;
            }
        }

        stack.Clear();
    }

    // callsubr and callgsubr: the subroutine's bytes pushed on the run's buffers, its number biased; too deep a
    // call or a number past the subroutines is an error.
    private bool Call(CffOperandStack stack, CffCharstringRun run, int depth, bool global)
    {
        if (depth >= MaximumSubroutineDepth)
        {
            SetError(FontError.InvalidOutline);
            return false;
        }

        int number = stack.PopInt();
        long[] starts = global ? _font.GlobalSubroutines : _localSubroutines;
        uint count = global ? _font.GlobalSubroutineCount : _localSubroutineCount;
        uint index = unchecked((uint)(number + (global ? _globalBias : _localBias)));
        if (index >= count)
        {
            SetError(FontError.InvalidOutline);
            return false;
        }

        ref CffBuffer target = ref run.Subroutines[depth + 1];
        target.Start = starts[index];
        target.Position = starts[index];
        target.End = starts[index + 1];
        return true;
    }

    // The escaped operators; whether the stack is cleared after, as it is after most operators but not after
    // arithmetic. FreeType runs flex in CFF2 too, but no other escaped operator there.
    private bool RunEscape(
        ReadOnlySpan<byte> file,
        ref CffBuffer buffer,
        CffOperandStack stack,
        CffCharstringRun run,
        ref int x,
        ref int y)
    {
        byte operation = buffer.ReadByte(file);
        switch (operation)
        {
            case HorizontalFlex:
                DoFlex(stack, run, HorizontalFlexReads, false, ref x, ref y);
                return false;
            case Flex:
                DoFlex(stack, run, FlexReads, false, ref x, ref y);
                return true;
            case HorizontalFlex1:
                DoFlex(stack, run, HorizontalFlex1Reads, false, ref x, ref y);
                return false;
            case Flex1:
                DoFlex(stack, run, Flex1Reads, true, ref x, ref y);
                return false;
            case Reserved8:
            case Reserved13:
            case Reserved19:
            case Reserved25:
            case Reserved31:
            case Reserved32:
                return true;
        }

        if (_isCff2 || operation >= FirstReservedEscape)
        {
            return true;
        }

        return !Arithmetic(stack, run.Storage, operation);
    }

    // The arithmetic and storage operators of CFF; false for an operator that isn't one, dotsection and the
    // Type 1 operators among them, which do nothing in CFF and clear the stack.
    private bool Arithmetic(CffOperandStack stack, int[] storage, byte operation)
    {
        switch (operation)
        {
            case And:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushInt(first != 0 && second != 0 ? 1 : 0);
                    return true;
                }

            case Or:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushInt(first != 0 || second != 0 ? 1 : 0);
                    return true;
                }

            case Not:
                stack.PushInt(stack.PopFixed() == 0 ? 1 : 0);
                return true;
            case Absolute:
                {
                    int value = stack.PopFixed();
                    stack.PushFixed(value == int.MinValue ? CffFixed.Maximum : Math.Abs(value));
                    return true;
                }

            case Add:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushFixed(unchecked(first + second));
                    return true;
                }

            case Subtract:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushFixed(unchecked(first - second));
                    return true;
                }

            case Divide:
                {
                    int divisor = stack.PopFixed();
                    int dividend = stack.PopFixed();
                    stack.PushFixed(CffFixed.DivFix(dividend, divisor));
                    return true;
                }

            case Negate:
                {
                    int value = stack.PopFixed();
                    stack.PushFixed(value == int.MinValue ? CffFixed.Maximum : -value);
                    return true;
                }

            case EqualTo:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushInt(first == second ? 1 : 0);
                    return true;
                }

            case Pop:
                // A Type 1 operator, which does nothing in CFF but keeps the stack.
                return true;
            case Drop:
                _ = stack.PopFixed();
                return true;
            case Put:
                {
                    uint index = unchecked((uint)stack.PopInt());
                    int value = stack.PopFixed();
                    if (index < StorageSize)
                    {
                        storage[index] = value;
                    }

                    return true;
                }

            case Get:
                {
                    uint index = unchecked((uint)stack.PopInt());
                    if (index < StorageSize)
                    {
                        stack.PushFixed(storage[index]);
                    }

                    return true;
                }

            case IfElse:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    int otherwise = stack.PopFixed();
                    int then = stack.PopFixed();
                    stack.PushFixed(first <= second ? then : otherwise);
                    return true;
                }

            case Random:
                {
                    // cff_random, a xorshift, goes on from glyph to glyph in the subfont.
                    uint state = _subFont.Random;
                    int value = (int)((state & 0xFFFF) + 1);
                    state ^= state << 13;
                    state ^= state >> 17;
                    state ^= state << 5;
                    _subFont.Random = state;
                    stack.PushFixed(value);
                    return true;
                }

            case Multiply:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushFixed(CffFixed.MulFix(first, second));
                    return true;
                }

            case SquareRoot:
                {
                    int value = stack.PopFixed();
                    stack.PushFixed(value > 0 ? CffFixed.SquareRoot((uint)value) : 0);
                    return true;
                }

            case Duplicate:
                {
                    int value = stack.PopFixed();
                    stack.PushFixed(value);
                    stack.PushFixed(value);
                    return true;
                }

            case Exchange:
                {
                    int second = stack.PopFixed();
                    int first = stack.PopFixed();
                    stack.PushFixed(second);
                    stack.PushFixed(first);
                    return true;
                }

            case Index:
                {
                    int index = stack.PopInt();
                    uint size = (uint)stack.Count;
                    if (size > 0)
                    {
                        uint from;
                        if (index < 0)
                        {
                            from = size - 1;
                        }
                        else if ((uint)index >= size)
                        {
                            from = 0;
                        }
                        else
                        {
                            from = size - 1 - (uint)index;
                        }

                        stack.PushFixed(stack.GetReal(from));
                    }

                    return true;
                }

            case Roll:
                {
                    int shift = stack.PopInt();
                    int count = stack.PopInt();
                    stack.Roll(count, shift);
                    return true;
                }

            case DotSection:
            default:
                return false;
        }
    }

    // Which of flex's twelve coordinates come from the stack, the others held level: hflex, flex, hflex1, flex1.
    private static ReadOnlySpan<bool> HorizontalFlexReads =>
        [true, false, true, true, true, false, true, false, true, false, true, false];

    private static ReadOnlySpan<bool> FlexReads =>
        [true, true, true, true, true, true, true, true, true, true, true, true];

    private static ReadOnlySpan<bool> HorizontalFlex1Reads =>
        [true, true, true, true, true, false, true, false, true, true, true, false];

    private static ReadOnlySpan<bool> Flex1Reads =>
        [true, true, true, true, true, true, true, true, true, true, false, false];

    // cf2_doFlex: two curves, their points relative, each coordinate from the stack or held; flex1's last delta
    // goes along whichever axis the curves moved further on.
    private static void DoFlex(
        CffOperandStack stack,
        CffCharstringRun run,
        ReadOnlySpan<bool> reads,
        bool conditionalLastRead,
        ref int x,
        ref int y)
    {
        Span<int> values = stackalloc int[14];
        values[0] = x;
        values[1] = y;
        uint index = 0;
        bool horizontal = !reads[9];
        int top = horizontal ? 9 : 10;
        unchecked
        {
            for (int i = 0; i < top; i++)
            {
                values[i + 2] = values[i];
                if (reads[i])
                {
                    values[i + 2] += stack.GetReal(index++);
                }
            }

            if (horizontal)
            {
                values[11] = y;
            }

            if (conditionalLastRead)
            {
                bool lastIsX = CffFixed.Abs(values[10] - x) > CffFixed.Abs(values[11] - y);
                int last = stack.GetReal(index);
                if (lastIsX)
                {
                    values[12] = values[10] + last;
                    values[13] = y;
                }
                else
                {
                    values[12] = x;
                    values[13] = values[11] + last;
                }
            }
            else
            {
                values[12] = reads[10] ? values[10] + stack.GetReal(index++) : x;
                values[13] = reads[11] ? values[11] + stack.GetReal(index) : y;
            }
        }

        for (int j = 0; j < 2; j++)
        {
            int at = (j * 6) + 2;
            run.CurveTo(values[at], values[at + 1], values[at + 2], values[at + 3], values[at + 4], values[at + 5]);
        }

        stack.Clear();
        x = values[12];
        y = values[13];
    }

    // endchar: the width, the path closed, and in CFF, with four more operands, seac's accented character: the
    // accent at its offset first, then the base, each a glyph found by its standard code.
    private void EndGlyph(
        ReadOnlySpan<byte> file,
        CffOperandStack stack,
        CffCharstringRun run,
        bool doingSeac,
        ref int width,
        ref bool haveWidth)
    {
        int count = stack.Count;
        if ((count == 1 || count == 5) && !haveWidth)
        {
            width = unchecked(stack.GetReal(0) + _nominalWidth);
        }

        haveWidth = true;
        run.CloseOpenPath();
        if (_isCff2 || count <= 1)
        {
            return;
        }

        if (doingSeac)
        {
            SetError(FontError.InvalidOutline);
            return;
        }

        int accent = stack.PopInt();
        int baseCharacter = stack.PopInt();
        int accentY = stack.PopFixed();
        int accentX = stack.PopFixed();
        if (!SeacComponent(file, accent, out CffBuffer component))
        {
            return;
        }

        int componentWidth = 0;
        Run(file, _componentRun, component, true, accentX, accentY, ref componentWidth);
        if (!SeacComponent(file, baseCharacter, out component))
        {
            return;
        }

        Run(file, _componentRun, component, true, 0, 0, ref componentWidth);
    }

    // cf2_getSeacComponent: the charstring of the glyph cff_lookup_glyph_by_stdcharcode finds, the first whose
    // charset string id is the standard encoding's for the code.
    private bool SeacComponent(ReadOnlySpan<byte> file, int code, out CffBuffer component)
    {
        component = default;
        ushort[]? ids = _font.CharsetIds;
        int glyph = -1;
        if (ids is not null && code is >= 0 and <= 255)
        {
            ushort id = CffStandardSets.StandardEncoding[code];
            uint glyphs = Math.Min(_font.GlyphCount, (uint)ids.Length);
            for (int candidate = 0; candidate < glyphs; candidate++)
            {
                if (ids[candidate] == id)
                {
                    glyph = candidate;
                    break;
                }
            }
        }

        if (glyph < 0)
        {
            SetError(FontError.InvalidOutline);
            return false;
        }

        FontError error = _font.Charstrings.Element(file, (uint)glyph, out long at, out long length);
        if (error != FontError.None)
        {
            SetError(error);
            return false;
        }

        component = new CffBuffer { Start = at, Position = at, End = at + length };
        return true;
    }

    // hintmask and cntrmask: stems given before them as implied vstems, then the mask's bytes. With operands on
    // the stack and a mask already read, FreeType ignores the operator and leaves its bytes to be read as
    // operators. A counter mask builds a hint map that is thrown away, but which places its hints for the glyph.
    private void ReadMask(
        ReadOnlySpan<byte> file,
        ref CffBuffer buffer,
        CffOperandStack stack,
        CffCharstringRun run,
        bool hintMask,
        ref int width,
        ref bool haveWidth)
    {
        if (stack.Count > 1 && run.HintMask.IsValid)
        {
            return;
        }

        DoStems(stack, run.VerticalStems, ref width, ref haveWidth);
        int hints = run.HorizontalStems.Count + run.VerticalStems.Count;
        if (hintMask)
        {
            run.HintMask.Read(file, ref buffer, hints, this);
            return;
        }

        run.CounterHintMap.Init(Hinted, ScaleY, run.InitialHintMap);
        run.CounterMask.Init();
        run.CounterMask.Read(file, ref buffer, hints, this);
        run.CounterHintMap.Build(run, run.CounterMask, 0, false);
    }

    // The numbers: a byte's own value, two bytes, or, at 255, a 16.16 number.
    private static void PushNumber(ReadOnlySpan<byte> file, ref CffBuffer buffer, CffOperandStack stack, byte first)
    {
        if (first <= 246)
        {
            stack.PushInt(first - 139);
            return;
        }

        if (first <= 250)
        {
            stack.PushInt(((first - 247) * 256) + buffer.ReadByte(file) + 108);
            return;
        }

        if (first <= 254)
        {
            stack.PushInt(-(((first - 251) * 256) + buffer.ReadByte(file)) - 108);
            return;
        }

        uint value = (uint)buffer.ReadByte(file) << 24;
        value |= (uint)buffer.ReadByte(file) << 16;
        value |= (uint)buffer.ReadByte(file) << 8;
        value |= buffer.ReadByte(file);
        stack.PushFixed((int)value);
    }

    /// <summary>cf2_builder_moveTo: the open contour closed, and the next point to start another.</summary>
    public void MoveTo()
    {
        CloseContour();
        _pathBegun = false;
    }

    /// <summary>cf2_builder_lineTo: a point on the curve, after the contour's first if it has none.</summary>
    public void LineTo((int X, int Y) from, (int X, int Y) to)
    {
        if (!_pathBegun && !StartPoint(from))
        {
            return;
        }

        if (CheckPoints(1))
        {
            AddPoint(to, OnCurve);
        }
    }

    /// <summary>cf2_builder_cubeTo: two cubic control points and a point on the curve.</summary>
    public void CubeTo((int X, int Y) from, (int X, int Y) control1, (int X, int Y) control2, (int X, int Y) to)
    {
        if (!_pathBegun && !StartPoint(from))
        {
            return;
        }

        if (!CheckPoints(3))
        {
            return;
        }

        AddPoint(control1, CubicControl);
        AddPoint(control2, CubicControl);
        AddPoint(to, OnCurve);
    }

    // ps_builder_start_point and ps_builder_add_contour: a contour begun at its first point, the one before ended.
    private bool StartPoint((int X, int Y) point)
    {
        _pathBegun = true;
        FontGlyphOutline outline = _outline;
        if (outline.ContourCount + 1 > MaximumContours)
        {
            SetError(FontError.ArrayTooLarge);
            return false;
        }

        outline.Reserve(outline.PointCount, outline.ContourCount + 1);
        if (outline.ContourCount > 0)
        {
            outline.WritableContourEnds[outline.ContourCount - 1] = (ushort)(outline.PointCount - 1);
        }

        outline.ContourCount++;
        if (!CheckPoints(1))
        {
            return false;
        }

        AddPoint(point, OnCurve);
        return true;
    }

    // ps_builder_check_points: room for more points, past 65535 an error.
    private bool CheckPoints(int count)
    {
        FontGlyphOutline outline = _outline;
        if (outline.PointCount + count > MaximumPoints)
        {
            SetError(FontError.ArrayTooLarge);
            return false;
        }

        outline.Reserve(outline.PointCount + count, outline.ContourCount);
        return true;
    }

    // ps_builder_add_point: the engine's 16.16 coordinates at 1/64 of a unit, kept in whole units.
    private void AddPoint((int X, int Y) point, byte tag)
    {
        FontGlyphOutline outline = _outline;
        int at = outline.PointCount;
        outline.WritableX[at] = point.X >> PointShift;
        outline.WritableY[at] = point.Y >> PointShift;
        outline.WritableTags[at] = tag;
        outline.PointCount++;
    }

    // ps_builder_close_contour: a contour without points dropped, its last point dropped if it is on the curve
    // where the first is, and a contour of one point dropped.
    private void CloseContour()
    {
        FontGlyphOutline outline = _outline;
        Span<ushort> ends = outline.WritableContourEnds;
        int first = outline.ContourCount <= 1 ? 0 : ends[outline.ContourCount - 2] + 1;
        if (outline.ContourCount != 0 && first == outline.PointCount)
        {
            outline.ContourCount--;
            return;
        }

        if (outline.PointCount > 1)
        {
            int last = outline.PointCount - 1;
            if (outline.WritableX[first] == outline.WritableX[last]
                && outline.WritableY[first] == outline.WritableY[last]
                && outline.WritableTags[last] == OnCurve)
            {
                outline.PointCount--;
            }
        }

        if (outline.ContourCount > 0)
        {
            if (first == outline.PointCount - 1)
            {
                outline.ContourCount--;
                outline.PointCount--;
            }
            else
            {
                ends[outline.ContourCount - 1] = (ushort)(outline.PointCount - 1);
            }
        }
    }

    // cff_slot_load's metrics: the advance from hmtx if hhea has metrics, else the charstring's width; the font
    // matrix and offset applied to the points and the advance, then a Font DICT's own scale; the box round it.
    private static void SetMetrics(
        ReadOnlySpan<byte> file,
        uint glyph,
        in CffGlyphLoad load,
        int glyphWidth,
        CffFontDict matrix,
        in CffMetricsScale scale)
    {
        FontGlyphOutline outline = load.Outline;
        long advance = glyphWidth;
        if (load.Metrics.MetricCount != 0)
        {
            load.Metrics.Get(file, glyph, out _, out ushort horizontalAdvance);
            if (load.Variations is not null)
            {
                horizontalAdvance = load.Variations.AdjustAdvance(file, glyph, horizontalAdvance);
            }

            advance = horizontalAdvance;
        }

        outline.LinearHorizontalAdvance = advance;
        Span<long> x = outline.WritableX[..outline.PointCount];
        Span<long> y = outline.WritableY[..outline.PointCount];
        if (matrix.MatrixXx != 0x10000 || matrix.MatrixYy != 0x10000 || matrix.MatrixXy != 0 || matrix.MatrixYx != 0)
        {
            // FT_Outline_Transform.
            for (int i = 0; i < x.Length; i++)
            {
                long pointX = x[i];
                long pointY = y[i];
                x[i] = FixedMath.MulFix(pointX, matrix.MatrixXx) + FixedMath.MulFix(pointY, matrix.MatrixXy);
                y[i] = FixedMath.MulFix(pointX, matrix.MatrixYx) + FixedMath.MulFix(pointY, matrix.MatrixYy);
            }

            advance = FixedMath.MulFix(advance, matrix.MatrixXx);
        }

        if (matrix.OffsetX != 0 || matrix.OffsetY != 0)
        {
            for (int i = 0; i < x.Length; i++)
            {
                x[i] += matrix.OffsetX;
                y[i] += matrix.OffsetY;
            }

            advance += matrix.OffsetX;
        }

        if (scale.Scaled)
        {
            // The engine's hinted points are in 26.6 already.
            if (!scale.Hinted)
            {
                for (int i = 0; i < x.Length; i++)
                {
                    x[i] = FixedMath.MulFix(x[i], scale.X);
                    y[i] = FixedMath.MulFix(y[i], scale.Y);
                }
            }

            advance = FixedMath.MulFix(advance, scale.X);
        }

        CoordinateRange.Of(x, out long xMin, out long xMax);
        CoordinateRange.Of(y, out long yMin, out long yMax);
        outline.HorizontalAdvance = advance;
        outline.BearingX = xMin;
        outline.BearingY = yMax;
        outline.Width = xMax - xMin;
        outline.Height = yMax - yMin;
    }
}

/// <summary>What a CFF glyph's load reads besides the CFF table: the face's, from FontFace.</summary>
internal readonly ref struct CffGlyphLoad
{
    public FontGlyphOutline Outline { get; init; }

    public uint GlyphCount { get; init; }

    public MetricsTable Metrics { get; init; }

    /// <summary>HVAR's advances, for a face at a variation; else null.</summary>
    public FaceVariations? Variations { get; init; }

    /// <summary>The face's normalised coordinates where it has variations, none otherwise.</summary>
    public ReadOnlySpan<long> Normalized { get; init; }

    /// <summary>The face's units per em, which bound the scale the engine takes.</summary>
    public int UnitsPerEm { get; init; }

    /// <summary>
    /// FT_Size_Metrics' 16.16 scales from font units to 26.6 pixels, or 0 for a load in font units
    /// (FT_LOAD_NO_SCALE).
    /// </summary>
    public long XScale { get; init; }

    /// <summary>The vertical scale.</summary>
    public long YScale { get; init; }

    /// <summary>Whether a scaled load is hinted, by the engine's hint maps.</summary>
    public bool Hinting { get; init; }
}

/// <summary>
/// The glyph slot's scales and flags as cf2_getScaleAndHintFlag reads them: x_scale, y_scale, hint and scaled.
/// </summary>
internal readonly record struct CffScales(long X, long Y, bool Hinting, bool Scaled, int UnitsPerEm);

/// <summary>How cff_slot_load scales the outline and advance it is given: at all, and its points or not.</summary>
internal readonly record struct CffMetricsScale(long X, long Y, bool Scaled, bool Hinted);
