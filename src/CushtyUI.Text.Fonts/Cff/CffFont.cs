// Follows FreeType 2.14.3's src/cff/cffload.c and the font setup of src/cff/cffobjs.c, the 64-bit build (FreeType
// License; David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts.Cff;

/// <summary>
/// A Top DICT or Font DICT with its Private DICT, local subroutines, blend vector and random number state: FreeType's
/// CFF_SubFontRec.
/// </summary>
internal sealed class CffSubFont
{
    private long[] _normalized = [];
    private int _normalizedLength;

    public readonly CffFontDict FontDict = new();
    public readonly CffPrivateDict PrivateDict = new();
    public readonly CffBlend Blend = new();

    /// <summary>Where each local subroutine starts in the file, and last where the last ends.</summary>
    public long[] LocalSubroutines = [];

    public uint LocalSubroutineCount;

    /// <summary>The state of the charstring operator random, which goes on from one glyph to the next.</summary>
    public uint Random;

    /// <summary>The normalised coordinates the Private DICT was last read at, none at the default.</summary>
    public ReadOnlySpan<long> Normalized => _normalized.AsSpan(0, _normalizedLength);

    public void SetNormalized(ReadOnlySpan<long> normalized)
    {
        if (normalized.Length > _normalized.Length)
        {
            _normalized = new long[normalized.Length];
        }

        normalized.CopyTo(_normalized);
        _normalizedLength = normalized.Length;
    }
}

/// <summary>
/// A CFF or CFF2 table as FreeType's cff_font_load reads it from an OpenType font, and as cff_face_init then sets
/// its font matrices up: the header, the INDEXes, the Top DICT and its Private DICT, a CID-keyed or CFF2 font's
/// Font DICTs and FDSelect, the global and local subroutines, the charset, and a CFF2 font's item variation store.
/// A table FreeType refuses, and so refuses the face, is refused here at the same check. Reading is through the
/// file as FreeType's stream reads it, an offset bounded by the file's end, not the table's.
/// </summary>
internal sealed class CffFont
{
    // CFF_MAX_CID_FONTS: FreeType reads no Font DICTs of an FDArray with more.
    private const int MaximumFontDicts = 256;

    // The largest charsets that are predefined: ISOAdobe, Expert and ExpertSubset.
    private const int IsoAdobeCount = 229;
    private const int ExpertCount = 166;
    private const int ExpertSubsetCount = 87;

    private CffInterpreter? _interpreter;
    private bool _hasFdSelect;
    private byte _fontDictSelectFormat;
    private long _fontDictSelectData;
    private uint _fontDictSelectSize;

    // FreeType's small cache of the last range found in a format 3 FDSelect, which can give another answer than a
    // search where the ranges overlap, so it is kept as FreeType keeps it.
    private uint _cacheFirst;
    private uint _cacheCount;
    private byte _cacheFd;

    private CffFont(bool cff2, bool pure, long baseOffset)
    {
        IsCff2 = cff2;
        IsPure = pure;
        BaseOffset = baseOffset;
    }

    public bool IsCff2 { get; }

    /// <summary>
    /// Whether FreeType reads the table as a pure CFF font, as it does in an OpenType font without head: then the
    /// face's metrics come from the CFF, and a CID-keyed font's glyphs are asked for by CID.
    /// </summary>
    public bool IsPure { get; }

    /// <summary>Where the table starts in the file.</summary>
    public long BaseOffset { get; }

    public CffIndex Charstrings;

    public uint GlyphCount => Charstrings.Count;

    /// <summary>Where each global subroutine starts in the file, and last where the last ends.</summary>
    public long[] GlobalSubroutines = [];

    public uint GlobalSubroutineCount;

    public readonly CffSubFont TopFont = new();

    /// <summary>A CID-keyed or CFF2 font's Font DICTs, none for another font.</summary>
    public CffSubFont[] SubFonts = [];

    /// <summary>Each glyph's string id, for seac's lookup by standard code; null in CFF2 or without glyphs.</summary>
    public ushort[]? CharsetIds;

    /// <summary>A pure CID-keyed font's glyph of each CID, the lowest where several share one; else null.</summary>
    public ushort[]? CidGlyphs;

    public CffVariationStore VariationStore = CffVariationStore.Empty;

    /// <summary>The DICT parser, kept for reading a CFF2 Private DICT again at new design coordinates.</summary>
    public readonly CffDictParser Parser = new();

    public bool IsCidKeyed => TopFont.FontDict.CidRegistry != CffFontDict.Missing;

    /// <summary>The charstring interpreter and its state, made at the first glyph loaded.</summary>
    public CffInterpreter Interpreter => _interpreter ??= new CffInterpreter(this);

    /// <summary>
    /// Finds CFF2, else CFF, as FreeType's cff_face_init does, and reads it; the units per em are the face's, for
    /// a Top DICT without a font matrix, or 1000 for a pure CFF font.
    /// </summary>
    public static FontError Load(
        ReadOnlySpan<byte> file, SfntDirectory directory, int unitsPerEm, bool pure, out CffFont? font)
    {
        font = null;
        bool cff2 = directory.TryFind(SfntTag.Cff2, out SfntTable table);
        if (!cff2 && !directory.TryFind(SfntTag.Cff, out table))
        {
            return FontError.MissingTable;
        }

        if (table.Offset > file.Length)
        {
            return FontError.Truncated;
        }

        var loaded = new CffFont(cff2, pure, table.Offset);
        FontError error = loaded.Read(file);
        if (error != FontError.None)
        {
            return error;
        }

        loaded.SetUpMatrices(pure ? 1000 : unitsPerEm);
        font = loaded;
        return FontError.None;
    }

    // cff_font_load for a font that isn't pure CFF.
    private FontError Read(ReadOnlySpan<byte> file)
    {
        var stream = new SfntStream(file, BaseOffset);
        if (!stream.EnterFrame(3, out SfntFrame header))
        {
            return FontError.Truncated;
        }

        byte major = header.NextByte();
        header.NextByte();
        byte headerSize = header.NextByte();
        CffIndex fontDicts = default;
        if (IsCff2)
        {
            if (major != 2 || headerSize < 5)
            {
                return FontError.UnknownFileFormat;
            }

            if (!stream.ReadUInt16(out ushort topDictLength))
            {
                return FontError.Truncated;
            }

            if (!stream.Seek(BaseOffset + headerSize))
            {
                return FontError.Truncated;
            }

            // CFF2's Top DICT follows the header, its length there: FreeType keeps it as an INDEX of no count.
            fontDicts.DataOffset = stream.Position;
            fontDicts.DataSize = topDictLength;
            if (!stream.Skip(topDictLength))
            {
                return FontError.Truncated;
            }

            FontError error = CffIndex.Read(ref stream, true, true, out CffIndex globals);
            if (error != FontError.None)
            {
                return error;
            }

            GlobalSubroutineCount = globals.Count;
            return ReadRest(file, ref stream, fontDicts, globals);
        }

        if (!stream.ReadByte(out byte absoluteOffset))
        {
            return FontError.Truncated;
        }

        if (major != 1 || headerSize < 4 || absoluteOffset > 4)
        {
            return FontError.UnknownFileFormat;
        }

        if (!stream.Seek(BaseOffset + headerSize))
        {
            return FontError.Truncated;
        }

        FontError read = ReadIndexes(file, ref stream, IsPure, out fontDicts, out CffIndex globalIndex);
        if (read != FontError.None)
        {
            return read;
        }

        GlobalSubroutineCount = globalIndex.Count;
        return ReadRest(file, ref stream, fontDicts, globalIndex);
    }

    // CFF's Name, Top DICT, String and Global Subr INDEXes.
    private static FontError ReadIndexes(
        ReadOnlySpan<byte> file, ref SfntStream stream, bool pure, out CffIndex fontDicts, out CffIndex globals)
    {
        fontDicts = default;
        globals = default;
        FontError error = CffIndex.Read(ref stream, false, false, out CffIndex names);
        if (error != FontError.None)
        {
            return error;
        }

        // An empty name must be the only font of the CFF.
        if (names.Count > 1 && names.DataSize < names.Count)
        {
            return FontError.InvalidFileFormat;
        }

        error = CffIndex.Read(ref stream, false, false, out fontDicts);
        if (error != FontError.None)
        {
            return error;
        }

        error = CffIndex.Read(ref stream, true, false, out CffIndex strings);
        if (error != FontError.None)
        {
            return error;
        }

        error = CffIndex.Read(ref stream, true, false, out globals);
        if (error != FontError.None)
        {
            return error;
        }

        // FreeType makes the strings into a pool, which needs their offsets.
        if (!strings.OffsetsFit(file.Length))
        {
            return FontError.Truncated;
        }

        // A Top DICT for each name, and only one font in an OpenType font that isn't read as pure CFF.
        if (names.Count > fontDicts.Count || (!pure && names.Count > 1))
        {
            return FontError.InvalidFileFormat;
        }

        return FontError.None;
    }

    // cff_font_load from the Top DICT on.
    private FontError ReadRest(ReadOnlySpan<byte> file, ref SfntStream stream, CffIndex fontDicts, CffIndex globals)
    {
        int topCode = IsCff2 ? CffDictParser.Cff2TopDictCode : CffDictParser.TopDictCode;
        FontError error = LoadSubFont(file, TopFont, fontDicts, 0, topCode);
        if (error != FontError.None)
        {
            return error;
        }

        CffFontDict top = TopFont.FontDict;
        if (!SeekTo(ref stream, file, unchecked((ulong)BaseOffset + top.CharstringsOffset)))
        {
            return FontError.Truncated;
        }

        error = CffIndex.Read(ref stream, false, IsCff2, out Charstrings);
        if (error != FontError.None)
        {
            return error;
        }

        if (IsCidKeyed || IsCff2)
        {
            error = LoadFontDicts(file, ref stream);
            if (error != FontError.None)
            {
                return error;
            }
        }

        if (top.CharstringsOffset == 0)
        {
            return FontError.InvalidFileFormat;
        }

        error = globals.Pointers(file, out GlobalSubroutines);
        if (error != FontError.None)
        {
            return error;
        }

        if (!IsCff2 && GlyphCount > 0)
        {
            error = LoadCharset(file, top.CharsetOffset);
            if (error == FontError.None && IsCidKeyed && IsPure)
            {
                ComputeCids();
            }

            if (error == FontError.None && !IsCidKeyed)
            {
                error = CheckEncoding(file, top.EncodingOffset);
            }
        }

        return error;
    }

    // The CID-keyed or CFF2 part of cff_font_load: the item variation store, the FDArray's Font DICTs, FDSelect.
    private FontError LoadFontDicts(ReadOnlySpan<byte> file, ref SfntStream stream)
    {
        CffFontDict top = TopFont.FontDict;
        FontError error = CffVariationStore.Read(file, BaseOffset, top.VariationStoreOffset, out VariationStore);
        if (error != FontError.None)
        {
            return error;
        }

        if (!SeekTo(ref stream, file, unchecked((ulong)BaseOffset + top.CidFdArrayOffset)))
        {
            return FontError.Truncated;
        }

        error = CffIndex.Read(ref stream, false, IsCff2, out CffIndex fontDicts);
        if (error != FontError.None)
        {
            return error;
        }

        // FreeType's quirk: with too many it goes on without an error, and without Font DICTs.
        if (fontDicts.Count > MaximumFontDicts)
        {
            return FontError.None;
        }

        SubFonts = new CffSubFont[fontDicts.Count];
        for (int i = 0; i < SubFonts.Length; i++)
        {
            SubFonts[i] = new CffSubFont();
        }

        int code = IsCff2 ? CffDictParser.Cff2FontDictCode : CffDictParser.TopDictCode;
        for (uint i = 0; i < fontDicts.Count; i++)
        {
            error = LoadSubFont(file, SubFonts[i], fontDicts, i, code);
            if (error != FontError.None)
            {
                return error;
            }
        }

        // CFF2 leaves FDSelect out where there is one Font DICT.
        if (!IsCff2 || fontDicts.Count > 1)
        {
            return LoadFdSelect(file, unchecked((ulong)BaseOffset + top.CidFdSelectOffset));
        }

        return FontError.None;
    }

    // cff_subfont_load.
    private FontError LoadSubFont(ReadOnlySpan<byte> file, CffSubFont subFont, CffIndex dicts, uint index, int code)
    {
        bool cff2 = code is CffDictParser.Cff2TopDictCode or CffDictParser.Cff2FontDictCode;
        int stackSize = cff2 ? (int)CffDictParser.Cff2DefaultStack : CffDictParser.MaximumStackDepth;
        CffFontDict dict = subFont.FontDict;
        dict.Reset(cff2);
        long at;
        long length;
        if (dicts.Count != 0)
        {
            FontError access = dicts.Element(file, index, out at, out length);
            if (access != FontError.None)
            {
                return access;
            }
        }
        else
        {
            // CFF2's Top DICT, which has no INDEX, extracted from the stream as FreeType does.
            at = dicts.DataOffset;
            length = dicts.DataSize;
            if (!SfntStream.FrameFits(file.Length, at, length))
            {
                return FontError.Truncated;
            }
        }

        FontError error = Parser.RunFontDict(file, at, at + length, code, stackSize, dict);
        if (error != FontError.None)
        {
            return error;
        }

        // A CID-keyed font's Top DICT has no Private DICT of its own.
        if (dict.CidRegistry != CffFontDict.Missing)
        {
            return FontError.None;
        }

        error = LoadPrivateDict(file, subFont, []);
        if (error != FontError.None)
        {
            return error;
        }

        if (!cff2)
        {
            // FreeType seeds this from its driver's own state, set from memory addresses, which nothing can
            // reproduce; the port takes the seed FreeType takes where that state is 0: the Private DICT's.
            subFont.Random = (uint)subFont.PrivateDict.InitialRandomSeed;
        }

        CffPrivateDict priv = subFont.PrivateDict;
        if (priv.LocalSubroutinesOffset == 0)
        {
            return FontError.None;
        }

        var stream = new SfntStream(file, 0);
        ulong subroutines = unchecked((ulong)BaseOffset + dict.PrivateOffset + priv.LocalSubroutinesOffset);
        if (!SeekTo(ref stream, file, subroutines))
        {
            return FontError.Truncated;
        }

        error = CffIndex.Read(ref stream, true, cff2, out CffIndex locals);
        if (error != FontError.None)
        {
            return error;
        }

        subFont.LocalSubroutineCount = locals.Count;
        return locals.Pointers(file, out subFont.LocalSubroutines);
    }

    /// <summary>
    /// cff_load_private_dict: the subfont's Private DICT, at the given normalised coordinates for a CFF2 font's
    /// blends, its values sanitised as FreeType's are. A subfont without one keeps what it had.
    /// </summary>
    public FontError LoadPrivateDict(ReadOnlySpan<byte> file, CffSubFont subFont, ReadOnlySpan<long> normalized)
    {
        CffFontDict dict = subFont.FontDict;
        CffPrivateDict priv = subFont.PrivateDict;
        subFont.Blend.Used = false;
        if (dict.PrivateOffset == 0 || dict.PrivateSize == 0)
        {
            return FontError.None;
        }

        priv.Reset();
        subFont.SetNormalized(normalized);
        int stackSize = IsCff2 ? (int)TopFont.FontDict.MaximumStack + 1 : CffDictParser.MaximumStackDepth + 1;
        var stream = new SfntStream(file, 0);
        if (!SeekTo(ref stream, file, unchecked((ulong)BaseOffset + dict.PrivateOffset)))
        {
            return FontError.Truncated;
        }

        long start = stream.Position;
        if (dict.PrivateSize > long.MaxValue || !stream.EnterFrame((long)dict.PrivateSize, out _))
        {
            return FontError.Truncated;
        }

        FontError error = Parser.RunPrivateDict(file, start, start + (long)dict.PrivateSize, stackSize, this, subFont);
        if (error != FontError.None)
        {
            return error;
        }

        priv.BlueValueCount &= ~1;
        if (priv.InitialRandomSeed < 0)
        {
            priv.InitialRandomSeed = -priv.InitialRandomSeed;
        }
        else if (priv.InitialRandomSeed == 0)
        {
            priv.InitialRandomSeed = 987654321;
        }

        // FreeType's ad hoc limits, against overflow later.
        if (priv.BlueShift is > 1000 or < 0)
        {
            priv.BlueShift = 7;
        }

        if (priv.BlueFuzz is > 1000 or < 0)
        {
            priv.BlueFuzz = 1;
        }

        return FontError.None;
    }

    // CFF_Load_FD_Select.
    private FontError LoadFdSelect(ReadOnlySpan<byte> file, ulong offset)
    {
        var stream = new SfntStream(file, 0);
        if (!SeekTo(ref stream, file, offset) || !stream.ReadByte(out byte format))
        {
            return FontError.Truncated;
        }

        _fontDictSelectFormat = format;
        _cacheCount = 0;
        uint size;
        switch (format)
        {
            case 0:
                size = GlyphCount;
                break;
            case 3:
                if (!stream.ReadUInt16(out ushort ranges))
                {
                    return FontError.Truncated;
                }

                if (ranges == 0)
                {
                    return FontError.InvalidFileFormat;
                }

                size = (ranges * 3U) + 2;
                break;
            default:
                return FontError.InvalidFileFormat;
        }

        _fontDictSelectData = stream.Position;
        _fontDictSelectSize = size;
        if (!stream.EnterFrame(size, out _))
        {
            return FontError.Truncated;
        }

        _hasFdSelect = true;
        return FontError.None;
    }

    /// <summary>cff_fd_select_get: the Font DICT of a glyph, 0 without FDSelect.</summary>
    public byte FontDictOf(ReadOnlySpan<byte> file, uint glyph)
    {
        if (!_hasFdSelect)
        {
            return 0;
        }

        if (_fontDictSelectFormat == 0)
        {
            return file[(int)(_fontDictSelectData + glyph)];
        }

        if (_fontDictSelectFormat != 3)
        {
            return 0;
        }

        if (unchecked(glyph - _cacheFirst) < _cacheCount)
        {
            return _cacheFd;
        }

        int cursor = (int)_fontDictSelectData;
        int end = cursor + (int)_fontDictSelectSize;
        uint first = BigEndian.UInt16(file, cursor);
        cursor += 2;
        do
        {
            if (glyph < first)
            {
                break;
            }

            byte fd = file[cursor++];
            uint limit = BigEndian.UInt16(file, cursor);
            cursor += 2;
            if (glyph < limit)
            {
                _cacheFirst = first;
                _cacheCount = limit - first;
                _cacheFd = fd;
                return fd;
            }

            first = limit;
        }
        while (cursor < end);

        return 0;
    }

    // cff_charset_load, without the inversion to CIDs a pure CID-keyed CFF needs.
    private FontError LoadCharset(ReadOnlySpan<byte> file, ulong offset)
    {
        uint glyphs = GlyphCount;
        if (offset <= 2)
        {
            ReadOnlySpan<ushort> predefined = offset switch
            {
                0 => CffStandardSets.IsoAdobeCharset,
                1 => CffStandardSets.ExpertCharset,
                _ => CffStandardSets.ExpertSubsetCharset,
            };
            int largest = offset switch
            {
                0 => IsoAdobeCount,
                1 => ExpertCount,
                _ => ExpertSubsetCount,
            };
            if (glyphs > largest)
            {
                return FontError.InvalidFileFormat;
            }

            CharsetIds = predefined[..(int)glyphs].ToArray();
            return FontError.None;
        }

        var stream = new SfntStream(file, 0);
        if (!SeekTo(ref stream, file, unchecked((ulong)BaseOffset + offset)) || !stream.ReadByte(out byte format))
        {
            return FontError.Truncated;
        }

        if (format is 0 && !SfntStream.FrameFits(file.Length, stream.Position, 2L * (glyphs - 1)))
        {
            return FontError.Truncated;
        }

        var ids = new ushort[glyphs];
        switch (format)
        {
            case 0:
                for (int j = 1; j < glyphs; j++)
                {
                    ids[j] = BigEndian.UInt16(file, (int)stream.Position + (2 * (j - 1)));
                }

                break;
            case 1:
            case 2:
                FontError error = ReadCharsetRanges(ref stream, format, ids);
                if (error != FontError.None)
                {
                    return error;
                }

                break;
            default:
                return FontError.InvalidFileFormat;
        }

        CharsetIds = ids;
        return FontError.None;
    }

    // cff_charset_compute_cids: the lowest glyph of each CID, the charset's ids being CIDs in a CID-keyed font.
    private void ComputeCids()
    {
        ushort[] ids = CharsetIds!;
        int largest = 0;
        foreach (ushort id in ids)
        {
            largest = Math.Max(largest, id);
        }

        var glyphs = new ushort[largest + 1];
        for (int i = ids.Length - 1; i >= 0; i--)
        {
            glyphs[ids[i]] = (ushort)i;
        }

        CidGlyphs = glyphs;
    }

    private static FontError ReadCharsetRanges(ref SfntStream stream, byte format, ushort[] ids)
    {
        uint glyph = 1;
        while (glyph < ids.Length)
        {
            if (!stream.ReadUInt16(out ushort id))
            {
                return FontError.Truncated;
            }

            uint left;
            if (format == 2)
            {
                if (!stream.ReadUInt16(out ushort wide))
                {
                    return FontError.Truncated;
                }

                left = wide;
            }
            else
            {
                if (!stream.ReadByte(out byte narrow))
                {
                    return FontError.Truncated;
                }

                left = narrow;
            }

            // FreeType rescues what it can of a range that runs past the last id.
            if (id > 0xFFFFL - left)
            {
                left = (uint)(0xFFFFL - id);
            }

            for (uint i = 0; glyph < ids.Length && i <= left; i++, glyph++)
            {
                ids[glyph] = id;
                id = unchecked((ushort)(id + 1));
            }
        }

        return FontError.None;
    }

    // cff_encoding_load, for whether FreeType refuses the encoding: the port makes no character map of it.
    private FontError CheckEncoding(ReadOnlySpan<byte> file, ulong offset)
    {
        if (offset <= 1)
        {
            return FontError.None;
        }

        var stream = new SfntStream(file, 0);
        if (!SeekTo(ref stream, file, unchecked((ulong)BaseOffset + offset))
            || !stream.ReadByte(out byte format)
            || !stream.ReadByte(out byte count))
        {
            return FontError.Truncated;
        }

        switch (format & 0x7F)
        {
            case 0:
                if (!stream.EnterFrame(count, out _))
                {
                    return FontError.Truncated;
                }

                break;
            case 1:
                for (int j = 0; j < count; j++)
                {
                    if (!stream.ReadByte(out _) || !stream.ReadByte(out _))
                    {
                        return FontError.Truncated;
                    }
                }

                break;
            default:
                return FontError.InvalidFileFormat;
        }

        if ((format & 0x80) == 0)
        {
            return FontError.None;
        }

        if (!stream.ReadByte(out byte supplements))
        {
            return FontError.Truncated;
        }

        for (int j = 0; j < supplements; j++)
        {
            if (!stream.ReadByte(out _) || !stream.ReadUInt16(out _))
            {
                return FontError.Truncated;
            }
        }

        return FontError.None;
    }

    // FT_STREAM_SEEK to an unsigned offset, which fails past the file's end.
    private static bool SeekTo(ref SfntStream stream, ReadOnlySpan<byte> file, ulong offset)
    {
        return offset <= (ulong)file.Length && stream.Seek((long)offset);
    }

    // cff_face_init's matrices: the Top DICT's normalised so its yy is 1 with the units per em scaled to match and
    // its offset made whole font units, then each Font DICT's concatenated with it and normalised the same way.
    private void SetUpMatrices(int unitsPerEm)
    {
        CffFontDict top = TopFont.FontDict;
        if (!top.HasFontMatrix)
        {
            top.UnitsPerEm = (ulong)unitsPerEm;
        }

        Normalize(top);
        for (int i = SubFonts.Length; i > 0; i--)
        {
            CffFontDict sub = SubFonts[i - 1].FontDict;
            if (sub.HasFontMatrix)
            {
                if (top.HasFontMatrix)
                {
                    long scaling = top.UnitsPerEm > 1 && sub.UnitsPerEm > 1
                        ? (long)Math.Min(top.UnitsPerEm, sub.UnitsPerEm)
                        : 1;
                    MultiplyScaled(top, sub, scaling);
                    sub.UnitsPerEm = (ulong)FixedMath.MulDiv((long)sub.UnitsPerEm, (long)top.UnitsPerEm, scaling);
                }
            }
            else
            {
                // The Top DICT's offset was already made whole units, and is made so again below: FreeType's quirk.
                sub.MatrixXx = top.MatrixXx;
                sub.MatrixXy = top.MatrixXy;
                sub.MatrixYx = top.MatrixYx;
                sub.MatrixYy = top.MatrixYy;
                sub.OffsetX = top.OffsetX;
                sub.OffsetY = top.OffsetY;
                sub.UnitsPerEm = top.UnitsPerEm;
            }

            Normalize(sub);
        }
    }

    private static void Normalize(CffFontDict dict)
    {
        long scale = dict.MatrixYy != 0 ? FixedMath.Abs(dict.MatrixYy) : FixedMath.Abs(dict.MatrixYx);
        if (scale != 0x10000)
        {
            dict.UnitsPerEm = (ulong)FixedMath.DivFix((long)dict.UnitsPerEm, scale);
            dict.MatrixXx = FixedMath.DivFix(dict.MatrixXx, scale);
            dict.MatrixYx = FixedMath.DivFix(dict.MatrixYx, scale);
            dict.MatrixXy = FixedMath.DivFix(dict.MatrixXy, scale);
            dict.MatrixYy = FixedMath.DivFix(dict.MatrixYy, scale);
            dict.OffsetX = FixedMath.DivFix(dict.OffsetX, scale);
            dict.OffsetY = FixedMath.DivFix(dict.OffsetY, scale);
        }

        dict.OffsetX >>= 16;
        dict.OffsetY >>= 16;
    }

    // FT_Matrix_Multiply_Scaled of the Top DICT's matrix into the Font DICT's, and FT_Vector_Transform_Scaled of
    // the Font DICT's offset by the Top DICT's matrix.
    private static void MultiplyScaled(CffFontDict top, CffFontDict sub, long scaling)
    {
        long scale = unchecked(0x10000L * scaling);
        long xx = unchecked(FixedMath.MulDiv(top.MatrixXx, sub.MatrixXx, scale)
            + FixedMath.MulDiv(top.MatrixXy, sub.MatrixYx, scale));
        long xy = unchecked(FixedMath.MulDiv(top.MatrixXx, sub.MatrixXy, scale)
            + FixedMath.MulDiv(top.MatrixXy, sub.MatrixYy, scale));
        long yx = unchecked(FixedMath.MulDiv(top.MatrixYx, sub.MatrixXx, scale)
            + FixedMath.MulDiv(top.MatrixYy, sub.MatrixYx, scale));
        long yy = unchecked(FixedMath.MulDiv(top.MatrixYx, sub.MatrixXy, scale)
            + FixedMath.MulDiv(top.MatrixYy, sub.MatrixYy, scale));
        sub.MatrixXx = xx;
        sub.MatrixXy = xy;
        sub.MatrixYx = yx;
        sub.MatrixYy = yy;
        long x = unchecked(FixedMath.MulDiv(sub.OffsetX, top.MatrixXx, scale)
            + FixedMath.MulDiv(sub.OffsetY, top.MatrixXy, scale));
        long y = unchecked(FixedMath.MulDiv(sub.OffsetX, top.MatrixYx, scale)
            + FixedMath.MulDiv(sub.OffsetY, top.MatrixYy, scale));
        sub.OffsetX = x;
        sub.OffsetY = y;
    }
}
