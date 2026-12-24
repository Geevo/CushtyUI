namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// The fields of OS/2, hhea and post that HarfBuzz's line extents, underline and strikeout come from, and where MVAR
/// is, which varies them, read as
/// HarfBuzz reads them (hb-ot-os2-table.hh, hb-ot-hhea-table.hh and hb-ot-post-table.hh, Old MIT License): a table
/// counts only when it is long enough for what its version holds, hhea only at major version 1, post only at
/// versions 1, 2 with its glyph name index whole, or 3, and OS/2 only when its weight, width or character range
/// say something. These differ from FreeType's, which reads OS/2 and post by other rules.
/// </summary>
internal readonly record struct HarfBuzzMetrics(
    bool Os2Valid,
    ushort Os2Selection,
    short TypoAscender,
    short TypoDescender,
    short TypoLineGap,
    short StrikeoutSize,
    short StrikeoutPosition,
    bool HorizontalHeaderValid,
    short HorizontalAscender,
    short HorizontalDescender,
    short HorizontalLineGap,
    bool PostValid,
    short UnderlinePosition,
    short UnderlineThickness,
    SfntTable MetricsVariations)
{
    private const long HorizontalHeaderLength = 36;
    private const long PostLength = 32;

    public static HarfBuzzMetrics Read(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        bool os2Valid = false;
        ushort selection = 0;
        short typoAscender = 0;
        short typoDescender = 0;
        short typoLineGap = 0;
        short strikeoutSize = 0;
        short strikeoutPosition = 0;
        if (directory.TryFind(SfntTag.Os2, out SfntTable os2) && os2.Length >= Os2Table.HarfBuzzLength(0))
        {
            long at = os2.Offset;
            ushort version = SfntRead.UInt16(file, at);
            if (os2.Length >= Os2Table.HarfBuzzLength(version))
            {
                // A table that fails HarfBuzz's checks reads as zeros, its flag among them.
                selection = SfntRead.UInt16(file, at + 62);
                typoAscender = SfntRead.Int16(file, at + 68);
                typoDescender = SfntRead.Int16(file, at + 70);
                typoLineGap = SfntRead.Int16(file, at + 72);
                strikeoutSize = SfntRead.Int16(file, at + 26);
                strikeoutPosition = SfntRead.Int16(file, at + 28);
                os2Valid = SfntRead.UInt16(file, at + 4) != 0
                    || SfntRead.UInt16(file, at + 6) != 0
                    || SfntRead.UInt16(file, at + 64) != 0
                    || SfntRead.UInt16(file, at + 66) != 0;
                if (!os2Valid)
                {
                    selection = 0;
                }
            }
        }

        bool hheaValid = false;
        short ascender = 0;
        short descender = 0;
        short lineGap = 0;
        if (directory.TryFind(SfntTag.HorizontalHeader, out SfntTable hhea)
            && hhea.Length >= HorizontalHeaderLength
            && SfntRead.UInt16(file, hhea.Offset) == 1)
        {
            hheaValid = true;
            ascender = SfntRead.Int16(file, hhea.Offset + 4);
            descender = SfntRead.Int16(file, hhea.Offset + 6);
            lineGap = SfntRead.Int16(file, hhea.Offset + 8);
        }

        bool postValid = false;
        short underlinePosition = 0;
        short underlineThickness = 0;
        if (directory.TryFind(SfntTag.Post, out SfntTable post) && post.Length >= PostLength)
        {
            uint version = SfntRead.UInt32(file, post.Offset);
            bool known = version switch
            {
                0x00010000 or 0x00030000 => true,
                0x00020000 => post.Length >= PostLength + 2
                    && post.Length >= PostLength + 2 + (2L * SfntRead.UInt16(file, post.Offset + PostLength)),
                _ => false,
            };
            if (known)
            {
                postValid = true;
                underlinePosition = SfntRead.Int16(file, post.Offset + 8);
                underlineThickness = SfntRead.Int16(file, post.Offset + 10);
            }
        }

        directory.TryFind(SfntTag.MetricsVariations, out SfntTable mvar);
        return new HarfBuzzMetrics(
            os2Valid,
            selection,
            typoAscender,
            typoDescender,
            typoLineGap,
            strikeoutSize,
            strikeoutPosition,
            hheaValid,
            ascender,
            descender,
            lineGap,
            postValid,
            underlinePosition,
            underlineThickness,
            mvar);
    }
}
