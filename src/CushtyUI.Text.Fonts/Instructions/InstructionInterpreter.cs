namespace CushtyUI.Text.Fonts;

/// <summary>
/// Runs a TrueType font's instructions (the font program, the control value program and each glyph's), as the
/// OpenType specification's instruction set describes them, with the subpixel behaviour of a grayscale renderer: the
/// glyph programs fit points to the pixel grid along y, and in backward compatibility mode, which a font leaves only
/// by asking with INSTCTRL, they don't move points along x at all, and nothing moves once IUP has run on both axes.
/// </summary>
/// <remarks>
/// A program is data from the font, so nothing it does may hang or crash the app. Every point, stack slot, storage
/// location, control value and function is bounds checked, and a reference past one is skipped or read as 0, as the
/// rasterisers that fonts are tested on do; a run stops at a million instructions, at a count of backward jumps and
/// loop calls scaled to the glyph, at 32 nested calls, and at a budget of work per glyph that the instructions which
/// loop over points, skip code or move the stack draw on, so no instruction repeated can take long either.
/// </remarks>
internal sealed partial class InstructionInterpreter
{
    /// <summary>The most instructions one program runs before it is stopped.</summary>
    public const int MaximumInstructions = 1_000_000;

    // How deep calls may nest.
    private const int CallDepth = 32;

    // The code ranges, as the definitions record where they are.
    private const int FontRange = 1;
    private const int ControlRange = 2;
    private const int GlyphRange = 3;

    private readonly int _glyphCount;
    private readonly int _stackSize;
    private readonly int[] _stack;
    private readonly CallRecord[] _calls = new CallRecord[CallDepth];
    private readonly Definition[] _functions;
    private readonly Definition[] _instructionDefinitions;
    private readonly byte[][] _ranges = [[], [], [], []];
    private readonly int[] _rangeLengths = new int[4];
    private readonly bool[] _rangeSet = new bool[4];

    // The size's control values and storage, and the copies a glyph program writes to, so that its changes last
    // only for the glyph.
    private readonly int[] _sizeControlValues;
    private readonly int[] _glyphControlValues;
    private readonly int[] _sizeStorage;
    private readonly int[] _glyphStorage;
    private int[] _controlValues;
    private int[] _storage;

    private int _functionCount;
    private int _instructionDefinitionCount;
    private int _maximumFunction;
    private int _maximumInstruction;

    private byte[] _code = [];
    private int _codeSize;
    private int _position;
    private int _currentRange;
    private int _initialRange;
    private byte _opcode;
    private int _length;
    private int _top;
    private int _newTop;
    private int _arguments;
    private int _callTop;
    private InstructionError _error;

    private GraphicsState _state;
    private GlyphZone _zone0;
    private GlyphZone _zone1;
    private GlyphZone _zone2;

    // The freedom vector over the projection's component along it, in 16.16: what a point moves by for each unit of
    // distance measured along the projection vector.
    private int _moveX;
    private int _moveY;
    private bool _projectAlongX;
    private bool _projectAlongY;
    private bool _dualAlongX;
    private bool _dualAlongY;

    // SROUND's and S45ROUND's grid, in 26.6.
    private int _period;
    private int _phase;
    private int _threshold;

    private int _loopCalls;
    private int _loopCallLimit;
    private int _backwardJumps;
    private int _backwardJumpLimit;

    /// <summary>A twilight zone of the count maxp asks for, and the glyph's points, filled by the loader.</summary>
    public InstructionInterpreter(in MaximumProfile profile, int controlValueCount, int glyphCount)
    {
        _glyphCount = glyphCount;
        _stackSize = profile.MaxStackElements + Math.Max(profile.MaxStackElements / 2, 128);
        _stack = new int[_stackSize];
        _functions = new Definition[profile.MaxFunctionDefs];
        _instructionDefinitions = new Definition[profile.MaxInstructionDefs];
        _sizeControlValues = new int[controlValueCount];
        _glyphControlValues = new int[controlValueCount];
        _sizeStorage = new int[profile.MaxStorage];
        _glyphStorage = new int[profile.MaxStorage];
        _controlValues = _sizeControlValues;
        _storage = _sizeStorage;
        TwilightCount = profile.MaxTwilightPoints + 4;
        Twilight.Reserve(TwilightCount, 0);
        Twilight.PointCount = TwilightCount;
        _zone0 = Points;
        _zone1 = Points;
        _zone2 = Points;
    }

    /// <summary>The glyph's points: its contours and then its four phantom points.</summary>
    public GlyphZone Points { get; } = new();

    /// <summary>The points the programs make for themselves, kept from one glyph to the next.</summary>
    public GlyphZone Twilight { get; } = new();

    /// <summary>How many twilight points maxp asks for, and the four the specification adds.</summary>
    public int TwilightCount { get; }

    /// <summary>The control values scaled to the size, as the control value program leaves them.</summary>
    public Span<int> SizeControlValues => _sizeControlValues;

    /// <summary>The size's storage area, as the control value program leaves it.</summary>
    public Span<int> SizeStorage => _sizeStorage;

    /// <summary>The graphics state the next program starts from.</summary>
    public GraphicsState StartState;

    /// <summary>Pixels per em.</summary>
    public int PixelsPerEm { get; set; }

    /// <summary>The size in 26.6 points at 72 dpi, which MPS gives.</summary>
    public int PointSize { get; set; }

    /// <summary>The 16.16 scale from font units to 26.6 pixels that the control values and SSW are scaled by.</summary>
    public int Scale { get; set; }

    /// <summary>
    /// The scale MD and IP measure original distances in font units by: the size's while a simple glyph runs, 1.0
    /// while a composite's does, whose points are already hinted.
    /// </summary>
    public int UnscaledScale { get; set; }

    /// <summary>Whether a composite glyph's program runs.</summary>
    public bool IsComposite { get; set; }

    /// <summary>
    /// Backward compatibility mode: bit 2 while the font hasn't opted out, with bits 0 and 1 set as IUP runs on y
    /// and on x. Once all three are set, nothing moves.
    /// </summary>
    public int BackwardCompatibility { get; set; }

    /// <summary>The face's normalised variation coordinates, in 2.14, which GETVARIATION gives; null if none.</summary>
    public int[]? VariationCoordinates { get; set; }

    /// <summary>
    /// What a glyph's runs may spend between them on top of their instructions: points visited by the instructions
    /// that loop over them, bytes skipped and stack slots moved. A run that runs out of it stops.
    /// </summary>
    public long WorkBudget { get; set; }

    /// <summary>
    /// Starts a glyph's loading: the glyph programs read the size's control values and storage, and write to
    /// copies of them; the twilight zone has its full count again.
    /// </summary>
    public void BeginGlyph()
    {
        _controlValues = _sizeControlValues;
        _storage = _sizeStorage;
        Twilight.PointCount = TwilightCount;
    }

    /// <summary>Runs the font program, which defines the functions the others call.</summary>
    public InstructionError RunFontProgram(byte[] program)
    {
        BeginGlyph();
        _rangeSet[ControlRange] = false;
        _rangeSet[GlyphRange] = false;
        Points.PointCount = 0;
        Points.ContourCount = 0;
        return program.Length > 0 ? Run(FontRange, program, program.Length) : InstructionError.None;
    }

    /// <summary>Runs the control value program, which adjusts the scaled control values for the size.</summary>
    public InstructionError RunControlProgram(byte[] program)
    {
        BeginGlyph();
        _rangeSet[GlyphRange] = false;
        Points.PointCount = 0;
        Points.ContourCount = 0;
        return program.Length > 0 ? Run(ControlRange, program, program.Length) : InstructionError.None;
    }

    /// <summary>Runs a glyph's program on <see cref="Points"/>, the first <paramref name="length"/> bytes.</summary>
    public InstructionError RunGlyphProgram(byte[] program, int length) => Run(GlyphRange, program, length);

    /// <summary>The graphics state the last program ended with.</summary>
    public ref readonly GraphicsState State => ref _state;

    private InstructionError Run(int range, byte[] program, int length)
    {
        _ranges[range] = program;
        _rangeLengths[range] = length;
        _rangeSet[range] = true;
        _code = program;
        _codeSize = length;
        _position = 0;
        _currentRange = range;
        _initialRange = range;
        _zone0 = Points;
        _zone1 = Points;
        _zone2 = Points;

        // Twilight points past a count scaled to the glyph aren't needed by real fonts, and cost a hostile one time.
        int twilightLimit = Math.Min(0xFFFF, Math.Max(30, 2 * (Points.PointCount + _sizeControlValues.Length)));
        if (Twilight.PointCount > twilightLimit)
        {
            Twilight.PointCount = twilightLimit;
        }

        // Loop calls and backward jumps go over a glyph's points or the control values, not more than a few times.
        long loopLimit = Points.PointCount > 0
            ? Math.Max(50L, 10L * Points.PointCount) + Math.Max(50, _sizeControlValues.Length / 10)
            : 300L + (22L * _sizeControlValues.Length);
        loopLimit = Math.Min(loopLimit, 100L * _glyphCount);
        _loopCallLimit = (int)Math.Min(loopLimit, int.MaxValue);
        _backwardJumpLimit = _loopCallLimit;
        _loopCalls = 0;
        _backwardJumps = 0;

        _state = StartState;
        _state.RoundState = RoundState.ToGrid;
        ComputeMoves();
        BackwardCompatibility &= ~0x3;
        _top = 0;
        _callTop = 0;
        return Execute();
    }

    private InstructionError Execute()
    {
        ReadOnlySpan<byte> popsAndPushes = InstructionTables.PopsAndPushes;
        int instructions = 0;
        while (true)
        {
            if (++instructions > MaximumInstructions || --WorkBudget < 0)
            {
                return InstructionError.ExecutionTooLong;
            }

            _error = InstructionError.None;
            _opcode = _code[_position];
            _length = 1;
            int pops = popsAndPushes[_opcode] >> 4;
            _arguments = _top - pops;

            // Too few arguments: as the rasterisers do, run on zeros rather than stop.
            if (_arguments < 0)
            {
                _stack.AsSpan(0, pops).Clear();
                _arguments = 0;
            }

            _newTop = _arguments + (popsAndPushes[_opcode] & 15);
            if (_newTop > _stackSize)
            {
                return InstructionError.StackOverflow;
            }

            Dispatch();
            if (_error != InstructionError.None)
            {
                return _error;
            }

            _top = _newTop;
            _position += _length;
            if (_position >= _codeSize)
            {
                return _callTop > 0 ? InstructionError.CodeOverflow : InstructionError.None;
            }
        }
    }

    // The argument a below the first popped: Argument(0) is the deepest of those the opcode pops.
    private ref int Argument(int index) => ref _stack[_arguments + index];

    private void Dispatch()
    {
        byte opcode = _opcode;
        switch (opcode)
        {
            case <= 0x05:
                SetVectorsToAxis(); // SVTCA, SPVTCA, SFVTCA
                break;
            case 0x06:
            case 0x07:
                SetProjectionToLine(); // SPVTL
                break;
            case 0x08:
            case 0x09:
                SetFreedomToLine(); // SFVTL
                break;
            case 0x0A:
                SetProjectionFromStack(); // SPVFS
                break;
            case 0x0B:
                SetFreedomFromStack(); // SFVFS
                break;
            case 0x0C:
                Argument(0) = _state.ProjectionX; // GPV
                Argument(1) = _state.ProjectionY;
                break;
            case 0x0D:
                Argument(0) = _state.FreedomX; // GFV
                Argument(1) = _state.FreedomY;
                break;
            case 0x0E:
                _state.FreedomX = _state.ProjectionX; // SFVTPV
                _state.FreedomY = _state.ProjectionY;
                ComputeMoves();
                break;
            case 0x0F:
                Intersect(); // ISECT
                break;
            case 0x10:
                _state.ReferencePoint0 = (ushort)Argument(0); // SRP0
                break;
            case 0x11:
                _state.ReferencePoint1 = (ushort)Argument(0); // SRP1
                break;
            case 0x12:
                _state.ReferencePoint2 = (ushort)Argument(0); // SRP2
                break;
            case 0x13:
            case 0x14:
            case 0x15:
            case 0x16:
                SetZonePointer(opcode - 0x13); // SZP0, SZP1, SZP2, SZPS
                break;
            case 0x17:
                SetLoop(); // SLOOP
                break;
            case 0x18:
                _state.RoundState = RoundState.ToGrid; // RTG
                break;
            case 0x19:
                _state.RoundState = RoundState.ToHalfGrid; // RTHG
                break;
            case 0x1A:
                _state.MinimumDistance = Argument(0); // SMD
                break;
            case 0x1B:
                Else(); // ELSE
                break;
            case 0x1C:
                JumpRelative(); // JMPR
                break;
            case 0x1D:
                _state.ControlValueCutIn = Argument(0); // SCVTCI
                break;
            case 0x1E:
                _state.SingleWidthCutIn = Argument(0); // SSWCI
                break;
            case 0x1F:
                _state.SingleWidthValue = InstructionMath.MulFix(Argument(0), Scale); // SSW
                break;
            default:
                DispatchStack(opcode);
                break;
        }
    }

    private void DispatchStack(byte opcode)
    {
        switch (opcode)
        {
            case 0x20:
                Argument(1) = Argument(0); // DUP
                break;
            case 0x21:
                break; // POP
            case 0x22:
                _newTop = 0; // CLEAR
                break;
            case 0x23:
                (Argument(0), Argument(1)) = (Argument(1), Argument(0)); // SWAP
                break;
            case 0x24:
                Argument(0) = _top; // DEPTH
                break;
            case 0x25:
                CopyIndexed(); // CINDEX
                break;
            case 0x26:
                MoveIndexed(); // MINDEX
                break;
            case 0x27:
                AlignPoints(); // ALIGNPTS
                break;
            case 0x29:
                UntouchPoint(); // UTP
                break;
            case 0x2A:
                LoopCall(); // LOOPCALL
                break;
            case 0x2B:
                Call(); // CALL
                break;
            case 0x2C:
                DefineFunction(); // FDEF
                break;
            case 0x2D:
                EndFunction(); // ENDF
                break;
            case 0x2E:
            case 0x2F:
                MoveDirectAbsolute(); // MDAP
                break;
            case 0x30:
            case 0x31:
                InterpolateUntouched(); // IUP
                break;
            case 0x32:
            case 0x33:
                ShiftPoints(); // SHP
                break;
            case 0x34:
            case 0x35:
                ShiftContour(); // SHC
                break;
            case 0x36:
            case 0x37:
                ShiftZone(); // SHZ
                break;
            case 0x38:
                ShiftByPixels(); // SHPIX
                break;
            case 0x39:
                InterpolatePoints(); // IP
                break;
            case 0x3A:
            case 0x3B:
                MoveStackIndirectRelative(); // MSIRP
                break;
            case 0x3C:
                AlignToReference(); // ALIGNRP
                break;
            case 0x3D:
                _state.RoundState = RoundState.ToDoubleGrid; // RTDG
                break;
            case 0x3E:
            case 0x3F:
                MoveIndirectAbsolute(); // MIAP
                break;
            default:
                DispatchStorage(opcode);
                break;
        }
    }

    private void DispatchStorage(byte opcode)
    {
        switch (opcode)
        {
            case 0x40:
                PushFromProgram(words: false, count: -1); // NPUSHB
                break;
            case 0x41:
                PushFromProgram(words: true, count: -1); // NPUSHW
                break;
            case 0x42:
                WriteStorage(); // WS
                break;
            case 0x43:
                ReadStorage(); // RS
                break;
            case 0x44:
                WriteControlValueInPixels(); // WCVTP
                break;
            case 0x45:
                ReadControlValue(); // RCVT
                break;
            case 0x46:
            case 0x47:
                GetCoordinate(); // GC
                break;
            case 0x48:
                SetCoordinateFromStack(); // SCFS
                break;
            case 0x49:
            case 0x4A:
                MeasureDistance(); // MD
                break;
            case 0x4B:
                Argument(0) = PixelsPerEm; // MPPEM
                break;
            case 0x4C:
                Argument(0) = PointSize; // MPS
                break;
            case 0x4D:
                _state.AutoFlip = true; // FLIPON
                break;
            case 0x4E:
                _state.AutoFlip = false; // FLIPOFF
                break;
            case 0x4F:
                _error = InstructionError.DebugOpcode; // DEBUG
                break;
            default:
                DispatchArithmetic(opcode);
                break;
        }
    }

    private void DispatchArithmetic(byte opcode)
    {
        switch (opcode)
        {
            case 0x50:
                Argument(0) = Argument(0) < Argument(1) ? 1 : 0; // LT
                break;
            case 0x51:
                Argument(0) = Argument(0) <= Argument(1) ? 1 : 0; // LTEQ
                break;
            case 0x52:
                Argument(0) = Argument(0) > Argument(1) ? 1 : 0; // GT
                break;
            case 0x53:
                Argument(0) = Argument(0) >= Argument(1) ? 1 : 0; // GTEQ
                break;
            case 0x54:
                Argument(0) = Argument(0) == Argument(1) ? 1 : 0; // EQ
                break;
            case 0x55:
                Argument(0) = Argument(0) != Argument(1) ? 1 : 0; // NEQ
                break;
            case 0x56:
                Argument(0) = (Round(Argument(0), 0) & 64) == 64 ? 1 : 0; // ODD
                break;
            case 0x57:
                Argument(0) = (Round(Argument(0), 0) & 64) == 0 ? 1 : 0; // EVEN
                break;
            case 0x58:
                If(); // IF
                break;
            case 0x59:
                break; // EIF
            case 0x5A:
                Argument(0) = Argument(0) != 0 && Argument(1) != 0 ? 1 : 0; // AND
                break;
            case 0x5B:
                Argument(0) = Argument(0) != 0 || Argument(1) != 0 ? 1 : 0; // OR
                break;
            case 0x5C:
                Argument(0) = Argument(0) == 0 ? 1 : 0; // NOT
                break;
            case 0x5D:
            case 0x71:
            case 0x72:
                DeltaPoints(); // DELTAP1, DELTAP2, DELTAP3
                break;
            case 0x5E:
                _state.DeltaBase = (ushort)Argument(0); // SDB
                break;
            case 0x5F:
                SetDeltaShift(); // SDS
                break;
            case 0x60:
                Argument(0) = unchecked(Argument(0) + Argument(1)); // ADD
                break;
            case 0x61:
                Argument(0) = unchecked(Argument(0) - Argument(1)); // SUB
                break;
            case 0x62:
                Divide(); // DIV
                break;
            case 0x63:
                Argument(0) = InstructionMath.MulDiv(Argument(0), Argument(1), 64); // MUL
                break;
            case 0x64:
                Argument(0) = Argument(0) < 0 ? unchecked(-Argument(0)) : Argument(0); // ABS
                break;
            case 0x65:
                Argument(0) = unchecked(-Argument(0)); // NEG
                break;
            case 0x66:
                Argument(0) = InstructionMath.PixelFloor(Argument(0)); // FLOOR
                break;
            case 0x67:
                Argument(0) = InstructionMath.PixelCeiling(Argument(0)); // CEILING
                break;
            case >= 0x68 and <= 0x6B:
                Argument(0) = Round(Argument(0), 0); // ROUND
                break;
            case >= 0x6C and <= 0x6F:
                Argument(0) = RoundOff(Argument(0), 0); // NROUND
                break;
            case 0x70:
                WriteControlValueInFontUnits(); // WCVTF
                break;
            case >= 0x73 and <= 0x75:
                DeltaControlValues(); // DELTAC1, DELTAC2, DELTAC3
                break;
            case 0x76:
                SetSuperRound(0x4000); // SROUND
                _state.RoundState = RoundState.Super;
                break;
            case 0x77:
                SetSuperRound(0x2D41); // S45ROUND
                _state.RoundState = RoundState.Super45;
                break;
            case 0x78:
                if (Argument(1) != 0)
                {
                    JumpRelative(); // JROT
                }

                break;
            case 0x79:
                if (Argument(1) == 0)
                {
                    JumpRelative(); // JROF
                }

                break;
            case 0x7A:
                _state.RoundState = RoundState.Off; // ROFF
                break;
            case 0x7C:
                _state.RoundState = RoundState.UpToGrid; // RUTG
                break;
            case 0x7D:
                _state.RoundState = RoundState.DownToGrid; // RDTG
                break;
            case 0x7E:
            case 0x7F:
                break; // SANGW and AA, both obsolete
            default:
                DispatchRest(opcode);
                break;
        }
    }

    private void DispatchRest(byte opcode)
    {
        switch (opcode)
        {
            case 0x80:
                FlipPoints(); // FLIPPT
                break;
            case 0x81:
                FlipRange(on: true); // FLIPRGON
                break;
            case 0x82:
                FlipRange(on: false); // FLIPRGOFF
                break;
            case 0x85:
                ScanControl(); // SCANCTRL
                break;
            case 0x86:
            case 0x87:
                SetDualProjectionToLine(); // SDPVTL
                break;
            case 0x88:
                GetInformation(); // GETINFO
                break;
            case 0x89:
                DefineInstruction(); // IDEF
                break;
            case 0x8A:
                (Argument(0), Argument(1), Argument(2)) = (Argument(1), Argument(2), Argument(0)); // ROLL
                break;
            case 0x8B:
                Argument(0) = Math.Max(Argument(0), Argument(1)); // MAX
                break;
            case 0x8C:
                Argument(0) = Math.Min(Argument(0), Argument(1)); // MIN
                break;
            case 0x8D:
                if (Argument(0) >= 0)
                {
                    _state.ScanType = Argument(0) & 0xFFFF; // SCANTYPE
                }

                break;
            case 0x8E:
                InstructionControl(); // INSTCTRL
                break;
            case 0x91 when VariationCoordinates is not null:
                GetVariation(); // GETVARIATION
                break;
            case 0x92 when VariationCoordinates is not null:
                Argument(0) = 17; // GETDATA
                break;
            case >= 0xE0:
                MoveIndirectRelative(); // MIRP
                break;
            case >= 0xC0:
                MoveDirectRelative(); // MDRP
                break;
            case >= 0xB8:
                PushFromProgram(words: true, count: opcode - 0xB8 + 1); // PUSHW
                break;
            case >= 0xB0:
                PushFromProgram(words: false, count: opcode - 0xB0 + 1); // PUSHB
                break;
            default:
                CallInstructionDefinition();
                break;
        }
    }

    // A function or instruction definition: where in which program its body starts and where its ENDF is.
    private struct Definition
    {
        public int Range;
        public int Start;
        public int End;
        public int Opcode;
        public bool Active;
    }

    // A call: where to return to, how many more times the body runs, and which definition it is.
    private struct CallRecord
    {
        public int CallerRange;
        public int CallerPosition;
        public int Count;
        public int Definition;
        public bool Instruction;
    }
}

/// <summary>What stopped a program, None where it ran to its end.</summary>
internal enum InstructionError
{
    None,
    StackOverflow,
    CodeOverflow,
    InvalidReference,
    BadArgument,
    DivideByZero,
    DebugOpcode,
    InvalidOpcode,
    InvalidCodeRange,
    ExecutionTooLong,
    DefinitionInGlyphProgram,
    TooManyFunctionDefinitions,
    TooManyInstructionDefinitions,
    NestedDefinitions,
    EndFunctionOutsideCall,
}

/// <summary>The maxp table's limits for the instructions, version 1.0's fields.</summary>
internal readonly record struct MaximumProfile(
    int MaxTwilightPoints,
    int MaxStorage,
    int MaxFunctionDefs,
    int MaxInstructionDefs,
    int MaxStackElements,
    int MaxSizeOfInstructions,
    int MaxComponentDepth);
