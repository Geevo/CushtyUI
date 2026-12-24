// Follows FreeType 2.14.3's include/freetype/internal/cfftypes.h and src/cff/cfftoken.h, the 64-bit build
// (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// A CFF Top DICT, or a Font DICT of a CID-keyed font's FDArray or a CFF2 font: FreeType's CFF_FontRecDictRec, the
/// fields the glyph loader reads, each kept at the size FreeType's is so a value too big for it is cut as there.
/// </summary>
internal sealed class CffFontDict
{
    // FreeType's mark of an entry the DICT doesn't have, for the string ids it keeps.
    public const uint Missing = 0xFFFFU;

    public bool IsFixedPitch;
    public long ItalicAngle;
    public short UnderlinePosition;
    public short UnderlineThickness;
    public int CharstringType;
    public long MatrixXx;
    public long MatrixXy;
    public long MatrixYx;
    public long MatrixYy;
    public bool HasFontMatrix;

    // The font matrix's scale, FreeType's units_per_em, which is first a power of ten the matrix was divided by.
    public ulong UnitsPerEm;
    public long OffsetX;
    public long OffsetY;
    public long BoxXMin;
    public long BoxYMin;
    public long BoxXMax;
    public long BoxYMax;
    public ulong CharsetOffset;
    public ulong EncodingOffset;
    public ulong CharstringsOffset;
    public ulong PrivateOffset;
    public ulong PrivateSize;
    public uint CidRegistry;
    public uint CidOrdering;
    public long CidSupplement;
    public ulong CidFdArrayOffset;
    public ulong CidFdSelectOffset;
    public ushort DesignCount;
    public ushort AxisCount;
    public ulong VariationStoreOffset;
    public uint MaximumStack;

    /// <summary>cff_subfont_load's defaults, set before the DICT is read.</summary>
    public void Reset(bool cff2)
    {
        IsFixedPitch = false;
        ItalicAngle = 0;
        UnderlinePosition = -100;
        UnderlineThickness = 50;
        CharstringType = 2;
        MatrixXx = 0x10000;
        MatrixXy = 0;
        MatrixYx = 0;
        MatrixYy = 0x10000;
        HasFontMatrix = false;
        UnitsPerEm = 0;
        OffsetX = 0;
        OffsetY = 0;
        BoxXMin = 0;
        BoxYMin = 0;
        BoxXMax = 0;
        BoxYMax = 0;
        CharsetOffset = 0;
        EncodingOffset = 0;
        CharstringsOffset = 0;
        PrivateOffset = 0;
        PrivateSize = 0;
        CidRegistry = Missing;
        CidOrdering = Missing;
        CidSupplement = 0;
        CidFdArrayOffset = 0;
        CidFdSelectOffset = 0;
        DesignCount = 0;
        AxisCount = 0;
        VariationStoreOffset = 0;
        MaximumStack = cff2 ? CffDictParser.Cff2DefaultStack : 48;
    }
}

/// <summary>
/// A Private DICT: FreeType's CFF_PrivateRec, the blue zones and stems the hinter reads, the widths and the local
/// subroutines' offset, each at the size FreeType keeps it.
/// </summary>
internal sealed class CffPrivateDict
{
    public const int MaximumBlueValues = 14;
    public const int MaximumOtherBlues = 10;

    public int BlueValueCount;
    public int OtherBlueCount;
    public int FamilyBlueCount;
    public int FamilyOtherBlueCount;

    // 16.16 fixed point, each the sum of the deltas up to it.
    public readonly long[] BlueValues = new long[MaximumBlueValues];
    public readonly long[] OtherBlues = new long[MaximumOtherBlues];
    public readonly long[] FamilyBlues = new long[MaximumBlueValues];
    public readonly long[] FamilyOtherBlues = new long[MaximumOtherBlues];

    // 16.16 times 1000.
    public long BlueScale;
    public long BlueShift;
    public long BlueFuzz;

    // FreeType's names for StdHW and StdVW, which it keeps as standard_width and standard_height.
    public long StandardWidth;
    public long StandardHeight;
    public int LanguageGroup;
    public long ExpansionFactor;
    public long InitialRandomSeed;
    public ulong LocalSubroutinesOffset;
    public long DefaultWidth;
    public long NominalWidth;
    public uint VariationIndex;

    /// <summary>All fields 0, as FreeType's FT_ZERO leaves a Private DICT before it is read or with none.</summary>
    public void Clear()
    {
        BlueValueCount = 0;
        OtherBlueCount = 0;
        FamilyBlueCount = 0;
        FamilyOtherBlueCount = 0;
        Array.Clear(BlueValues);
        Array.Clear(OtherBlues);
        Array.Clear(FamilyBlues);
        Array.Clear(FamilyOtherBlues);
        BlueScale = 0;
        BlueShift = 0;
        BlueFuzz = 0;
        StandardWidth = 0;
        StandardHeight = 0;
        LanguageGroup = 0;
        ExpansionFactor = 0;
        InitialRandomSeed = 0;
        LocalSubroutinesOffset = 0;
        DefaultWidth = 0;
        NominalWidth = 0;
        VariationIndex = 0;
    }

    /// <summary>cff_load_private_dict's defaults, set before a DICT there is is read.</summary>
    public void Reset()
    {
        Clear();
        BlueShift = 7;
        BlueFuzz = 1;
        ExpansionFactor = (long)(0.06 * 0x10000L);
        BlueScale = (long)(0.039625 * 0x10000L * 1000);
    }
}
