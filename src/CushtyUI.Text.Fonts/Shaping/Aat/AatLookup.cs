namespace CushtyUI.Text.Fonts;

/// <summary>
/// AAT's lookup tables, Lookup&lt;T&gt; (Follows HarfBuzz 14.1.0's src/hb-aat-layout-common.hh and
/// src/hb-open-type.hh, Old MIT License): a value for each glyph, in an array (formats 0 and 8), in segments
/// (2 and 4), in single entries (6) or packed into bytes (10). Read in place from the table, searched as HarfBuzz
/// searches them so that a table not sorted gives what HarfBuzz gives.
/// </summary>
internal static class AatLookup
{
    /// <summary>The deleted glyph, DELETED_GLYPH, which no lookup's glyph list counts.</summary>
    public const uint DeletedGlyph = 0xFFFF;

    /// <summary>
    /// The position of a glyph's value, get_value: -1 where the lookup has none for it, and for format 10, whose
    /// values are not records, always.
    /// </summary>
    public static int ValuePosition(ReadOnlySpan<byte> table, int lookup, uint glyph, int glyphCount, int valueSize)
    {
        switch (OpenType.U16(table, lookup))
        {
            case 0:
                return glyph < (uint)glyphCount ? lookup + 2 + (int)glyph * valueSize : -1;

            case 2:
                {
                    int unit = SearchUnits(table, lookup, glyph, segments: true);
                    return unit < 0 ? -1 : unit + 4;
                }

            case 4:
                {
                    int unit = SearchUnits(table, lookup, glyph, segments: true);
                    if (unit < 0)
                    {
                        return -1;
                    }

                    uint first = OpenType.U16(table, unit + 2);
                    uint last = OpenType.U16(table, unit);
                    if (first > glyph || glyph > last)
                    {
                        return -1;
                    }

                    return lookup + OpenType.U16(table, unit + 4) + (int)(glyph - first) * valueSize;
                }

            case 6:
                {
                    int unit = SearchUnits(table, lookup, glyph, segments: false);
                    return unit < 0 ? -1 : unit + 2;
                }

            case 8:
                {
                    uint first = OpenType.U16(table, lookup + 2);
                    uint count = OpenType.U16(table, lookup + 4);
                    return first <= glyph && glyph - first < count
                        ? lookup + 6 + (int)(glyph - first) * valueSize
                        : -1;
                }

            default:
                return -1;
        }
    }

    /// <summary>A glyph's value, false where the lookup has none, get_value read as a number.</summary>
    public static bool TryGetValue(ReadOnlySpan<byte> table, int lookup, uint glyph, int glyphCount, int valueSize,
        out uint value)
    {
        int position = ValuePosition(table, lookup, glyph, glyphCount, valueSize);
        if (position < 0)
        {
            value = 0;
            return false;
        }

        value = valueSize == 4 ? OpenType.U32(table, position) : OpenType.U16(table, position);
        return true;
    }

    /// <summary>A glyph's value or 0, get_value_or_null, which format 10 answers too.</summary>
    public static uint ValueOrZero(ReadOnlySpan<byte> table, int lookup, uint glyph, int glyphCount, int valueSize)
    {
        if (OpenType.U16(table, lookup) == 10)
        {
            int size = OpenType.U16(table, lookup + 2);
            uint first = OpenType.U16(table, lookup + 4);
            uint count = OpenType.U16(table, lookup + 6);
            if (!(first <= glyph && glyph - first < count))
            {
                return 0;
            }

            int at = lookup + 8 + (int)((glyph - first) * (uint)size);
            uint value = 0;
            for (int i = 0; i < size; i++)
            {
                value = (value << 8) | OpenType.U8(table, at + i);
            }

            return value;
        }

        return TryGetValue(table, lookup, glyph, glyphCount, valueSize, out uint found) ? found : 0;
    }

    // VarSizedBinSearchArrayOf::bsearch: the unit holding the glyph, -1 where none does.
    private static int SearchUnits(ReadOnlySpan<byte> table, int lookup, uint glyph, bool segments)
    {
        int units = lookup + 12;
        int unitSize = OpenType.U16(table, lookup + 2);
        int count = UnitCount(table, lookup, segments ? 2 : 1);
        int min = 0;
        int max = count - 1;
        while (min <= max)
        {
            int middle = (int)(((uint)min + (uint)max) / 2);
            int unit = units + middle * unitSize;
            int compared;
            if (segments)
            {
                uint last = OpenType.U16(table, unit);
                uint first = OpenType.U16(table, unit + 2);
                compared = glyph < first ? -1 : glyph <= last ? 0 : 1;
            }
            else
            {
                uint entry = OpenType.U16(table, unit);
                compared = glyph > entry ? 1 : glyph < entry ? -1 : 0;
            }

            if (compared < 0)
            {
                max = middle - 1;
            }
            else if (compared > 0)
            {
                min = middle + 1;
            }
            else
            {
                return unit;
            }
        }

        return -1;
    }

    // get_length: the units less a last one of 0xFFFF words that only ends the search.
    private static int UnitCount(ReadOnlySpan<byte> table, int lookup, int terminationWords)
    {
        int unitSize = OpenType.U16(table, lookup + 2);
        int count = OpenType.U16(table, lookup + 4);
        if (count == 0)
        {
            return 0;
        }

        int last = lookup + 12 + (count - 1) * unitSize;
        for (int i = 0; i < terminationWords; i++)
        {
            if (OpenType.U16(table, last + i * 2) != 0xFFFF)
            {
                return count;
            }
        }

        return count - 1;
    }

    /// <summary>Adds the glyphs the lookup has a value for, collect_glyphs.</summary>
    public static void CollectGlyphs(ReadOnlySpan<byte> table, int lookup, int glyphCount, AatGlyphSet glyphs)
    {
        switch (OpenType.U16(table, lookup))
        {
            case 0:
                glyphs.AddRange(0, (uint)glyphCount - 1);
                break;

            case 2:
            case 4:
                {
                    int unitSize = OpenType.U16(table, lookup + 2);
                    int count = UnitCount(table, lookup, 2);
                    for (int i = 0; i < count; i++)
                    {
                        int unit = lookup + 12 + i * unitSize;
                        uint first = OpenType.U16(table, unit + 2);
                        if (first != DeletedGlyph)
                        {
                            glyphs.AddRange(first, OpenType.U16(table, unit));
                        }
                    }

                    break;
                }

            case 6:
                {
                    int unitSize = OpenType.U16(table, lookup + 2);
                    int count = UnitCount(table, lookup, 1);
                    for (int i = 0; i < count; i++)
                    {
                        uint glyph = OpenType.U16(table, lookup + 12 + i * unitSize);
                        if (glyph != DeletedGlyph)
                        {
                            glyphs.Add(glyph);
                        }
                    }

                    break;
                }

            case 8:
            case 10:
                {
                    int header = OpenType.U16(table, lookup) == 8 ? lookup + 2 : lookup + 4;
                    uint first = OpenType.U16(table, header);
                    uint count = OpenType.U16(table, header + 2);
                    if (count != 0 && first != DeletedGlyph)
                    {
                        glyphs.AddRange(first, first + count - 1);
                    }

                    break;
                }

            default:
                break;
        }
    }

    /// <summary>
    /// Adds the glyphs whose 16-bit value a page of 512 bits holds, collect_glyphs_filtered with hb_bit_page_t,
    /// which reads a value past 511 at its low nine bits.
    /// </summary>
    public static void CollectGlyphsFiltered(ReadOnlySpan<byte> table, int lookup, int glyphCount,
        ReadOnlySpan<ulong> page, AatGlyphSet glyphs)
    {
        switch (OpenType.U16(table, lookup))
        {
            case 0:
                for (uint glyph = 0; glyph < (uint)glyphCount; glyph++)
                {
                    if (InPage(page, OpenType.U16(table, lookup + 2 + (int)glyph * 2)))
                    {
                        glyphs.Add(glyph);
                    }
                }

                break;

            case 2:
            case 6:
                {
                    bool segments = OpenType.U16(table, lookup) == 2;
                    int unitSize = OpenType.U16(table, lookup + 2);
                    int count = UnitCount(table, lookup, segments ? 2 : 1);
                    for (int i = 0; i < count; i++)
                    {
                        int unit = lookup + 12 + i * unitSize;
                        uint first = OpenType.U16(table, segments ? unit + 2 : unit);
                        uint last = OpenType.U16(table, unit);
                        uint value = OpenType.U16(table, segments ? unit + 4 : unit + 2);
                        if (first != DeletedGlyph && InPage(page, value))
                        {
                            glyphs.AddRange(first, last);
                        }
                    }

                    break;
                }

            case 4:
                {
                    int unitSize = OpenType.U16(table, lookup + 2);
                    int count = UnitCount(table, lookup, 2);
                    for (int i = 0; i < count; i++)
                    {
                        int unit = lookup + 12 + i * unitSize;
                        uint first = OpenType.U16(table, unit + 2);
                        uint last = OpenType.U16(table, unit);
                        if (first == DeletedGlyph)
                        {
                            continue;
                        }

                        int values = lookup + OpenType.U16(table, unit + 4);
                        for (uint glyph = first; glyph <= last; glyph++)
                        {
                            if (InPage(page, OpenType.U16(table, values + (int)(glyph - first) * 2)))
                            {
                                glyphs.Add(glyph);
                            }
                        }
                    }

                    break;
                }

            case 8:
                {
                    uint first = OpenType.U16(table, lookup + 2);
                    uint count = OpenType.U16(table, lookup + 4);
                    if (count == 0 || first == DeletedGlyph)
                    {
                        break;
                    }

                    for (uint i = 0; i < count; i++)
                    {
                        if (InPage(page, OpenType.U16(table, lookup + 6 + (int)i * 2)))
                        {
                            glyphs.Add(first + i);
                        }
                    }

                    break;
                }

            case 10:
                {
                    int size = OpenType.U16(table, lookup + 2);
                    uint first = OpenType.U16(table, lookup + 4);
                    uint count = OpenType.U16(table, lookup + 6);
                    if (count == 0 || first == DeletedGlyph)
                    {
                        break;
                    }

                    int at = lookup + 8;
                    for (uint i = 0; i < count; i++)
                    {
                        uint value = 0;
                        for (int j = 0; j < size; j++)
                        {
                            value = (value << 8) | OpenType.U8(table, at++);
                        }

                        if (InPage(page, value))
                        {
                            glyphs.Add(first + i);
                        }
                    }

                    break;
                }

            default:
                break;
        }
    }

    private static bool InPage(ReadOnlySpan<ulong> page, uint value)
    {
        uint bit = value & 511;
        return (page[(int)(bit >> 6)] & (1UL << (int)(bit & 63))) != 0;
    }

    /// <summary>
    /// Lookup::sanitize: the lookup's records in the part being checked. With <paramref name="withBase"/>, as
    /// sanitize (c, base) checks it, format 10 fails and each value is checked by <paramref name="check"/>.
    /// </summary>
    public static bool Sanitize<TCheck>(ref AatSanitizer sanitizer, long lookup, uint valueSize, bool withBase,
        ref TCheck check)
        where TCheck : struct, IAatValueCheck
    {
        if (!sanitizer.CheckStruct(lookup, 2))
        {
            return false;
        }

        switch (sanitizer.U16(lookup))
        {
            case 0:
                {
                    uint count = (uint)sanitizer.GlyphCount;
                    if (!sanitizer.CheckArray(lookup + 2, count, valueSize))
                    {
                        return false;
                    }

                    for (uint i = 0; withBase && i < count; i++)
                    {
                        if (!check.Check(ref sanitizer, lookup + 2 + i * valueSize))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 2:
            case 6:
                {
                    bool segments = sanitizer.U16(lookup) == 2;
                    uint recordSize = (segments ? 4u : 2u) + valueSize;
                    if (!SanitizeUnits(ref sanitizer, lookup, recordSize))
                    {
                        return false;
                    }

                    if (!withBase)
                    {
                        return true;
                    }

                    int count = UnitCount(sanitizer.Data, (int)lookup, segments ? 2 : 1);
                    uint unitSize = sanitizer.U16(lookup + 2);
                    for (int i = 0; i < count; i++)
                    {
                        long unit = lookup + 12 + i * unitSize;
                        long value = unit + (segments ? 4 : 2);
                        if (!sanitizer.CheckStruct(unit, (int)recordSize) || !check.Check(ref sanitizer, value))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 4:
                {
                    if (!SanitizeUnits(ref sanitizer, lookup, 6))
                    {
                        return false;
                    }

                    int count = UnitCount(sanitizer.Data, (int)lookup, 2);
                    uint unitSize = sanitizer.U16(lookup + 2);
                    for (int i = 0; i < count; i++)
                    {
                        long unit = lookup + 12 + i * unitSize;
                        uint last = sanitizer.U16(unit);
                        uint first = sanitizer.U16(unit + 2);
                        if (!sanitizer.CheckStruct(unit, 6) || first > last || !sanitizer.CheckStruct(unit + 4, 2))
                        {
                            return false;
                        }

                        long values = lookup + sanitizer.U16(unit + 4);
                        uint valueCount = last - first + 1;
                        if (!sanitizer.CheckArray(values, valueCount, valueSize))
                        {
                            return false;
                        }

                        for (uint j = 0; withBase && j < valueCount; j++)
                        {
                            if (!check.Check(ref sanitizer, values + j * valueSize))
                            {
                                return false;
                            }
                        }
                    }

                    return true;
                }

            case 8:
                {
                    uint count = sanitizer.U16(lookup + 4);
                    if (!sanitizer.CheckStruct(lookup, 6) || !sanitizer.CheckArray(lookup + 6, count, valueSize))
                    {
                        return false;
                    }

                    for (uint i = 0; withBase && i < count; i++)
                    {
                        if (!check.Check(ref sanitizer, lookup + 6 + i * valueSize))
                        {
                            return false;
                        }
                    }

                    return true;
                }

            case 10:
                {
                    if (withBase)
                    {
                        return false;
                    }

                    uint size = sanitizer.U16(lookup + 2);
                    uint count = sanitizer.U16(lookup + 6);
                    return sanitizer.CheckStruct(lookup, 8) && size <= 4 &&
                        sanitizer.CheckArray(lookup + 8, count * size, 1);
                }

            default:
                return true;
        }
    }

    /// <summary>Lookup::sanitize for a lookup of plain numbers.</summary>
    public static bool Sanitize(ref AatSanitizer sanitizer, long lookup, uint valueSize)
    {
        var none = default(NoValueCheck);
        return Sanitize(ref sanitizer, lookup, valueSize, withBase: false, ref none);
    }

    // VarSizedBinSearchArrayOf::sanitize_shallow: the header, units no smaller than a record, all of them in range.
    private static bool SanitizeUnits(ref AatSanitizer sanitizer, long lookup, uint recordSize)
    {
        uint unitSize = sanitizer.U16(lookup + 2);
        uint count = sanitizer.U16(lookup + 4);
        return sanitizer.CheckStruct(lookup + 2, 10) && recordSize <= unitSize &&
            sanitizer.CheckArray(lookup + 12, count, unitSize);
    }

    private struct NoValueCheck : IAatValueCheck
    {
        public readonly bool Check(ref AatSanitizer sanitizer, long value) => true;
    }
}

/// <summary>The check a lookup's values get when it is sanitized with a base, as ankr's offsets are.</summary>
internal interface IAatValueCheck
{
    bool Check(ref AatSanitizer sanitizer, long value);
}

/// <summary>A set of glyphs, hb_bit_set_t as AAT's accelerators fill it: bits grown to the largest glyph.</summary>
internal sealed class AatGlyphSet
{
    private const uint Largest = 0x1FFFF;

    private ulong[] _bits = [];

    public bool IsEmpty { get; private set; } = true;

    public void Add(uint glyph)
    {
        if (glyph > Largest)
        {
            return;
        }

        Grow(glyph);
        _bits[glyph >> 6] |= 1UL << (int)(glyph & 63);
        IsEmpty = false;
    }

    public void AddRange(uint first, uint last)
    {
        if (first > last || last == uint.MaxValue)
        {
            return;
        }

        last = Math.Min(last, Largest);
        for (uint glyph = first; glyph <= last; glyph++)
        {
            Add(glyph);
        }
    }

    public bool Contains(uint glyph)
    {
        uint word = glyph >> 6;
        return word < (uint)_bits.Length && (_bits[word] & (1UL << (int)(glyph & 63))) != 0;
    }

    /// <summary>Whether any of words <paramref name="low"/> to <paramref name="high"/> shares a glyph.</summary>
    public bool Intersects(ulong[] other, int low, int high)
    {
        high = Math.Min(high, _bits.Length - 1);
        for (int word = Math.Max(low, 0); word <= high; word++)
        {
            if ((_bits[word] & other[word]) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private void Grow(uint glyph)
    {
        int words = (int)(glyph >> 6) + 1;
        if (words > _bits.Length)
        {
            Array.Resize(ref _bits, Math.Max(words, Math.Min(_bits.Length * 2, (int)(Largest >> 6) + 1)));
        }
    }
}
