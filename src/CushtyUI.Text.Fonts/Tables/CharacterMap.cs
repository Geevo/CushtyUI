namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// One cmap subtable of formats 0, 4, 6, 10, 12, 13 or 14: the glyph a character code maps to, and the next code
/// mapped after one. This one is laid out as FreeType's ttcmap.c (FreeType License) is, line for line where the
/// format leaves a choice of how, so that a subtable FreeType repairs or refuses is repaired or refused here the
/// same way and a walk of its codes meets the same ones: a format 4 subtable whose length is wrong is read to the
/// cmap's end, one whose segments overlap is searched as FreeType searches it, and a group that maps past the last
/// glyph is skipped. Positions are offsets in the whole file; a read past the file gives 0.
/// </summary>
internal sealed class CharacterMap
{
    // What a format 4 subtable's validation found, which picks how it is searched.
    private const int Unsorted = 1;
    private const int Overlapping = 2;

    private readonly long _table;
    private readonly long _limit;
    private readonly int _flags;

    // A format 4 walk's place: the code and glyph last found and the segment they are in.
    private uint _segmentCount;
    private uint _currentCode4 = 0xFFFFFFFF;
    private uint _currentGlyph4;
    private uint _currentRange;
    private uint _currentStart;
    private uint _currentEnd;
    private int _currentDelta;
    private long _currentValues;

    // A format 12 or 13 walk's place.
    private bool _valid;
    private ulong _currentCode;
    private uint _currentGlyph;
    private ulong _currentGroup;
    private ulong _groupCount;

    private CharacterMap(ushort platform, ushort encoding, int format, long table, long limit, int flags)
    {
        Platform = platform;
        Encoding = encoding;
        Format = format;
        _table = table;
        _limit = limit;
        _flags = flags;
        Kind = KindOf(platform, encoding);
    }

    public ushort Platform { get; }

    public ushort Encoding { get; }

    public int Format { get; }

    public FontEncoding Kind { get; }

    /// <summary>The glyph count codes are checked against, the face's once its loca is read.</summary>
    public int GlyphCount { get; set; }

    /// <summary>
    /// The subtables of a cmap table that FreeType's tt_face_build_cmaps keeps, in the table's order; formats 2
    /// and 8, which FreeType reads and this doesn't, are left out.
    /// </summary>
    public static CharacterMap[] ReadAll(ReadOnlySpan<byte> file, SfntDirectory directory, int glyphCount)
    {
        if (!directory.TryFind(SfntTag.CharacterMap, out SfntTable cmap) || cmap.Length < 4)
        {
            return [];
        }

        long table = cmap.Offset;
        long limit = table + cmap.Length;
        uint count = SfntRead.UInt16(file, table + 2);
        long entry = table + 4;
        var maps = new List<CharacterMap>();
        for (; count > 0 && entry + 8 <= limit; count--, entry += 8)
        {
            ushort platform = SfntRead.UInt16(file, entry);
            ushort encoding = SfntRead.UInt16(file, entry + 2);
            uint offset = SfntRead.UInt32(file, entry + 4);
            if (offset == 0 || offset > cmap.Length - 2)
            {
                continue;
            }

            long subtable = table + offset;
            int format = SfntRead.UInt16(file, subtable);
            int flags = format switch
            {
                0 => ValidateFormat0(file, subtable, limit),
                4 => ValidateFormat4(file, subtable, limit),
                6 => ValidateFormat6(file, subtable, limit),
                10 => ValidateFormat10(file, subtable, limit),
                12 => ValidateGroups(file, subtable, limit),
                13 => ValidateGroups(file, subtable, limit),
                14 => ValidateFormat14(file, subtable, limit),
                _ => -1,
            };
            if (flags < 0)
            {
                continue;
            }

            var map = new CharacterMap(platform, encoding, format, subtable, limit, flags) { GlyphCount = glyphCount };
            map.Initialize(file);
            maps.Add(map);
        }

        return [.. maps];
    }

    /// <summary>
    /// The subtable FreeType selects for a face (find_unicode_charmap): the last Unicode one that holds codes past
    /// the BMP, else the last Unicode one, else none.
    /// </summary>
    public static int FindUnicode(CharacterMap[] maps)
    {
        for (int i = maps.Length - 1; i >= 0; i--)
        {
            CharacterMap map = maps[i];
            if (map.Kind != FontEncoding.Unicode)
            {
                continue;
            }

            bool wide = (map.Platform == 3 && map.Encoding == 10)
                || (map.Platform == 0 && map.Encoding == 4)
                || (map.Platform == 0 && map.Encoding == 6 && map.Format == 13);
            if (wide)
            {
                return i;
            }
        }

        for (int i = maps.Length - 1; i >= 0; i--)
        {
            if (maps[i].Kind == FontEncoding.Unicode)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The glyph this subtable maps a code to, not yet checked against the glyph count.</summary>
    public uint Index(ReadOnlySpan<byte> file, uint code)
    {
        switch (Format)
        {
            case 0:
                return code < 256 ? SfntRead.Byte(file, _table + 6 + code) : 0u;
            case 4:
                if (code >= 0x10000)
                {
                    return 0;
                }

                return (_flags & Unsorted) != 0
                    ? Format4Linear(file, ref code, false)
                    : Format4Binary(file, ref code, false);
            case 6:
                {
                    uint start = SfntRead.UInt16(file, _table + 6);
                    uint count = SfntRead.UInt16(file, _table + 8);
                    uint index = unchecked(code - start);
                    return index < count ? SfntRead.UInt16(file, _table + 10 + (2L * index)) : 0u;
                }

            case 10:
                {
                    uint start = SfntRead.UInt32(file, _table + 12);
                    uint count = SfntRead.UInt32(file, _table + 16);
                    if (code < start)
                    {
                        return 0;
                    }

                    uint index = code - start;
                    return index < count ? SfntRead.UInt16(file, _table + 20 + (2L * index)) : 0u;
                }

            case 12:
                return Format12Binary(file, ref code, false);
            case 13:
                return Format13Binary(file, ref code, false);
            default:
                return 0;
        }
    }

    /// <summary>
    /// The glyph of the next code after <paramref name="code"/> this subtable maps, the code left in it, or 0
    /// (FreeType's char_next). Not checked against the glyph count, which the face's walk does.
    /// </summary>
    public uint Next(ReadOnlySpan<byte> file, ref uint code)
    {
        switch (Format)
        {
            case 0:
                return Format0Next(file, ref code);
            case 4:
                return Format4Next(file, ref code);
            case 6:
                return Format6Next(file, ref code);
            case 10:
                return Format10Next(file, ref code);
            case 12 or 13:
                {
                    if (code >= 0xFFFFFFFF)
                    {
                        return 0;
                    }

                    if (_valid && _currentCode == code)
                    {
                        if (Format == 12)
                        {
                            Format12Step(file);
                        }
                        else
                        {
                            Format13Step(file);
                        }

                        if (!_valid)
                        {
                            return 0;
                        }

                        code = (uint)_currentCode;
                        return _currentGlyph;
                    }

                    return Format == 12 ? Format12Binary(file, ref code, true) : Format13Binary(file, ref code, true);
                }

            default:
                code = 0;
                return 0;
        }
    }

    /// <summary>
    /// The glyph a format 14 subtable gives a code with a variation selector after it, the default ones through
    /// <paramref name="unicode"/>, FreeType's tt_cmap14_char_var_index.
    /// </summary>
    public uint VariantIndex(ReadOnlySpan<byte> file, CharacterMap unicode, uint code, uint selector)
    {
        uint selectorCount = SfntRead.UInt32(file, _table + 6);
        uint low = 0;
        uint high = selectorCount;
        long found = -1;
        while (low < high)
        {
            uint middle = (low + high) >> 1;
            long at = _table + 10 + (11L * middle);
            uint value = SfntRead.UInt24(file, at);
            if (selector < value)
            {
                high = middle;
            }
            else if (selector > value)
            {
                low = middle + 1;
            }
            else
            {
                found = at + 3;
                break;
            }
        }

        if (found < 0)
        {
            return 0;
        }

        uint defaults = SfntRead.UInt32(file, found);
        uint others = SfntRead.UInt32(file, found + 4);
        if (defaults != 0 && InDefaultRanges(file, _table + defaults, code))
        {
            return unicode.Index(file, code);
        }

        return others != 0 ? NonDefaultGlyph(file, _table + others, code) : 0u;
    }

    private static FontEncoding KindOf(ushort platform, ushort encoding)
    {
        return (platform, encoding) switch
        {
            (0, _) or (2, _) => FontEncoding.Unicode,
            (1, 0) => FontEncoding.AppleRoman,
            (3, 0) => FontEncoding.MicrosoftSymbol,
            (3, 1) or (3, 10) => FontEncoding.Unicode,
            (3, 2) => FontEncoding.ShiftJis,
            (3, 3) => FontEncoding.Prc,
            (3, 4) => FontEncoding.Big5,
            (3, 5) => FontEncoding.Wansung,
            (3, 6) => FontEncoding.Johab,
            _ => FontEncoding.None,
        };
    }

    private void Initialize(ReadOnlySpan<byte> file)
    {
        if (Format == 4)
        {
            _segmentCount = (uint)SfntRead.UInt16(file, _table + 6) >> 1;
        }
        else if (Format is 12 or 13)
        {
            _groupCount = SfntRead.UInt32(file, _table + 12);
        }
    }

    // ---- Validation, at FreeType's default level: -1 for a subtable FreeType drops, else its flags. ----

    private static int ValidateFormat0(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 4 > limit)
        {
            return -1;
        }

        uint length = SfntRead.UInt16(file, table + 2);
        return table + length > limit || length < 262 ? -1 : 0;
    }

    private static int ValidateFormat4(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 4 > limit)
        {
            return -1;
        }

        // A length past the cmap's end, or short of it, is taken to be the rest of the cmap, as FreeType takes it.
        long length = limit - table;
        if (length < 16)
        {
            return -1;
        }

        uint segments = (uint)SfntRead.UInt16(file, table + 6) / 2;
        if (length < 16 + (segments * 8L))
        {
            return -1;
        }

        long ends = table + 14;
        long starts = table + 16 + (segments * 2L);
        long deltas = starts + (segments * 2L);
        long offsets = deltas + (segments * 2L);
        long glyphIds = offsets + (segments * 2L);
        int flags = 0;
        uint lastStart = 0;
        uint lastEnd = 0;
        for (uint i = 0; i < segments; i++)
        {
            uint start = SfntRead.UInt16(file, starts + (2L * i));
            uint end = SfntRead.UInt16(file, ends + (2L * i));
            long offsetAt = offsets + (2L * i);
            uint offset = SfntRead.UInt16(file, offsetAt);
            if (start > end)
            {
                return -1;
            }

            if (start <= lastEnd && i > 0)
            {
                flags |= lastStart > start || lastEnd > end ? Unsorted : Overlapping;
            }

            bool lastSegmentOfFfff = i == segments - 1 && start == 0xFFFF && end == 0xFFFF;
            if (offset != 0 && offset != 0xFFFF)
            {
                long values = offsetAt + offset;
                if (!lastSegmentOfFfff && (values < glyphIds || values + ((end - start + 1) * 2L) > limit))
                {
                    return -1;
                }
            }
            else if (offset == 0xFFFF && !lastSegmentOfFfff)
            {
                return -1;
            }

            lastStart = start;
            lastEnd = end;
        }

        return flags;
    }

    private static int ValidateFormat6(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 10 > limit)
        {
            return -1;
        }

        uint length = SfntRead.UInt16(file, table + 2);
        uint count = SfntRead.UInt16(file, table + 8);
        return table + length > limit || length < 10 + (count * 2) ? -1 : 0;
    }

    private static int ValidateFormat10(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 20 > limit)
        {
            return -1;
        }

        ulong length = SfntRead.UInt32(file, table + 4);
        ulong count = SfntRead.UInt32(file, table + 16);
        bool tooShort = length > (ulong)(limit - table) || length < 20 || (length - 20) / 2 < count;
        return tooShort ? -1 : 0;
    }

    // Formats 12 and 13: groups of codes in increasing order.
    private static int ValidateGroups(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 16 > limit)
        {
            return -1;
        }

        ulong length = SfntRead.UInt32(file, table + 4);
        ulong groups = SfntRead.UInt32(file, table + 12);
        if (length > (ulong)(limit - table) || length < 16 || (length - 16) / 12 < groups)
        {
            return -1;
        }

        uint last = 0;
        long at = table + 16;
        for (ulong i = 0; i < groups; i++, at += 12)
        {
            uint start = SfntRead.UInt32(file, at);
            uint end = SfntRead.UInt32(file, at + 4);
            if (start > end || (i > 0 && start <= last))
            {
                return -1;
            }

            last = end;
        }

        return 0;
    }

    private static int ValidateFormat14(ReadOnlySpan<byte> file, long table, long limit)
    {
        if (table + 10 > limit)
        {
            return -1;
        }

        ulong length = SfntRead.UInt32(file, table + 2);
        ulong selectors = SfntRead.UInt32(file, table + 6);
        if (length > (ulong)(limit - table) || length < 10 || (length - 10) / 11 < selectors)
        {
            return -1;
        }

        ulong lastSelector = 1;
        long at = table + 10;
        for (ulong i = 0; i < selectors; i++, at += 11)
        {
            ulong selector = SfntRead.UInt24(file, at);
            ulong defaults = SfntRead.UInt32(file, at + 3);
            ulong others = SfntRead.UInt32(file, at + 7);
            if (defaults >= length || others >= length || selector < lastSelector)
            {
                return -1;
            }

            lastSelector = selector + 1;
            if (defaults != 0 && !ValidDefaultRanges(file, table + (long)defaults, limit))
            {
                return -1;
            }

            if (others != 0 && !ValidNonDefaultMappings(file, table + (long)others, limit))
            {
                return -1;
            }
        }

        return 0;
    }

    private static bool ValidDefaultRanges(ReadOnlySpan<byte> file, long at, long limit)
    {
        if (at + 4 > limit)
        {
            return false;
        }

        ulong ranges = SfntRead.UInt32(file, at);
        at += 4;
        if (ranges > (ulong)(limit - at) / 4)
        {
            return false;
        }

        ulong lastBase = 0;
        for (ulong i = 0; i < ranges; i++, at += 4)
        {
            ulong first = SfntRead.UInt24(file, at);
            ulong count = SfntRead.Byte(file, at + 3);
            if (first + count >= 0x110000 || first < lastBase)
            {
                return false;
            }

            lastBase = first + count + 1;
        }

        return true;
    }

    private static bool ValidNonDefaultMappings(ReadOnlySpan<byte> file, long at, long limit)
    {
        if (at + 4 > limit)
        {
            return false;
        }

        ulong mappings = SfntRead.UInt32(file, at);
        at += 4;
        if (mappings > (ulong)(limit - at) / 5)
        {
            return false;
        }

        ulong lastCode = 0;
        for (ulong i = 0; i < mappings; i++, at += 5)
        {
            ulong code = SfntRead.UInt24(file, at);
            if (code >= 0x110000 || code < lastCode)
            {
                return false;
            }

            lastCode = code + 1;
        }

        return true;
    }

    // ---- Format 0 ----

    private uint Format0Next(ReadOnlySpan<byte> file, ref uint code)
    {
        uint next = code;
        uint result = 0;
        uint glyph = 0;
        while (unchecked(++next) < 256)
        {
            glyph = SfntRead.Byte(file, _table + 6 + next);
            if (glyph != 0)
            {
                result = next;
                break;
            }
        }

        code = result;
        return glyph;
    }

    // ---- Format 4 ----

    private int Format4SetRange(ReadOnlySpan<byte> file, uint range)
    {
        uint ranges = _segmentCount;
        while (range < ranges)
        {
            long at = _table + 14 + (range * 2L);
            _currentEnd = SfntRead.UInt16(file, at);
            at += 2 + (ranges * 2L);
            _currentStart = SfntRead.UInt16(file, at);
            at += ranges * 2L;
            _currentDelta = SfntRead.Int16(file, at);
            at += ranges * 2L;
            uint offset = SfntRead.UInt16(file, at);

            // Some fonts have a last segment that is wrong.
            if (range >= ranges - 1 && _currentStart == 0xFFFF && _currentEnd == 0xFFFF
                && offset != 0 && at + offset + 2 > _limit)
            {
                _currentDelta = 1;
                offset = 0;
            }

            if (offset != 0xFFFF)
            {
                _currentValues = offset != 0 ? at + offset : -1;
                _currentRange = range;
                return 0;
            }

            // An empty segment is skipped.
            range++;
        }

        return -1;
    }

    private void Format4Step(ReadOnlySpan<byte> file)
    {
        uint code = unchecked(_currentCode4 + 1);
        if (code < _currentStart)
        {
            code = _currentStart;
        }

        while (true)
        {
            long values = _currentValues;
            uint end = _currentEnd;
            int delta = _currentDelta;
            if (code <= end)
            {
                if (values >= 0)
                {
                    long at = values + (2L * (code - _currentStart));

                    // Past the cmap's end, the whole segment is invalid.
                    if (at <= _limit)
                    {
                        do
                        {
                            uint glyph = SfntRead.UInt16(file, at);
                            at += 2;
                            if (glyph != 0)
                            {
                                glyph = (uint)(((int)glyph + delta) & 0xFFFF);
                                if (glyph != 0)
                                {
                                    _currentCode4 = code;
                                    _currentGlyph4 = glyph;
                                    return;
                                }
                            }
                        }
                        while (++code <= end);
                    }
                }
                else
                {
                    do
                    {
                        uint glyph = (uint)(((int)code + delta) & 0xFFFF);
                        if (glyph >= (uint)GlyphCount)
                        {
                            // An invalid glyph: where the delta overflows the code can be moved on, else the whole
                            // segment is invalid.
                            glyph = 0;
                            if ((int)code + delta < 0 && (int)end + delta >= 0)
                            {
                                code = unchecked((uint)-delta);
                            }
                            else if ((int)code + delta < 0x10000 && (int)end + delta >= 0x10000)
                            {
                                code = unchecked((uint)(0x10000 - delta));
                            }
                            else
                            {
                                break;
                            }
                        }

                        if (glyph != 0)
                        {
                            _currentCode4 = code;
                            _currentGlyph4 = glyph;
                            return;
                        }
                    }
                    while (++code <= end);
                }
            }

            if (Format4SetRange(file, _currentRange + 1) < 0)
            {
                break;
            }

            if (code < _currentStart)
            {
                code = _currentStart;
            }
        }

        _currentCode4 = 0xFFFFFFFF;
        _currentGlyph4 = 0;
    }

    private uint Format4Linear(ReadOnlySpan<byte> file, ref uint codeRef, bool next)
    {
        uint segments = (uint)SfntRead.UInt16(file, _table + 6) >> 1;
        if (segments == 0)
        {
            return 0;
        }

        long doubled = segments << 1;
        uint code = unchecked(codeRef + (next ? 1u : 0u));
        uint glyph = 0;
        long endAt = _table + 14;
        long startAt = _table + 16 + doubled;
        for (uint i = 0; i < segments; i++, endAt += 2, startAt += 2)
        {
            uint end = SfntRead.UInt16(file, endAt);
            uint start = SfntRead.UInt16(file, startAt);
            if (code < start)
            {
                if (next)
                {
                    code = start;
                }
                else
                {
                    break;
                }
            }

            bool again = true;
            bool stop = false;
            while (again)
            {
                again = false;
                if (code > end)
                {
                    break;
                }

                long at = startAt + doubled;
                int delta = SfntRead.Int16(file, at);
                at += doubled;
                uint offset = SfntRead.UInt16(file, at);
                if (i >= segments - 1 && start == 0xFFFF && end == 0xFFFF && offset != 0 && at + offset + 2 > _limit)
                {
                    delta = 1;
                    offset = 0;
                }

                if (offset == 0xFFFF)
                {
                    break;
                }

                if (offset != 0)
                {
                    at += offset + ((long)unchecked(code - start) * 2);

                    // Past the cmap's end, the whole segment is invalid.
                    if (next && at > _limit)
                    {
                        break;
                    }

                    glyph = SfntRead.UInt16(file, at);
                    if (glyph != 0)
                    {
                        glyph = (uint)(((int)glyph + delta) & 0xFFFF);
                        if (glyph >= (uint)GlyphCount)
                        {
                            glyph = 0;
                        }
                    }
                }
                else
                {
                    glyph = (uint)(((int)code + delta) & 0xFFFF);
                    if (next && glyph >= (uint)GlyphCount)
                    {
                        glyph = 0;
                        if ((int)code + delta < 0 && (int)end + delta >= 0)
                        {
                            code = unchecked((uint)-delta);
                        }
                        else if ((int)code + delta < 0x10000 && (int)end + delta >= 0x10000)
                        {
                            code = unchecked((uint)(0x10000 - delta));
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                if (next && glyph == 0)
                {
                    if (code >= 0xFFFF)
                    {
                        stop = true;
                        break;
                    }

                    code++;
                    again = true;
                    continue;
                }

                stop = true;
            }

            if (stop)
            {
                break;
            }
        }

        if (next)
        {
            codeRef = code;
        }

        return glyph;
    }

    private uint Format4Binary(ReadOnlySpan<byte> file, ref uint codeRef, bool next)
    {
        uint segments = (uint)SfntRead.UInt16(file, _table + 6) >> 1;
        if (segments == 0)
        {
            return 0;
        }

        long doubled = segments << 1;
        uint code = unchecked(codeRef + (next ? 1u : 0u));
        uint glyph = 0;
        uint low = 0;
        uint high = segments;
        uint middle;
        uint start;
        uint end;
        int delta;
        uint offset;
        long at;
        do
        {
            middle = (low + high) >> 1;
            at = _table + 14 + (middle * 2L);
            end = SfntRead.UInt16(file, at);
            at += 2 + doubled;
            start = SfntRead.UInt16(file, at);
            if (code < start)
            {
                high = middle;
            }
            else if (code > end)
            {
                low = middle + 1;
            }
            else
            {
                at += doubled;
                delta = SfntRead.Int16(file, at);
                at += doubled;
                offset = SfntRead.UInt16(file, at);

                // Some fonts have a last segment that is wrong.
                if (middle >= segments - 1 && start == 0xFFFF && end == 0xFFFF && offset != 0
                    && at + offset + 2 > _limit)
                {
                    delta = 1;
                    offset = 0;
                }

                // Of overlapping segments, the first that holds the code.
                if ((_flags & Overlapping) != 0)
                {
                    high = middle;
                    if (offset == 0xFFFF)
                    {
                        middle = high + 1;
                    }

                    uint segment;
                    for (segment = high; segment > 0; segment--)
                    {
                        long previousAt = at;
                        at = _table + 14 + ((segment - 1) * 2L);
                        uint previousEnd = SfntRead.UInt16(file, at);
                        if (code > previousEnd)
                        {
                            at = previousAt;
                            break;
                        }

                        end = previousEnd;
                        at += 2 + doubled;
                        start = SfntRead.UInt16(file, at);
                        at += doubled;
                        delta = SfntRead.Int16(file, at);
                        at += doubled;
                        offset = SfntRead.UInt16(file, at);
                        if (offset != 0xFFFF)
                        {
                            middle = segment - 1;
                        }
                    }

                    if (middle == high + 1)
                    {
                        if (segment != high)
                        {
                            ReadSegment(file, high, doubled, out end, out start, out delta, out offset, out at);
                        }

                        middle = high;
                        for (segment = high + 1; segment < segments; segment++)
                        {
                            at = _table + 14 + (segment * 2L);
                            uint nextEnd = SfntRead.UInt16(file, at);
                            at += 2 + doubled;
                            uint nextStart = SfntRead.UInt16(file, at);
                            if (code < nextStart)
                            {
                                break;
                            }

                            end = nextEnd;
                            start = nextStart;
                            at += doubled;
                            delta = SfntRead.Int16(file, at);
                            at += doubled;
                            offset = SfntRead.UInt16(file, at);
                            if (offset != 0xFFFF)
                            {
                                middle = segment;
                            }
                        }

                        segment--;
                        if (middle == high)
                        {
                            middle = segment;
                            break;
                        }
                    }

                    if (middle != segment)
                    {
                        ReadSegment(file, middle, doubled, out end, out start, out delta, out offset, out at);
                    }
                }
                else if (offset == 0xFFFF)
                {
                    break;
                }

                if (offset != 0)
                {
                    at += offset + ((long)unchecked(code - start) * 2);

                    // Past the cmap's end, the whole segment is invalid.
                    if (next && at > _limit)
                    {
                        break;
                    }

                    glyph = SfntRead.UInt16(file, at);
                    if (glyph != 0)
                    {
                        glyph = (uint)(((int)glyph + delta) & 0xFFFF);
                        if (glyph >= (uint)GlyphCount)
                        {
                            glyph = 0;
                        }
                    }
                }
                else
                {
                    glyph = (uint)(((int)code + delta) & 0xFFFF);
                    if (next && glyph >= (uint)GlyphCount)
                    {
                        glyph = 0;
                        if ((int)code + delta < 0 && (int)end + delta >= 0)
                        {
                            code = unchecked((uint)-delta);
                        }
                        else if ((int)code + delta < 0x10000 && (int)end + delta >= 0x10000)
                        {
                            code = unchecked((uint)(0x10000 - delta));
                        }
                    }
                }

                break;
            }
        }
        while (low < high);

        if (next)
        {
            // A code in no segment has the nearest segment in middle.
            if (code > end && ++middle == segments)
            {
                return 0;
            }

            if (Format4SetRange(file, middle) != 0)
            {
                if (glyph != 0)
                {
                    codeRef = code;
                }
            }
            else
            {
                _currentCode4 = code;
                if (glyph != 0)
                {
                    _currentGlyph4 = glyph;
                }
                else
                {
                    Format4Step(file);
                    glyph = _currentGlyph4;
                }

                if (glyph != 0)
                {
                    codeRef = _currentCode4;
                }
            }
        }

        return glyph;
    }

    private void ReadSegment(
        ReadOnlySpan<byte> file,
        uint segment,
        long doubled,
        out uint end,
        out uint start,
        out int delta,
        out uint offset,
        out long at)
    {
        at = _table + 14 + (segment * 2L);
        end = SfntRead.UInt16(file, at);
        at += 2 + doubled;
        start = SfntRead.UInt16(file, at);
        at += doubled;
        delta = SfntRead.Int16(file, at);
        at += doubled;
        offset = SfntRead.UInt16(file, at);
    }

    private uint Format4Next(ReadOnlySpan<byte> file, ref uint code)
    {
        if (code >= 0xFFFF)
        {
            return 0;
        }

        if ((_flags & Unsorted) != 0)
        {
            return Format4Linear(file, ref code, true);
        }

        // Straight on from the last code found, with no search.
        if (code == _currentCode4)
        {
            Format4Step(file);
            uint glyph = _currentGlyph4;
            if (glyph != 0)
            {
                code = _currentCode4;
            }

            return glyph;
        }

        return Format4Binary(file, ref code, true);
    }

    // ---- Formats 6 and 10 ----

    private uint Format6Next(ReadOnlySpan<byte> file, ref uint codeRef)
    {
        uint result = 0;
        uint code = unchecked(codeRef + 1);
        uint glyph = 0;
        uint start = SfntRead.UInt16(file, _table + 6);
        uint count = SfntRead.UInt16(file, _table + 8);
        if (code >= 0x10000)
        {
            return 0;
        }

        if (code < start)
        {
            code = start;
        }

        uint index = code - start;
        long at = _table + 10 + (2L * index);
        for (; index < count; index++, at += 2)
        {
            glyph = SfntRead.UInt16(file, at);
            if (glyph != 0)
            {
                result = code;
                break;
            }

            if (code >= 0xFFFF)
            {
                return 0;
            }

            code++;
        }

        codeRef = result;
        return glyph;
    }

    private uint Format10Next(ReadOnlySpan<byte> file, ref uint codeRef)
    {
        uint glyph = 0;
        uint start = SfntRead.UInt32(file, _table + 12);
        uint count = SfntRead.UInt32(file, _table + 16);
        if (codeRef >= 0xFFFFFFFF)
        {
            return 0;
        }

        uint code = codeRef + 1;
        if (code < start)
        {
            code = start;
        }

        uint index = code - start;
        long at = _table + 20 + (2L * index);
        for (; index < count; index++, at += 2)
        {
            glyph = SfntRead.UInt16(file, at);
            if (glyph != 0)
            {
                break;
            }

            if (code >= 0xFFFFFFFF)
            {
                return 0;
            }

            code++;
        }

        codeRef = code;
        return glyph;
    }

    // ---- Formats 12 and 13 ----

    private void Format12Step(ReadOnlySpan<byte> file)
    {
        ulong code = _currentCode + 1;
        for (ulong i = _currentGroup; i < _groupCount; i++)
        {
            long at = _table + 16 + (12L * (long)i);
            ulong start = SfntRead.UInt32(file, at);
            ulong end = SfntRead.UInt32(file, at + 4);
            ulong startId = SfntRead.UInt32(file, at + 8);
            if (code < start)
            {
                code = start;
            }

            while (code <= end)
            {
                // A group that maps past glyph 0xFFFFFFFF is ignored.
                if (startId > 0xFFFFFFFFUL - (code - start))
                {
                    break;
                }

                uint glyph = (uint)(startId + (code - start));

                // A group whose first code maps to .notdef starts on its next.
                if (glyph == 0)
                {
                    if (code >= 0xFFFFFFFFUL)
                    {
                        _valid = false;
                        return;
                    }

                    code++;
                    continue;
                }

                // A glyph past the last makes the rest of the group invalid too.
                if (glyph >= (uint)GlyphCount)
                {
                    break;
                }

                _currentCode = code;
                _currentGlyph = glyph;
                _currentGroup = i;
                return;
            }
        }

        _valid = false;
    }

    private uint Format12Binary(ReadOnlySpan<byte> file, ref uint codeRef, bool next)
    {
        uint glyph = 0;
        uint groups = SfntRead.UInt32(file, _table + 12);
        uint code = unchecked(codeRef + (next ? 1u : 0u));
        if (groups == 0)
        {
            return 0;
        }

        uint low = 0;
        uint high = groups;
        uint middle;
        uint end;
        do
        {
            middle = (low + high) >> 1;
            long at = _table + 16 + (12L * middle);
            uint start = SfntRead.UInt32(file, at);
            end = SfntRead.UInt32(file, at + 4);
            if (code < start)
            {
                high = middle;
            }
            else if (code > end)
            {
                low = middle + 1;
            }
            else
            {
                ulong startId = SfntRead.UInt32(file, at + 8);
                glyph = startId > 0xFFFFFFFFUL - (code - start) ? 0u : (uint)(startId + (code - start));
                break;
            }
        }
        while (low < high);

        if (next)
        {
            if (code > end && ++middle == groups)
            {
                return 0;
            }

            _valid = true;
            _currentCode = code;
            _currentGroup = middle;
            if (glyph >= (uint)GlyphCount)
            {
                glyph = 0;
            }

            if (glyph == 0)
            {
                Format12Step(file);
                if (_valid)
                {
                    glyph = _currentGlyph;
                }
            }
            else
            {
                _currentGlyph = glyph;
            }

            codeRef = (uint)_currentCode;
        }

        return glyph;
    }

    private void Format13Step(ReadOnlySpan<byte> file)
    {
        ulong code = _currentCode + 1;
        for (ulong i = _currentGroup; i < _groupCount; i++)
        {
            long at = _table + 16 + (12L * (long)i);
            ulong start = SfntRead.UInt32(file, at);
            ulong end = SfntRead.UInt32(file, at + 4);
            uint glyph = SfntRead.UInt32(file, at + 8);
            if (code < start)
            {
                code = start;
            }

            if (code <= end && glyph != 0 && glyph < (uint)GlyphCount)
            {
                _currentCode = code;
                _currentGlyph = glyph;
                _currentGroup = i;
                return;
            }
        }

        _valid = false;
    }

    private uint Format13Binary(ReadOnlySpan<byte> file, ref uint codeRef, bool next)
    {
        uint glyph = 0;
        uint groups = SfntRead.UInt32(file, _table + 12);
        uint code = unchecked(codeRef + (next ? 1u : 0u));
        if (groups == 0)
        {
            return 0;
        }

        uint low = 0;
        uint high = groups;
        uint middle;
        uint end;
        do
        {
            middle = (low + high) >> 1;
            long at = _table + 16 + (12L * middle);
            uint start = SfntRead.UInt32(file, at);
            end = SfntRead.UInt32(file, at + 4);
            if (code < start)
            {
                high = middle;
            }
            else if (code > end)
            {
                low = middle + 1;
            }
            else
            {
                glyph = SfntRead.UInt32(file, at + 8);
                break;
            }
        }
        while (low < high);

        if (next)
        {
            if (code > end && ++middle == groups)
            {
                return 0;
            }

            _valid = true;
            _currentCode = code;
            _currentGroup = middle;
            if (glyph >= (uint)GlyphCount)
            {
                glyph = 0;
            }

            if (glyph == 0)
            {
                Format13Step(file);
                if (_valid)
                {
                    glyph = _currentGlyph;
                }
            }
            else
            {
                _currentGlyph = glyph;
            }

            codeRef = (uint)_currentCode;
        }

        return glyph;
    }

    // ---- Format 14 ----

    private static bool InDefaultRanges(ReadOnlySpan<byte> file, long at, uint code)
    {
        uint ranges = SfntRead.UInt32(file, at);
        uint low = 0;
        uint high = ranges;
        at += 4;
        while (low < high)
        {
            uint middle = (low + high) >> 1;
            long range = at + (4L * middle);
            ulong start = SfntRead.UInt24(file, range);
            uint count = SfntRead.Byte(file, range + 3);
            if (code < start)
            {
                high = middle;
            }
            else if (code > start + count)
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    private static uint NonDefaultGlyph(ReadOnlySpan<byte> file, long at, uint code)
    {
        uint mappings = SfntRead.UInt32(file, at);
        uint low = 0;
        uint high = mappings;
        at += 4;
        while (low < high)
        {
            uint middle = (low + high) >> 1;
            long mapping = at + (5L * middle);
            uint value = SfntRead.UInt24(file, mapping);
            if (code < value)
            {
                high = middle;
            }
            else if (code > value)
            {
                low = middle + 1;
            }
            else
            {
                return SfntRead.UInt16(file, mapping + 3);
            }
        }

        return 0;
    }
}
