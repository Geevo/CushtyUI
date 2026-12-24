// Follows FreeType 2.14.3's src/cff/cffparse.c and the blend functions of src/cff/cffload.c, the 64-bit build
// (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// Reads a CFF or CFF2 DICT into its fields as FreeType's cff_parser_run does: numbers are pushed as they come and
/// each operator takes them, an operator FreeType knows checks it has an argument and one it doesn't clears them.
/// The same DICT is refused where FreeType refuses it: too many numbers, too few for an operator that needs them,
/// an operator cut off at the end, a Private DICT of negative size. A CFF2 Private DICT's blend operator blends its
/// numbers by the subfont's blend vector into values kept here, as FreeType keeps them in its blend stack.
/// </summary>
internal sealed class CffDictParser
{
    // The kinds of DICT, which FreeType ORs into an operator's code: CFF_CODE_TOPDICT and the rest.
    public const int TopDictCode = 0x1000;
    public const int PrivateCode = 0x2000;
    public const int Cff2TopDictCode = 0x3000;
    public const int Cff2FontDictCode = 0x4000;
    public const int Cff2PrivateCode = 0x5000;

    // CFF_MAX_STACK_DEPTH, and CFF2's default and greatest stack, which are the same.
    public const int MaximumStackDepth = 96;
    public const uint Cff2DefaultStack = 513;
    public const uint Cff2MaximumStack = 513;

    private const int BlueValuesOperator = 6;
    private const int OtherBluesOperator = 7;
    private const int FamilyBluesOperator = 8;
    private const int FamilyOtherBluesOperator = 9;
    private const int TwoByteOperator = 12;

    // What a known operator does with its numbers once it has checked them.
    private enum Kind
    {
        Unknown,
        Ignored,
        Callback,
        Delta,
        Blend,
    }

    // Each entry is a number's offset in the file, or the one's complement of an index into _blended.
    private long[] _stack = new long[Cff2MaximumStack + 1];
    private int[] _blended = new int[64];
    private int _blendedCount;
    private int _top;
    private int _stackSize;
    private long _limit;
    private int _objectCode;
    private CffFontDict? _fontDict;
    private CffPrivateDict? _privateDict;
    private CffSubFont? _subFont;
    private CffFont? _font;

    /// <summary>Reads a Top DICT or a Font DICT, FreeType's cff_subfont_load's run of the parser.</summary>
    public FontError RunFontDict(
        ReadOnlySpan<byte> file, long start, long limit, int code, int stackSize, CffFontDict dict)
    {
        _objectCode = code;
        _fontDict = dict;
        _privateDict = null;
        _subFont = null;
        _font = null;
        _stackSize = stackSize;
        return Run(file, start, limit);
    }

    /// <summary>
    /// Reads a Private DICT, FreeType's cff_load_private_dict's run of the parser; a CFF2 one blends its numbers at
    /// the subfont's design coordinates.
    /// </summary>
    public FontError RunPrivateDict(
        ReadOnlySpan<byte> file, long start, long limit, int stackSize, CffFont font, CffSubFont subFont)
    {
        _objectCode = font.IsCff2 ? Cff2PrivateCode : PrivateCode;
        _fontDict = null;
        _privateDict = subFont.PrivateDict;
        _subFont = subFont;
        _font = font;
        _stackSize = stackSize;
        _blendedCount = 0;
        FontError error = Run(file, start, limit);
        _blendedCount = 0;
        return error;
    }

    private FontError Run(ReadOnlySpan<byte> file, long start, long limit)
    {
        _top = 0;
        _limit = limit;
        long cursor = start;
        while (cursor < limit)
        {
            int value = file[(int)cursor];

            // 31 was an old multiple-master operator and 255 is reserved; FreeType takes both as operators.
            if (value >= 27 && value != 31 && value != 255)
            {
                if (_top >= _stackSize)
                {
                    return FontError.InvalidArgument;
                }

                _stack[_top++] = cursor;
                cursor = SkipNumber(file, cursor, limit, value, out bool unterminated);
                if (unterminated)
                {
                    // An unfinished real at the DICT's end is invalid but harmless: FreeType stops there.
                    return FontError.None;
                }
            }
            else
            {
                if (_top >= _stackSize)
                {
                    return FontError.InvalidArgument;
                }

                int code = value;
                if (value == TwoByteOperator)
                {
                    cursor++;
                    if (cursor >= limit)
                    {
                        return FontError.InvalidArgument;
                    }

                    code = 0x100 | file[(int)cursor];
                }

                FontError error = Operate(file, code | _objectCode, out Kind kind);
                if (error != FontError.None)
                {
                    return error;
                }

                // A blend leaves its results for the operator after it.
                if (kind != Kind.Blend)
                {
                    _top = 0;
                }
            }

            cursor++;
        }

        return FontError.None;
    }

    // Where the number at cursor ends: its last byte, which the loop steps past.
    private static long SkipNumber(ReadOnlySpan<byte> file, long cursor, long limit, int value, out bool unterminated)
    {
        unterminated = false;
        if (value == CffNumbers.RealStart)
        {
            cursor++;
            for (; ; )
            {
                if (cursor >= limit)
                {
                    unterminated = true;
                    return cursor;
                }

                if (file[(int)cursor] >> 4 == 15 || (file[(int)cursor] & 0xF) == 15)
                {
                    return cursor;
                }

                cursor++;
            }
        }

        return value switch
        {
            28 => cursor + 2,
            29 => cursor + 4,
            > 246 => cursor + 1,
            _ => cursor,
        };
    }

    // The operator's handler, as FreeType's cff_field_handlers lists them for each kind of DICT.
    private FontError Operate(ReadOnlySpan<byte> file, int code, out Kind kind)
    {
        kind = KindOf(code);
        if (kind == Kind.Unknown)
        {
            return FontError.None;
        }

        // Every operator but a delta array needs an argument.
        if (kind != Kind.Delta && _top < 1)
        {
            return FontError.InvalidArgument;
        }

        return kind switch
        {
            Kind.Callback => Callback(file, code),
            Kind.Delta => StoreDelta(file, code),
            Kind.Blend => Blend(file),
            _ => StoreNumber(file, code),
        };
    }

    private static Kind KindOf(int code)
    {
        int op = code & 0xFFF;
        return (code & 0xF000) switch
        {
            TopDictCode => op switch
            {
                0x107 or 5 or 18 or 0x118 or 0x11E => Kind.Callback,
                0 or 1 or 0x100 or 2 or 3 or 4 or 0x101 or 0x102 or 0x103 or 0x104 or 0x105 or 0x106 or 13 or 0x108
                    or 15 or 16 or 17 or 0x114 or 0x115 or (>= 0x11F and <= 0x126) => Kind.Ignored,
                _ => Kind.Unknown,
            },
            PrivateCode => op switch
            {
                6 or 7 or 8 or 9 or 0x10C or 0x10D => Kind.Delta,
                0x109 or 0x10A or 0x10B or 10 or 11 or 0x10E or 0x10F or 0x110 or 0x111 or 0x112 or 0x113 or 19
                    or 20 or 21 => Kind.Ignored,
                _ => Kind.Unknown,
            },
            Cff2TopDictCode => op switch
            {
                0x107 or 25 => Kind.Callback,
                17 or 0x124 or 0x125 or 24 => Kind.Ignored,
                _ => Kind.Unknown,
            },
            Cff2FontDictCode => op switch
            {
                18 or 0x107 => Kind.Callback,
                _ => Kind.Unknown,
            },
            Cff2PrivateCode => op switch
            {
                6 or 7 or 8 or 9 or 0x10C or 0x10D => Kind.Delta,
                0x109 or 0x10A or 0x10B or 10 or 11 or 0x111 or 0x112 or 19 => Kind.Ignored,
                22 => Kind.Callback,
                23 => Kind.Blend,
                _ => Kind.Unknown,
            },
            _ => Kind.Unknown,
        };
    }

    // cff_parse_num on the stack's entry.
    private long Number(ReadOnlySpan<byte> file, int entry)
    {
        long at = _stack[entry];
        return at < 0 ? CffNumbers.BlendedNumber(_blended[~at]) : CffNumbers.Number(file, at, _limit);
    }

    // do_fixed on the stack's entry.
    private long Fixed(ReadOnlySpan<byte> file, int entry, long scaling)
    {
        long at = _stack[entry];
        return at < 0 ? CffNumbers.BlendedFixed(_blended[~at], scaling) : CffNumbers.Fixed(file, at, _limit, scaling);
    }

    // cff_parse_fixed_dynamic on the stack's entry; FreeType reads a blended value here as the 255 operator it is
    // stored as, which only a Private DICT has and no Private DICT operator reads this way.
    private long DynamicFixed(ReadOnlySpan<byte> file, int entry, out long scaling)
    {
        return CffNumbers.DynamicFixed(file, _stack[entry], _limit, out scaling);
    }

    // The number kinds, stored at each field's size; the fields the port doesn't keep are read and dropped.
    private FontError StoreNumber(ReadOnlySpan<byte> file, int code)
    {
        CffFontDict? dict = _fontDict;
        CffPrivateDict? priv = _privateDict;
        int op = code & 0xFFF;
        bool fontDict = (code & 0xF000) is TopDictCode or Cff2TopDictCode;
        if (fontDict && dict is not null)
        {
            switch (op)
            {
                case 0x101:
                    dict.IsFixedPitch = (byte)Number(file, 0) != 0;
                    break;
                case 0x102:
                    dict.ItalicAngle = Fixed(file, 0, 0);
                    break;
                case 0x103:
                    dict.UnderlinePosition = (short)Number(file, 0);
                    break;
                case 0x104:
                    dict.UnderlineThickness = (short)Number(file, 0);
                    break;
                case 0x106:
                    dict.CharstringType = (int)Number(file, 0);
                    break;
                case 15:
                    dict.CharsetOffset = (ulong)Number(file, 0);
                    break;
                case 16:
                    dict.EncodingOffset = (ulong)Number(file, 0);
                    break;
                case 17:
                    dict.CharstringsOffset = (ulong)Number(file, 0);
                    break;
                case 0x124:
                    dict.CidFdArrayOffset = (ulong)Number(file, 0);
                    break;
                case 0x125:
                    dict.CidFdSelectOffset = (ulong)Number(file, 0);
                    break;
                case 24:
                    dict.VariationStoreOffset = (ulong)Number(file, 0);
                    break;
            }

            return FontError.None;
        }

        if (priv is null)
        {
            return FontError.None;
        }

        switch (op)
        {
            case 0x109:
                priv.BlueScale = Fixed(file, 0, 3);
                break;
            case 0x10A:
                priv.BlueShift = Number(file, 0);
                break;
            case 0x10B:
                priv.BlueFuzz = Number(file, 0);
                break;
            case 10:
                priv.StandardWidth = Number(file, 0);
                break;
            case 11:
                priv.StandardHeight = Number(file, 0);
                break;
            case 0x111:
                priv.LanguageGroup = (int)Number(file, 0);
                break;
            case 0x112:
                priv.ExpansionFactor = Fixed(file, 0, 0);
                break;
            case 0x113:
                priv.InitialRandomSeed = Number(file, 0);
                break;
            case 19:
                priv.LocalSubroutinesOffset = (ulong)Number(file, 0);
                break;
            case 20:
                priv.DefaultWidth = Number(file, 0);
                break;
            case 21:
                priv.NominalWidth = Number(file, 0);
                break;
        }

        return FontError.None;
    }

    // cff_kind_delta and cff_kind_delta_fixed: each value the sum of those before it, as many as the array holds.
    private FontError StoreDelta(ReadOnlySpan<byte> file, int code)
    {
        CffPrivateDict? priv = _privateDict;
        if (priv is null)
        {
            return FontError.None;
        }

        int op = code & 0xFFF;
        long[]? values = op switch
        {
            BlueValuesOperator => priv.BlueValues,
            OtherBluesOperator => priv.OtherBlues,
            FamilyBluesOperator => priv.FamilyBlues,
            FamilyOtherBluesOperator => priv.FamilyOtherBlues,
            _ => null,
        };
        if (values is null)
        {
            // StemSnapH and StemSnapV, which the hinter doesn't read.
            return FontError.None;
        }

        int count = Math.Min(_top, values.Length);
        long sum = 0;
        for (int i = 0; i < count; i++)
        {
            sum = unchecked(sum + Fixed(file, i, 0));
            values[i] = sum;
        }

        switch (op)
        {
            case BlueValuesOperator:
                priv.BlueValueCount = count;
                break;
            case OtherBluesOperator:
                priv.OtherBlueCount = count;
                break;
            case FamilyBluesOperator:
                priv.FamilyBlueCount = count;
                break;
            default:
                priv.FamilyOtherBlueCount = count;
                break;
        }

        return FontError.None;
    }

    private FontError Callback(ReadOnlySpan<byte> file, int code)
    {
        int op = code & 0xFFF;
        return op switch
        {
            0x107 => FontMatrix(file),
            5 => FontBox(file),
            18 => PrivateDict(file),
            0x118 => MultipleMaster(file),
            0x11E => RegistryOrderingSupplement(file),
            25 => MaximumStack(file),
            _ => VariationIndex(file),
        };
    }

    // cff_parse_font_matrix: six numbers scaled alike by the largest's power of ten, which becomes the units per em;
    // unlikely scalings or a degenerate matrix give the identity. Too few numbers are FreeType's Stack_Underflow.
    private FontError FontMatrix(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        if (_top < 6)
        {
            return FontError.InvalidArgument;
        }

        Span<long> values = stackalloc long[6];
        Span<long> scalings = stackalloc long[6];
        dict.HasFontMatrix = true;
        long maximum = long.MinValue;
        long minimum = long.MaxValue;
        for (int i = 0; i < 6; i++)
        {
            values[i] = DynamicFixed(file, i, out scalings[i]);
            if (values[i] != 0)
            {
                maximum = Math.Max(maximum, scalings[i]);
                minimum = Math.Min(minimum, scalings[i]);
            }
        }

        // FreeType subtracts these as longs; the difference of the two extremes wraps.
        long spread = unchecked(maximum - minimum);
        if (maximum < -9 || maximum > 0 || spread < 0 || spread > 9)
        {
            SetIdentity(dict);
            return FontError.None;
        }

        for (int i = 0; i < 6; i++)
        {
            long value = values[i];
            if (value == 0)
            {
                continue;
            }

            long divisor = CffNumbers.PowerTen(maximum - scalings[i]);
            long halfDivisor = divisor >> 1;
            if (value < 0)
            {
                values[i] = long.MinValue + halfDivisor < value ? (value - halfDivisor) / divisor
                    : long.MinValue / divisor;
            }
            else
            {
                values[i] = long.MaxValue - halfDivisor > value ? (value + halfDivisor) / divisor
                    : long.MaxValue / divisor;
            }
        }

        dict.MatrixXx = values[0];
        dict.MatrixYx = values[1];
        dict.MatrixXy = values[2];
        dict.MatrixYy = values[3];
        dict.OffsetX = values[4];
        dict.OffsetY = values[5];
        dict.UnitsPerEm = (ulong)CffNumbers.PowerTen(-maximum);
        if (!MatrixIsInvertible(dict.MatrixXx, dict.MatrixXy, dict.MatrixYx, dict.MatrixYy))
        {
            SetIdentity(dict);
        }

        return FontError.None;
    }

    // cff_parse_font_bbox: four numbers, each rounded to whole units in 16.16.
    private FontError FontBox(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        if (_top < 4)
        {
            return FontError.InvalidArgument;
        }

        dict.BoxXMin = RoundFix(Fixed(file, 0, 0));
        dict.BoxYMin = RoundFix(Fixed(file, 1, 0));
        dict.BoxXMax = RoundFix(Fixed(file, 2, 0));
        dict.BoxYMax = RoundFix(Fixed(file, 3, 0));
        return FontError.None;
    }

    // FT_RoundFix.
    private static long RoundFix(long value)
    {
        long half = value < 0 ? 0x8000L - 1 : 0x8000L;
        return unchecked(value + half) & ~0xFFFFL;
    }

    private static void SetIdentity(CffFontDict dict)
    {
        dict.MatrixXx = 0x10000;
        dict.MatrixYx = 0;
        dict.MatrixXy = 0;
        dict.MatrixYy = 0x10000;
        dict.OffsetX = 0;
        dict.OffsetY = 0;
        dict.UnitsPerEm = 1;
    }

    /// <summary>FT_Matrix_Check: whether a matrix of 32-bit values is far enough from singular to use.</summary>
    public static bool MatrixIsInvertible(long xx, long xy, long yx, long yy)
    {
        long all = FixedMath.Abs(xx) | FixedMath.Abs(xy) | FixedMath.Abs(yx) | FixedMath.Abs(yy);
        if (all == 0 || all > 0x7FFFFFFFL)
        {
            return false;
        }

        int shift = FixedMath.Msb((uint)all) - 12;
        if (shift > 0)
        {
            xx >>= shift;
            xy >>= shift;
            yx >>= shift;
            yy >>= shift;
        }

        unchecked
        {
            ulong determinant = 32U * (ulong)FixedMath.Abs((xx * yy) - (xy * yx));
            ulong squares = (ulong)(xx * xx) + (ulong)(xy * xy) + (ulong)(yx * yx) + (ulong)(yy * yy);
            return determinant > squares;
        }
    }

    // cff_parse_private_dict: the Private DICT's size and offset, neither negative.
    private FontError PrivateDict(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        if (_top < 2)
        {
            return FontError.InvalidArgument;
        }

        long size = Number(file, 0);
        if (size < 0)
        {
            return FontError.InvalidFileFormat;
        }

        dict.PrivateSize = (ulong)size;
        long offset = Number(file, 1);
        if (offset < 0)
        {
            return FontError.InvalidFileFormat;
        }

        dict.PrivateOffset = (ulong)offset;
        return FontError.None;
    }

    // cff_parse_multiple_master: 2 to 16 designs; only the count and the axes are kept.
    private FontError MultipleMaster(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        if (_top < 5)
        {
            return FontError.InvalidArgument;
        }

        long designs = Number(file, 0);
        if (designs is > 16 or < 2)
        {
            return FontError.InvalidFileFormat;
        }

        dict.DesignCount = (ushort)designs;
        dict.AxisCount = (ushort)(_top - 4);
        return FontError.None;
    }

    // cff_parse_cid_ros: the registry, ordering and supplement that make a font CID-keyed.
    private FontError RegistryOrderingSupplement(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        if (_top < 3)
        {
            return FontError.InvalidArgument;
        }

        dict.CidRegistry = (uint)Number(file, 0);
        dict.CidOrdering = (uint)Number(file, 1);
        dict.CidSupplement = Number(file, 2);
        return FontError.None;
    }

    // cff_parse_maxstack, which clamps CFF2's stack to the one size FreeType allows.
    private FontError MaximumStack(ReadOnlySpan<byte> file)
    {
        CffFontDict dict = _fontDict!;
        uint stack = (uint)Number(file, 0);
        stack = Math.Min(stack, Cff2MaximumStack);
        dict.MaximumStack = Math.Max(stack, Cff2DefaultStack);
        return FontError.None;
    }

    // cff_parse_vsindex: the item variation data the Private DICT's blends use, not to be changed after one.
    // FreeType's Syntax_Error for a vsindex after a blend is the port's InvalidArgument.
    private FontError VariationIndex(ReadOnlySpan<byte> file)
    {
        if (_subFont is null || _privateDict is null)
        {
            return FontError.InvalidFileFormat;
        }

        if (_subFont.Blend.Used)
        {
            return FontError.InvalidArgument;
        }

        _privateDict.VariationIndex = (uint)Number(file, 0);
        return FontError.None;
    }

    // cff_parse_blend and cff_blend_doBlend: the last number says how many values to blend; each is its default
    // plus its deltas weighted by the blend vector, in 16.16, and only the blended values are left.
    private FontError Blend(ReadOnlySpan<byte> file)
    {
        CffSubFont? subFont = _subFont;
        CffFont? font = _font;
        if (subFont is null || font is null || _privateDict is null)
        {
            return FontError.InvalidFileFormat;
        }

        CffBlend blend = subFont.Blend;
        uint index = _privateDict.VariationIndex;
        ReadOnlySpan<long> normalized = subFont.Normalized;
        if (blend.NeedsBuilding(index, normalized))
        {
            FontError built = blend.Build(font.VariationStore, index, normalized);
            if (built != FontError.None)
            {
                return built;
            }
        }

        uint blends = (uint)Number(file, _top - 1);
        if (blends > (uint)_stackSize)
        {
            return FontError.InvalidFileFormat;
        }

        FontError error = DoBlend(file, blend, blends);
        blend.Used = true;
        return error;
    }

    private FontError DoBlend(ReadOnlySpan<byte> file, CffBlend blend, uint blends)
    {
        uint operands = blends * (uint)blend.Length;
        uint count = (uint)(_top - 1);

        // FreeType's Stack_Underflow, the port's InvalidArgument.
        if (operands > count)
        {
            return FontError.InvalidArgument;
        }

        int first = (int)(count - operands);
        int delta = first + (int)blends;
        if (_blendedCount + (int)blends > _blended.Length)
        {
            Array.Resize(ref _blended, Math.Max(_blended.Length * 2, _blendedCount + (int)blends));
        }

        ReadOnlySpan<int> weights = blend.Vector;
        for (int i = 0; i < (int)blends; i++)
        {
            long sum = Fixed(file, first + i, 0);
            for (int j = 1; j < blend.Length; j++)
            {
                sum = unchecked(sum + FixedMath.MulFix(Fixed(file, delta++, 0), weights[j]));
            }

            // Kept as the 32 bits FreeType writes after its 255 operator.
            _blended[_blendedCount] = unchecked((int)(uint)sum);
            _stack[first + i] = ~_blendedCount;
            _blendedCount++;
        }

        _top = first + (int)blends;
        return FontError.None;
    }
}
