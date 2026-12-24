namespace CushtyUI.Text.Fonts;

/// <summary>
/// A zone of points the instructions move: the glyph's own (zone 1), its four phantom points after its contours, or
/// the twilight zone (zone 0) of points the programs make for themselves. Each point has three positions: as the
/// font gives it in font units, scaled to 26.6 pixels before hinting, and where hinting has moved it.
/// </summary>
internal sealed class GlyphZone
{
    /// <summary>A point's flag: it lies on the curve.</summary>
    public const byte OnCurve = 0x01;

    /// <summary>A point's flag: an instruction has moved it along x.</summary>
    public const byte TouchedX = 0x08;

    /// <summary>A point's flag: an instruction has moved it along y.</summary>
    public const byte TouchedY = 0x10;

    /// <summary>Both touch flags.</summary>
    public const byte Touched = TouchedX | TouchedY;

    public int[] UnscaledX = new int[64];
    public int[] UnscaledY = new int[64];
    public int[] OriginalX = new int[64];
    public int[] OriginalY = new int[64];
    public int[] CurrentX = new int[64];
    public int[] CurrentY = new int[64];
    public byte[] Flags = new byte[64];
    public int[] ContourEnds = new int[16];

    /// <summary>The points instructions may address, the phantom points among them.</summary>
    public int PointCount;

    /// <summary>The contours, which end before the phantom points.</summary>
    public int ContourCount;

    /// <summary>Room for <paramref name="points"/> points and <paramref name="contours"/> contours.</summary>
    public void Reserve(int points, int contours)
    {
        if (CurrentX.Length < points)
        {
            int length = Math.Max(points, CurrentX.Length * 2);
            Array.Resize(ref UnscaledX, length);
            Array.Resize(ref UnscaledY, length);
            Array.Resize(ref OriginalX, length);
            Array.Resize(ref OriginalY, length);
            Array.Resize(ref CurrentX, length);
            Array.Resize(ref CurrentY, length);
            Array.Resize(ref Flags, length);
        }

        if (ContourEnds.Length < contours)
        {
            Array.Resize(ref ContourEnds, Math.Max(contours, ContourEnds.Length * 2));
        }
    }

    /// <summary>Puts every position of the first <paramref name="points"/> points at 0, flags cleared.</summary>
    public void Clear(int points)
    {
        Array.Clear(UnscaledX, 0, points);
        Array.Clear(UnscaledY, 0, points);
        Array.Clear(OriginalX, 0, points);
        Array.Clear(OriginalY, 0, points);
        Array.Clear(CurrentX, 0, points);
        Array.Clear(CurrentY, 0, points);
        Array.Clear(Flags, 0, points);
    }
}

/// <summary>
/// The graphics state the instructions read and set: the reference points and zones, the projection, freedom and
/// dual vectors, how distances round and the limits that decide when the control values win.
/// </summary>
internal struct GraphicsState
{
    public int ReferencePoint0;
    public int ReferencePoint1;
    public int ReferencePoint2;
    public int ZonePointer0;
    public int ZonePointer1;
    public int ZonePointer2;
    public int DualX;
    public int DualY;
    public int ProjectionX;
    public int ProjectionY;
    public int FreedomX;
    public int FreedomY;
    public int Loop;
    public RoundState RoundState;
    public int MinimumDistance;
    public int ControlValueCutIn;
    public int SingleWidthCutIn;
    public int SingleWidthValue;
    public int DeltaBase;
    public int DeltaShift;
    public bool AutoFlip;
    public int InstructControl;
    public bool ScanControl;
    public int ScanType;

    /// <summary>The state each program starts from, as the specification gives it.</summary>
    public static GraphicsState Default => new()
    {
        ZonePointer0 = 1,
        ZonePointer1 = 1,
        ZonePointer2 = 1,
        DualX = InstructionMath.UnitVector,
        ProjectionX = InstructionMath.UnitVector,
        FreedomX = InstructionMath.UnitVector,
        Loop = 1,
        RoundState = RoundState.ToGrid,
        MinimumDistance = 64,
        ControlValueCutIn = 68,
        DeltaBase = 9,
        DeltaShift = 3,
        AutoFlip = true,
    };

    /// <summary>
    /// Takes the settings the control value program may leave for the glyph programs: the distances, cut-ins and
    /// delta settings, auto flip, instruction control and scan conversion.
    /// </summary>
    public void KeepFromControlProgram(in GraphicsState after)
    {
        MinimumDistance = after.MinimumDistance;
        ControlValueCutIn = after.ControlValueCutIn;
        SingleWidthCutIn = after.SingleWidthCutIn;
        SingleWidthValue = after.SingleWidthValue;
        DeltaBase = after.DeltaBase;
        DeltaShift = after.DeltaShift;
        AutoFlip = after.AutoFlip;
        InstructControl = after.InstructControl;
        ScanControl = after.ScanControl;
        ScanType = after.ScanType;
    }
}

/// <summary>How the rounding instructions and the rounding flags of the move instructions round a distance.</summary>
internal enum RoundState
{
    ToHalfGrid = 0,
    ToGrid = 1,
    ToDoubleGrid = 2,
    DownToGrid = 3,
    UpToGrid = 4,
    Off = 5,
    Super = 6,
    Super45 = 7,
}
