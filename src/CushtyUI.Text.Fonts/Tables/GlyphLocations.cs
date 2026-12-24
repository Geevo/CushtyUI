namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// The loca table and where glyf is: the range of glyf each glyph's outline takes. This one is laid out as
/// FreeType's tt_face_load_loca and tt_face_get_location (FreeType License) are where the format leaves a choice of
/// how, so that a broken loca is repaired as FreeType repairs it: one shorter than the glyph count is read on into
/// the room before the next table if there is room, or else cuts the glyph count down; an entry past the end of glyf
/// gives an empty glyph, but for the last, which is cut to glyf's end; and entries out of order give the rest of
/// glyf as the glyph's room.
/// </summary>
internal readonly record struct GlyphLocations(long GlyphsOffset, long GlyphsLength, long Offset, long Count, int Shift)
{
    /// <summary>No loca: every glyph is empty, as in a face FreeType reads none for.</summary>
    public static GlyphLocations None => new(0, 0, 0, 0, 1);

    /// <summary>
    /// Reads the loca and glyf entries, cutting <paramref name="glyphCount"/> down where loca has too few entries
    /// and no room to read more, as FreeType does.
    /// </summary>
    public static FontError Read(
        ReadOnlySpan<byte> file,
        SfntDirectory directory,
        short indexToLocFormat,
        ref int glyphCount,
        out GlyphLocations locations)
    {
        locations = None;
        long glyphsOffset = 0;
        long glyphsLength = 0;
        if (directory.TryFind(SfntTag.Glyphs, out SfntTable glyphs))
        {
            glyphsOffset = glyphs.Offset;
            glyphsLength = glyphs.Length;
        }

        if (!directory.TryFind(SfntTag.Locations, out SfntTable loca))
        {
            // Both missing isn't a TrueType font; glyf without loca is a broken one.
            return glyphsLength == 0 ? FontError.UnknownFileFormat : FontError.MissingTable;
        }

        int shift = indexToLocFormat != 0 ? 2 : 1;
        long length = Math.Min(loca.Length, 0x10000L << shift);
        long count = length >> shift;
        if (count < glyphCount + 1L)
        {
            long wanted = (glyphCount + 1L) << shift;
            if (wanted <= directory.RoomAfter(loca.Offset, file.Length))
            {
                count = glyphCount + 1L;
                length = wanted;
            }
            else
            {
                glyphCount = count != 0 ? (int)(count - 1) : 0;
            }
        }

        if (!BigEndian.Fits(file.Length, loca.Offset, length))
        {
            return FontError.Truncated;
        }

        locations = new GlyphLocations(glyphsOffset, glyphsLength, loca.Offset, count, shift);
        return FontError.None;
    }

    /// <summary>
    /// Where in glyf a glyph's outline starts, from glyf's start, and in <paramref name="length"/> how long it may
    /// be; a length of 0 is an empty glyph.
    /// </summary>
    public long Get(ReadOnlySpan<byte> file, uint glyph, out long length)
    {
        long start = 0;
        long end = 0;
        if (glyph < Count)
        {
            if (Shift == 2)
            {
                long at = Offset + (4L * glyph);
                start = BigEndian.UInt32(file, (int)at);
                end = at + 8 <= Offset + (4 * Count) ? BigEndian.UInt32(file, (int)at + 4) : start;
            }
            else
            {
                long at = Offset + (2L * glyph);
                start = BigEndian.UInt16(file, (int)at);
                end = at + 4 <= Offset + (2 * Count) ? BigEndian.UInt16(file, (int)at + 2) : start;
                start <<= 1;
                end <<= 1;
            }
        }

        length = 0;
        if (start > GlyphsLength)
        {
            return 0;
        }

        if (end > GlyphsLength)
        {
            if (Count < 2 || glyph != Count - 2)
            {
                return 0;
            }

            end = GlyphsLength;
        }

        length = end >= start ? end - start : GlyphsLength - start;
        return start;
    }

    /// <summary>
    /// Whether only glyph 0 has an outline, which with bitmap strikes makes FreeType take the face as not scalable
    /// (tt_check_single_notdef). A single outline on another glyph named .notdef is one too in FreeType, which reads
    /// the post table's glyph names for it; that case isn't followed here.
    /// </summary>
    public bool OnlyFirstGlyphHasOutline(ReadOnlySpan<byte> file)
    {
        int found = 0;
        long first = -1;
        for (long i = 0; i < Count; i++)
        {
            Get(file, (uint)i, out long length);
            if (length > 0)
            {
                found++;
                if (found > 1)
                {
                    break;
                }

                first = i;
            }
        }

        return found == 1 && first == 0;
    }
}
