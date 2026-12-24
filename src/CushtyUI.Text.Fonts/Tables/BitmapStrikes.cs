using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// Embedded bitmap strikes (CBDT/CBLC, EBDT/EBLC/bloc and sbix), read and decoded as FreeType 2.14.3's
/// sfnt/ttsbit.c, sfnt/pngshim.c, sfnt/sfobjs.c and truetype/ttgload.c (FreeType License) do: the same strikes,
/// available sizes, size metrics, glyph metrics and premultiplied BGRA (or mono/grey) pixels.
/// </summary>
internal sealed class BitmapStrikes
{
    private const int StrikeRecordLength = 48;
    private const int SbixStrikeEntryLength = 4;
    private const int TableHeaderLength = 8;
    private const int MaxCompoundDepth = 100;
    private const int MaxSbixDepth = 4;
    private const int MaxPngDimension = 0x7FFF;
    private const long MaxPngPixels = (long)MaxPngDimension * MaxPngDimension;

    private const uint TagPng = 0x706E6720;  // 'png '
    private const uint TagDupe = 0x64757065; // 'dupe'
    private const uint TagFlip = 0x666C6970; // 'flip'
    private const uint TagJpg = 0x6A706720;  // 'jpg '
    private const uint TagTiff = 0x74696666; // 'tiff'
    private const uint TagRgbl = 0x7267626C; // 'rgbl'

    private readonly long _tableOffset;
    private readonly long _tableLength;
    private readonly long _dataOffset;
    private readonly long _dataLength;
    private readonly int[] _strikeMap;
    private readonly ushort _headUnitsPerEm;
    private readonly MetricsHeader _horizontal;
    private readonly MetricsTable _verticalMetrics;
    private readonly bool _hasVertical;
    private readonly bool _hasOs2;
    private readonly short _typoAscender;
    private readonly short _typoDescender;

    private BitmapStrikes(
        StrikeTable kind,
        bool overlay,
        long tableOffset,
        long tableLength,
        long dataOffset,
        long dataLength,
        int[] strikeMap,
        FontBitmapSize[] fixedSizes,
        ushort headUnitsPerEm,
        MetricsHeader horizontal,
        MetricsTable verticalMetrics,
        bool hasVertical,
        bool hasOs2,
        short typoAscender,
        short typoDescender)
    {
        Kind = kind;
        Overlay = overlay;
        _tableOffset = tableOffset;
        _tableLength = tableLength;
        _dataOffset = dataOffset;
        _dataLength = dataLength;
        _strikeMap = strikeMap;
        FixedSizes = fixedSizes;
        _headUnitsPerEm = headUnitsPerEm;
        _horizontal = horizontal;
        _verticalMetrics = verticalMetrics;
        _hasVertical = hasVertical;
        _hasOs2 = hasOs2;
        _typoAscender = typoAscender;
        _typoDescender = typoDescender;
    }

    public StrikeTable Kind { get; }

    public bool Overlay { get; }

    public FontBitmapSize[] FixedSizes { get; }

    /// <summary>
    /// Reads the face's bitmap strike table (CBLC, EBLC/bloc or sbix) and builds the valid strike map and
    /// <see cref="FixedSizes"/> array as FreeType's tt_face_load_sbit and sfnt_load_face do.
    /// </summary>
    public static BitmapStrikes? Load(
        ReadOnlySpan<byte> file,
        SfntDirectory directory,
        ushort headUnitsPerEm,
        MetricsHeader horizontal,
        MetricsTable verticalMetrics,
        bool hasVertical,
        Os2Table os2)
    {
        StrikeTable kind;
        if (directory.TryFind(SfntTag.ColorBitmapLocations, out SfntTable table))
        {
            kind = StrikeTable.ColorBitmapLocations;
        }
        else if (directory.TryFind(SfntTag.BitmapLocations, out table)
            || directory.TryFind(SfntTag.AppleBitmapLocations, out table))
        {
            kind = StrikeTable.BitmapLocations;
        }
        else if (directory.TryFind(SfntTag.StandardBitmapGraphics, out table))
        {
            kind = StrikeTable.StandardBitmapGraphics;
        }
        else
        {
            return null;
        }

        if (table.Length < TableHeaderLength || !BigEndian.Fits(file.Length, table.Offset, TableHeaderLength))
        {
            return null;
        }

        long start = table.Offset;
        long tableLength = table.Length;
        int rawStrikeCount;
        bool overlay = false;
        if (kind == StrikeTable.StandardBitmapGraphics)
        {
            ushort version = SfntRead.UInt16(file, start);
            ushort flags = SfntRead.UInt16(file, start + 2);
            uint strikes = SfntRead.UInt32(file, start + 4);
            if (version < 1 || flags is not (1 or 3) || strikes >= 0x10000)
            {
                return null;
            }

            overlay = flags == 3;
            long count = Math.Min(strikes, (tableLength - TableHeaderLength) / SbixStrikeEntryLength);
            rawStrikeCount = (int)count;
            tableLength = TableHeaderLength + (count * SbixStrikeEntryLength);
        }
        else
        {
            uint version = SfntRead.UInt32(file, start);
            uint strikes = SfntRead.UInt32(file, start + 4);
            bool known = (version & 0xFFFF0000) == 0x00020000 || (version & 0xFFFF) == 0x0200
                || (version & 0xFFFF0000) == 0x00030000 || (version & 0xFFFF) == 0x0300;
            if (!known || strikes >= 0x10000)
            {
                return null;
            }

            rawStrikeCount = (int)Math.Min(strikes, (tableLength - TableHeaderLength) / StrikeRecordLength);
        }

        long dataOffset = 0;
        long dataLength = 0;
        if (kind == StrikeTable.StandardBitmapGraphics)
        {
            dataOffset = table.Offset;
            dataLength = table.Length;
        }
        else
        {
            bool found = directory.TryFind(SfntTag.ColorBitmapData, out SfntTable data)
                || directory.TryFind(SfntTag.BitmapData, out data)
                || directory.TryFind(SfntTag.AppleBitmapData, out data);
            if (found)
            {
                dataOffset = data.Offset;
                dataLength = data.Length;
            }
        }

        if (dataLength == 0)
        {
            rawStrikeCount = 0;
        }

        bool hasOs2 = os2.Version != Os2Table.Missing;
        var result = new BitmapStrikes(
            kind,
            overlay,
            start,
            tableLength,
            dataOffset,
            dataLength,
            [],
            [],
            headUnitsPerEm,
            horizontal,
            verticalMetrics,
            hasVertical,
            hasOs2,
            os2.TypoAscender,
            os2.TypoDescender);
        if (rawStrikeCount == 0)
        {
            return result;
        }

        int unitsPerEm = headUnitsPerEm;
        int avgWidth = os2.AvgCharWidth;
        if (unitsPerEm == 0 || !hasOs2)
        {
            avgWidth = 1;
            unitsPerEm = 1;
        }

        var map = new int[rawStrikeCount];
        var sizes = new FontBitmapSize[rawStrikeCount];
        int valid = 0;
        for (int i = 0; i < rawStrikeCount; i++)
        {
            if (result.LoadRawStrikeMetrics(file, i, out FontStrikeMetrics metrics) != FontError.None)
            {
                continue;
            }

            long xPpem = (long)metrics.XPpem << 6;
            long yPpem = (long)metrics.YPpem << 6;
            if (xPpem == 0 || yPpem == 0)
            {
                continue;
            }

            short height = unchecked((short)(metrics.Height >> 6));
            short width = unchecked((short)(((avgWidth * metrics.XPpem) + (unitsPerEm / 2)) / unitsPerEm));
            sizes[valid] = new FontBitmapSize(height, width, yPpem, xPpem, yPpem);
            map[valid] = i;
            valid++;
        }

        return new BitmapStrikes(
            kind,
            overlay,
            start,
            tableLength,
            dataOffset,
            dataLength,
            valid == map.Length ? map : map[..valid],
            valid == sizes.Length ? sizes : sizes[..valid],
            headUnitsPerEm,
            horizontal,
            verticalMetrics,
            hasVertical,
            hasOs2,
            os2.TypoAscender,
            os2.TypoDescender);
    }

    /// <summary>
    /// Computes <see cref="FontStrikeMetrics"/> for <paramref name="strikeIndex"/>, matching FreeType's
    /// FT_Select_Size (tt_size_select).
    /// </summary>
    public FontError SelectSize(
        ReadOnlySpan<byte> file,
        int strikeIndex,
        bool isScalable,
        int faceAscender,
        int faceDescender,
        int faceHeight,
        int faceMaxAdvanceWidth,
        int faceUnitsPerEm,
        out FontStrikeMetrics metrics)
    {
        metrics = default;
        if (strikeIndex < 0 || strikeIndex >= _strikeMap.Length)
        {
            return FontError.InvalidArgument;
        }

        if (isScalable)
        {
            FontBitmapSize size = FixedSizes[strikeIndex];
            ushort xPpem = unchecked((ushort)((size.XPpem + 32) >> 6));
            ushort yPpem = unchecked((ushort)((size.YPpem + 32) >> 6));
            long xScale = FixedMath.DivFix(size.XPpem, faceUnitsPerEm);
            long yScale = FixedMath.DivFix(size.YPpem, faceUnitsPerEm);
            long ascender = FixedMath.PixCeil(FixedMath.MulFix(faceAscender, yScale));
            long descender = FixedMath.PixFloor(FixedMath.MulFix(faceDescender, yScale));
            long height = FixedMath.PixRound(FixedMath.MulFix(faceHeight, yScale));
            long maxAdvance = FixedMath.PixRound(FixedMath.MulFix(faceMaxAdvanceWidth, xScale));
            metrics = new FontStrikeMetrics(xPpem, yPpem, xScale, yScale, ascender, descender, height, maxAdvance);
            return FontError.None;
        }

        return LoadRawStrikeMetrics(file, _strikeMap[strikeIndex], out metrics);
    }

    /// <summary>
    /// Loads a bitmap glyph from <paramref name="strikeIndex"/> into <paramref name="bitmap"/>, matching FreeType's
    /// FT_Select_Size + FT_Load_Glyph(FT_LOAD_COLOR | FT_LOAD_RENDER).
    /// </summary>
    public FontError LoadGlyph(
        ReadOnlySpan<byte> file,
        int strikeIndex,
        uint glyph,
        int glyphCount,
        bool isScalable,
        bool hasSbix,
        int faceAscender,
        int faceDescender,
        int faceHeight,
        int faceMaxAdvanceWidth,
        int faceUnitsPerEm,
        MetricsTable horizontalMetrics,
        GlyphLocations locations,
        FontGlyphBitmap bitmap)
    {
        bitmap.Clear();
        if (glyph >= (uint)glyphCount)
        {
            return FontError.InvalidGlyphIndex;
        }

        FontError sizeError = SelectSize(
            file,
            strikeIndex,
            isScalable,
            faceAscender,
            faceDescender,
            faceHeight,
            faceMaxAdvanceWidth,
            faceUnitsPerEm,
            out FontStrikeMetrics sizeMetrics);
        if (sizeError != FontError.None)
        {
            return sizeError;
        }

        SbitMetrics sbitMetrics = default;
        FontError error = Kind switch
        {
            StrikeTable.ColorBitmapLocations or StrikeTable.BitmapLocations => LoadEblcGlyph(
                file, _strikeMap[strikeIndex], glyph, bitmap, ref sbitMetrics),
            StrikeTable.StandardBitmapGraphics => LoadSbixGlyph(
                file, _strikeMap[strikeIndex], glyph, glyphCount, sizeMetrics, horizontalMetrics, bitmap,
                ref sbitMetrics),
            _ => FontError.UnknownFileFormat,
        };

        if (error == FontError.None)
        {
            bitmap.MetricsWidth = sbitMetrics.Width * 64L;
            bitmap.MetricsHeight = sbitMetrics.Height * 64L;
            bitmap.HorizontalBearingX = sbitMetrics.HoriBearingX * 64L;
            bitmap.HorizontalBearingY = sbitMetrics.HoriBearingY * 64L;
            bitmap.HorizontalAdvance = sbitMetrics.HoriAdvance * 64L;
            bitmap.VerticalBearingX = sbitMetrics.VertBearingX * 64L;
            bitmap.VerticalBearingY = sbitMetrics.VertBearingY * 64L;
            bitmap.VerticalAdvance = sbitMetrics.VertAdvance * 64L;
            bitmap.BitmapLeft = sbitMetrics.HoriBearingX;
            bitmap.BitmapTop = sbitMetrics.HoriBearingY;
        }
        else if (error == FontError.MissingBitmap && !isScalable && horizontalMetrics.Length > 0)
        {
            horizontalMetrics.Get(file, glyph, out short leftBearing, out ushort advanceWidth);
            GetVerticalMetrics(file, glyph, 0, out short topBearing, out ushort advanceHeight);
            bitmap.MetricsWidth = 0;
            bitmap.MetricsHeight = 0;
            bitmap.HorizontalBearingX = FixedMath.MulFix(leftBearing, sizeMetrics.XScale);
            bitmap.HorizontalBearingY = 0;
            bitmap.HorizontalAdvance = FixedMath.MulFix(advanceWidth, sizeMetrics.XScale);
            bitmap.VerticalBearingX = 0;
            bitmap.VerticalBearingY = FixedMath.MulFix(topBearing, sizeMetrics.YScale);
            bitmap.VerticalAdvance = FixedMath.MulFix(advanceHeight, sizeMetrics.YScale);
            bitmap.PixelMode = FontPixelMode.Mono;
            bitmap.Width = 0;
            bitmap.Rows = 0;
            bitmap.Pitch = 0;
            bitmap.NumGrays = 0;
            bitmap.BitmapLeft = 0;
            bitmap.BitmapTop = 0;
            error = FontError.None;
        }
        else
        {
            bitmap.Clear();
            return error;
        }

        // TT_Load_Glyph: for scalable or sbix faces, read glyf header + hmtx/vmtx for linear advances and sbix shift.
        if (isScalable || hasSbix)
        {
            ReadGlyphHeaderMetrics(
                file, glyph, horizontalMetrics, locations, out short contourCount, out short yMin,
                out short leftBearing, out ushort linearHori, out ushort linearVert);
            bitmap.LinearHorizontalAdvance = linearHori;
            bitmap.LinearVerticalAdvance = linearVert;

            if (Kind == StrikeTable.StandardBitmapGraphics && contourCount > 0)
            {
                bitmap.BitmapLeft += (int)(FixedMath.MulFix(leftBearing, sizeMetrics.XScale) >> 6);
                bitmap.BitmapTop += (int)(FixedMath.MulFix(yMin, sizeMetrics.YScale) >> 6);
            }

            if (bitmap.HorizontalAdvance == 0 && bitmap.LinearHorizontalAdvance != 0)
            {
                bitmap.HorizontalAdvance = FixedMath.MulFix(bitmap.LinearHorizontalAdvance, sizeMetrics.XScale);
            }

            if (bitmap.VerticalAdvance == 0 && bitmap.LinearVerticalAdvance != 0)
            {
                bitmap.VerticalAdvance = FixedMath.MulFix(bitmap.LinearVerticalAdvance, sizeMetrics.YScale);
            }
        }

        // FT_Load_Glyph post-processing.
        bitmap.AdvanceX = bitmap.HorizontalAdvance;
        bitmap.AdvanceY = 0;
        if (isScalable)
        {
            bitmap.LinearHorizontalAdvance = FixedMath.MulDiv(
                bitmap.LinearHorizontalAdvance, sizeMetrics.XScale, 64);
            bitmap.LinearVerticalAdvance = FixedMath.MulDiv(
                bitmap.LinearVerticalAdvance, sizeMetrics.YScale, 64);
        }

        return FontError.None;
    }

    // tt_face_load_strike_metrics on a raw (unmapped) strike index.
    private FontError LoadRawStrikeMetrics(ReadOnlySpan<byte> file, int rawStrikeIndex, out FontStrikeMetrics metrics)
    {
        metrics = default;
        if (Kind is StrikeTable.ColorBitmapLocations or StrikeTable.BitmapLocations)
        {
            long at = _tableOffset + TableHeaderLength + ((long)rawStrikeIndex * StrikeRecordLength);
            if (!BigEndian.Fits(file.Length, at, StrikeRecordLength))
            {
                return FontError.InvalidFileFormat;
            }

            ushort xPpem = SfntRead.Byte(file, at + 44);
            ushort yPpem = SfntRead.Byte(file, at + 45);
            long ascender = unchecked((sbyte)SfntRead.Byte(file, at + 16)) * 64L;
            long descender = unchecked((sbyte)SfntRead.Byte(file, at + 17)) * 64L;
            sbyte maxBeforeBl = unchecked((sbyte)SfntRead.Byte(file, at + 24));
            sbyte minAfterBl = unchecked((sbyte)SfntRead.Byte(file, at + 25));

            if (descender > 0)
            {
                if (minAfterBl < 0)
                {
                    descender = -descender;
                }
            }
            else if (descender == 0 && ascender == 0)
            {
                if (maxBeforeBl != 0 || minAfterBl != 0)
                {
                    ascender = maxBeforeBl * 64L;
                    descender = minAfterBl * 64L;
                }
                else
                {
                    ascender = yPpem * 64L;
                    descender = 0;
                }
            }

            long height = ascender - descender;
            if (height == 0)
            {
                height = yPpem * 64L;
                descender = ascender - height;
            }

            int minOriginSb = unchecked((sbyte)SfntRead.Byte(file, at + 22));
            int maxWidth = SfntRead.Byte(file, at + 18);
            int minAdvanceSb = unchecked((sbyte)SfntRead.Byte(file, at + 23));
            long maxAdvance = (minOriginSb + maxWidth + minAdvanceSb) * 64L;
            long xScale = FixedMath.DivFix(xPpem * 64L, _headUnitsPerEm);
            long yScale = FixedMath.DivFix(yPpem * 64L, _headUnitsPerEm);
            metrics = new FontStrikeMetrics(xPpem, yPpem, xScale, yScale, ascender, descender, height, maxAdvance);
            return FontError.None;
        }

        if (Kind == StrikeTable.StandardBitmapGraphics)
        {
            long entryAt = _tableOffset + TableHeaderLength + ((long)rawStrikeIndex * SbixStrikeEntryLength);
            if (!BigEndian.Fits(file.Length, entryAt, SbixStrikeEntryLength))
            {
                return FontError.InvalidFileFormat;
            }

            uint offset = SfntRead.UInt32(file, entryAt);
            if ((ulong)offset + 4 > (ulong)_dataLength)
            {
                return FontError.InvalidFileFormat;
            }

            long strikeAt = _dataOffset + offset;
            if (!BigEndian.Fits(file.Length, strikeAt, 4))
            {
                return FontError.Truncated;
            }

            ushort ppem = BigEndian.UInt16(file, (int)strikeAt);
            long scale = FixedMath.DivFix(ppem * 64L, _headUnitsPerEm);
            long ascender = FixedMath.MulFix(_horizontal.Ascender, scale);
            long descender = FixedMath.MulFix(_horizontal.Descender, scale);
            long height = FixedMath.MulFix(_horizontal.Ascender - _horizontal.Descender + _horizontal.LineGap, scale);
            long maxAdvance = FixedMath.MulFix(_horizontal.AdvanceMaximum, scale);
            metrics = new FontStrikeMetrics(ppem, ppem, scale, scale, ascender, descender, height, maxAdvance);
            return FontError.None;
        }

        return FontError.UnknownFileFormat;
    }

    // tt_sbit_decoder_init + tt_sbit_decoder_load_image for CBLC/CBDT and EBLC/EBDT.
    private FontError LoadEblcGlyph(
        ReadOnlySpan<byte> file,
        int rawStrikeIndex,
        uint glyph,
        FontGlyphBitmap bitmap,
        ref SbitMetrics metrics)
    {
        if (_dataLength == 0 || !BigEndian.Fits(file.Length, _dataOffset, 0))
        {
            return FontError.MissingTable;
        }

        long strikePos = TableHeaderLength + ((long)rawStrikeIndex * StrikeRecordLength);
        if (strikePos + 47 > _tableLength)
        {
            return FontError.InvalidFileFormat;
        }

        long strikeAt = _tableOffset + strikePos;
        if (!BigEndian.Fits(file.Length, strikeAt, StrikeRecordLength))
        {
            return FontError.Truncated;
        }

        uint indexArray = BigEndian.UInt32(file, (int)strikeAt);
        uint indexCount = BigEndian.UInt32(file, (int)strikeAt + 8);
        byte bitDepth = file[(int)strikeAt + 46];
        if (indexArray > (ulong)_tableLength || indexCount > (ulong)(_tableLength - indexArray) / 8)
        {
            return FontError.InvalidFileFormat;
        }

        var decoder = new EblcDecoder
        {
            TableOffset = _tableOffset,
            TableLimit = _tableOffset + _tableLength,
            DataOffset = _dataOffset,
            DataLength = _dataLength,
            StrikeIndexArray = indexArray,
            StrikeIndexCount = indexCount,
            BitDepth = bitDepth,
            Bitmap = bitmap,
        };
        return LoadEblcImage(file, ref decoder, ref metrics, glyph, 0, 0, 0);
    }

    // tt_sbit_decoder_load_image.
    private static FontError LoadEblcImage(
        ReadOnlySpan<byte> file,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        uint glyph,
        int xPos,
        int yPos,
        int recurseCount)
    {
        if (recurseCount > MaxCompoundDepth)
        {
            return FontError.InvalidTable;
        }

        long arrayBase = decoder.TableOffset + decoder.StrikeIndexArray;
        long limit = decoder.TableLimit;
        long cursor = arrayBase;
        uint start = 0;
        bool found = false;
        for (uint i = 0; i < decoder.StrikeIndexCount; i++)
        {
            start = BigEndian.UInt16(file, (int)cursor);
            uint end = BigEndian.UInt16(file, (int)cursor + 2);
            if (glyph >= start && glyph <= end)
            {
                cursor += 4;
                found = true;
                break;
            }

            cursor += 8;
        }

        if (!found)
        {
            return recurseCount > 0 ? FontError.InvalidComposite : FontError.MissingBitmap;
        }

        uint subtableOffset = BigEndian.UInt32(file, (int)cursor);
        if (subtableOffset > (ulong)(limit - arrayBase))
        {
            return FontError.InvalidTable;
        }

        cursor = arrayBase + subtableOffset;
        if (cursor + 8 > limit)
        {
            return recurseCount > 0 ? FontError.InvalidComposite : FontError.MissingBitmap;
        }

        ushort indexFormat = BigEndian.UInt16(file, (int)cursor);
        ushort imageFormat = BigEndian.UInt16(file, (int)cursor + 2);
        uint imageOffset = BigEndian.UInt32(file, (int)cursor + 4);
        cursor += 8;

        ulong imageStart;
        ulong imageEnd;
        switch (indexFormat)
        {
            case 1:
                cursor += 4L * (glyph - start);
                if (cursor + 8 > limit)
                {
                    return MissingOrComposite(recurseCount);
                }

                imageStart = BigEndian.UInt32(file, (int)cursor);
                imageEnd = BigEndian.UInt32(file, (int)cursor + 4);
                if (imageStart == imageEnd)
                {
                    return MissingOrComposite(recurseCount);
                }

                break;

            case 2:
                if (cursor + 12 > limit)
                {
                    return MissingOrComposite(recurseCount);
                }

                uint size2 = BigEndian.UInt32(file, (int)cursor);
                cursor += 4;
                if (ReadSbitMetrics(file, ref cursor, limit, big: true, ref decoder, ref metrics) != FontError.None)
                {
                    return MissingOrComposite(recurseCount);
                }

                imageStart = (ulong)size2 * (glyph - start);
                imageEnd = imageStart + size2;
                break;

            case 3:
                cursor += 2L * (glyph - start);
                if (cursor + 4 > limit)
                {
                    return MissingOrComposite(recurseCount);
                }

                imageStart = BigEndian.UInt16(file, (int)cursor);
                imageEnd = BigEndian.UInt16(file, (int)cursor + 2);
                if (imageStart == imageEnd)
                {
                    return MissingOrComposite(recurseCount);
                }

                break;

            case 4:
                if (cursor + 4 > limit)
                {
                    return MissingOrComposite(recurseCount);
                }

                uint count4 = BigEndian.UInt32(file, (int)cursor);
                cursor += 4;
                if (cursor + 4 > limit || count4 > (ulong)(((limit - cursor) >> 2) - 1))
                {
                    return MissingOrComposite(recurseCount);
                }

                imageStart = 0;
                imageEnd = 0;
                uint match4 = 0;
                for (; match4 < count4; match4++)
                {
                    uint entryGlyph = BigEndian.UInt16(file, (int)cursor);
                    if (entryGlyph == glyph)
                    {
                        imageStart = BigEndian.UInt16(file, (int)cursor + 2);
                        imageEnd = BigEndian.UInt16(file, (int)cursor + 6);
                        break;
                    }

                    cursor += 4;
                }

                if (match4 >= count4)
                {
                    return MissingOrComposite(recurseCount);
                }

                break;

            case 5:
            case 19:
                if (cursor + 16 > limit)
                {
                    return MissingOrComposite(recurseCount);
                }

                uint size5 = BigEndian.UInt32(file, (int)cursor);
                cursor += 4;
                if (ReadSbitMetrics(file, ref cursor, limit, big: true, ref decoder, ref metrics) != FontError.None)
                {
                    return MissingOrComposite(recurseCount);
                }

                uint count5 = BigEndian.UInt32(file, (int)cursor);
                cursor += 4;
                if (count5 > (ulong)((limit - cursor) >> 1))
                {
                    return MissingOrComposite(recurseCount);
                }

                uint match5 = 0;
                for (; match5 < count5; match5++)
                {
                    uint entryGlyph = BigEndian.UInt16(file, (int)cursor);
                    cursor += 2;
                    if (entryGlyph == glyph)
                    {
                        break;
                    }
                }

                if (match5 >= count5)
                {
                    return MissingOrComposite(recurseCount);
                }

                imageStart = (ulong)size5 * match5;
                imageEnd = imageStart + size5;
                break;

            default:
                return MissingOrComposite(recurseCount);
        }

        if (imageStart > imageEnd)
        {
            return MissingOrComposite(recurseCount);
        }

        ulong glyphSize = imageEnd - imageStart;
        ulong glyphStart = imageOffset + imageStart;
        return LoadEblcBitmap(file, ref decoder, ref metrics, imageFormat, glyphStart, glyphSize, xPos, yPos,
            recurseCount);
    }

    private static FontError MissingOrComposite(int recurseCount)
    {
        return recurseCount > 0 ? FontError.InvalidComposite : FontError.MissingBitmap;
    }

    // tt_sbit_decoder_load_bitmap.
    private static FontError LoadEblcBitmap(
        ReadOnlySpan<byte> file,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        ushort imageFormat,
        ulong glyphStart,
        ulong glyphSize,
        int xPos,
        int yPos,
        int recurseCount)
    {
        if (glyphSize == 0 || glyphStart > (ulong)decoder.DataLength
            || glyphSize > (ulong)decoder.DataLength - glyphStart)
        {
            return FontError.InvalidArgument;
        }

        long cursor = decoder.DataOffset + (long)glyphStart;
        long limit = cursor + (long)glyphSize;
        if (!BigEndian.Fits(file.Length, cursor, (long)glyphSize))
        {
            return FontError.Truncated;
        }

        FontError error = imageFormat switch
        {
            1 or 2 or 8 or 17 => ReadSbitMetrics(file, ref cursor, limit, big: false, ref decoder, ref metrics),
            6 or 7 or 9 or 18 => ReadSbitMetrics(file, ref cursor, limit, big: true, ref decoder, ref metrics),
            _ => FontError.None,
        };
        if (error != FontError.None)
        {
            return error;
        }

        if (imageFormat is not (1 or 2 or 5 or 6 or 7 or 8 or 9 or 17 or 18 or 19))
        {
            return FontError.InvalidTable;
        }

        if (imageFormat == 8)
        {
            if (cursor + 1 > limit)
            {
                return FontError.None;
            }

            cursor += 1;
        }

        if (!decoder.BitmapAllocated)
        {
            error = AllocEblcBitmap(ref decoder, ref metrics);
            if (error != FontError.None)
            {
                return error;
            }
        }

        switch (imageFormat)
        {
            case 1:
            case 6:
                return LoadByteAligned(file, cursor, limit, ref decoder, ref metrics, xPos, yPos);

            case 2:
            case 7:
                {
                    // AppleMyungJo.ttf workaround: format 7 with byte-aligned data.
                    uint width = metrics.Width;
                    uint height = metrics.Height;
                    uint bitSize = ((width * height) + 7) >> 3;
                    uint byteSize = height * ((width + 7) >> 3);
                    if (bitSize < byteSize && byteSize == (uint)(limit - cursor))
                    {
                        return LoadByteAligned(file, cursor, limit, ref decoder, ref metrics, xPos, yPos);
                    }

                    return LoadBitAligned(file, cursor, limit, ref decoder, ref metrics, xPos, yPos);
                }

            case 5:
                return LoadBitAligned(file, cursor, limit, ref decoder, ref metrics, xPos, yPos);

            case 8:
            case 9:
                return LoadCompound(file, cursor, limit, ref decoder, ref metrics, xPos, yPos, recurseCount);

            case 17:
            case 18:
            case 19:
                return LoadEblcPng(file, cursor, limit, ref decoder, ref metrics, xPos, yPos);

            default:
                return FontError.InvalidTable;
        }
    }

    // tt_sbit_decoder_load_metrics.
    private static FontError ReadSbitMetrics(
        ReadOnlySpan<byte> file,
        ref long cursor,
        long limit,
        bool big,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics)
    {
        if (cursor + 5 > limit)
        {
            return FontError.InvalidArgument;
        }

        int at = (int)cursor;
        metrics.Height = file[at];
        metrics.Width = file[at + 1];
        metrics.HoriBearingX = unchecked((sbyte)file[at + 2]);
        metrics.HoriBearingY = unchecked((sbyte)file[at + 3]);
        metrics.HoriAdvance = file[at + 4];
        cursor += 5;
        if (big)
        {
            if (cursor + 3 > limit)
            {
                return FontError.InvalidArgument;
            }

            metrics.VertBearingX = unchecked((sbyte)file[at + 5]);
            metrics.VertBearingY = unchecked((sbyte)file[at + 6]);
            metrics.VertAdvance = file[at + 7];
            cursor += 3;
        }
        else
        {
            metrics.VertBearingX = 0;
            metrics.VertBearingY = 0;
            metrics.VertAdvance = 0;
        }

        decoder.MetricsLoaded = true;
        return FontError.None;
    }

    // tt_sbit_decoder_alloc_bitmap.
    private static FontError AllocEblcBitmap(ref EblcDecoder decoder, ref SbitMetrics metrics)
    {
        if (!decoder.MetricsLoaded)
        {
            return FontError.InvalidArgument;
        }

        FontGlyphBitmap bitmap = decoder.Bitmap;
        int width = metrics.Width;
        int height = metrics.Height;
        bitmap.Width = width;
        bitmap.Rows = height;
        switch (decoder.BitDepth)
        {
            case 1:
                bitmap.PixelMode = FontPixelMode.Mono;
                bitmap.Pitch = (width + 7) >> 3;
                bitmap.NumGrays = 2;
                break;

            case 2:
                bitmap.PixelMode = FontPixelMode.Gray2;
                bitmap.Pitch = (width + 3) >> 2;
                bitmap.NumGrays = 4;
                break;

            case 4:
                bitmap.PixelMode = FontPixelMode.Gray4;
                bitmap.Pitch = (width + 1) >> 1;
                bitmap.NumGrays = 16;
                break;

            case 8:
                bitmap.PixelMode = FontPixelMode.Gray;
                bitmap.Pitch = width;
                bitmap.NumGrays = 256;
                break;

            case 32:
                bitmap.PixelMode = FontPixelMode.Bgra;
                bitmap.Pitch = width * 4;
                bitmap.NumGrays = 256;
                break;

            default:
                return FontError.InvalidFileFormat;
        }

        // An empty bitmap has no buffer in FreeType, and so isn't allocated: a compound's first component then
        // allocates one of its own size, which a later component may not fit.
        bitmap.ReservePixels(height * bitmap.Pitch, clear: true);
        decoder.BitmapAllocated = height * bitmap.Pitch > 0;
        return FontError.None;
    }

    // tt_sbit_decoder_load_byte_aligned.
    private static FontError LoadByteAligned(
        ReadOnlySpan<byte> file,
        long cursor,
        long limit,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        int xPos,
        int yPos)
    {
        FontGlyphBitmap bitmap = decoder.Bitmap;
        int bitWidth = bitmap.Width;
        int bitHeight = bitmap.Rows;
        int pitch = bitmap.Pitch;
        if (bitHeight == 0 || pitch == 0)
        {
            return FontError.None;
        }

        int width = metrics.Width;
        int height = metrics.Height;
        int lineBits = width * decoder.BitDepth;
        if (xPos < 0 || (uint)(xPos + width) > (uint)bitWidth
            || yPos < 0 || (uint)(yPos + height) > (uint)bitHeight)
        {
            return FontError.InvalidFileFormat;
        }

        long rowBytes = (lineBits + 7) >> 3;
        if (cursor + (rowBytes * height) > limit)
        {
            return FontError.InvalidFileFormat;
        }

        Span<byte> pixels = bitmap.PixelSpan();
        int line = (yPos * pitch) + (xPos >> 3);
        int bitOffset = xPos & 7;
        int src = (int)cursor;
        if (bitOffset == 0)
        {
            for (int row = 0; row < height; row++, line += pitch)
            {
                int dst = line;
                int remaining = lineBits;
                for (; remaining >= 8; remaining -= 8)
                {
                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= file[src];
                    }

                    src++;
                    dst++;
                }

                if (remaining > 0)
                {
                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= (byte)(file[src] & (0xFF00U >> remaining));
                    }

                    src++;
                }
            }
        }
        else
        {
            for (int row = 0; row < height; row++, line += pitch)
            {
                int dst = line;
                int remaining = lineBits;
                uint word = 0;
                for (; remaining >= 8; remaining -= 8)
                {
                    word |= file[src++];
                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= (byte)(word >> bitOffset);
                    }

                    dst++;
                    word <<= 8;
                }

                if (remaining > 0)
                {
                    word |= file[src++] & (0xFF00U >> remaining);
                }

                if ((uint)dst < (uint)pixels.Length)
                {
                    pixels[dst] |= (byte)(word >> bitOffset);
                }

                if (bitOffset + remaining > 8)
                {
                    dst++;
                    word <<= 8;
                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= (byte)(word >> bitOffset);
                    }
                }
            }
        }

        return FontError.None;
    }

    // tt_sbit_decoder_load_bit_aligned.
    private static FontError LoadBitAligned(
        ReadOnlySpan<byte> file,
        long cursor,
        long limit,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        int xPos,
        int yPos)
    {
        FontGlyphBitmap bitmap = decoder.Bitmap;
        int bitWidth = bitmap.Width;
        int bitHeight = bitmap.Rows;
        int pitch = bitmap.Pitch;
        int width = metrics.Width;
        int height = metrics.Height;
        int lineBits = width * decoder.BitDepth;
        if (xPos < 0 || (uint)(xPos + width) > (uint)bitWidth
            || yPos < 0 || (uint)(yPos + height) > (uint)bitHeight)
        {
            return FontError.InvalidFileFormat;
        }

        long totalBytes = (((long)lineBits * height) + 7) >> 3;
        if (cursor + totalBytes > limit)
        {
            return FontError.InvalidFileFormat;
        }

        if (lineBits == 0 || height == 0)
        {
            return FontError.None;
        }

        Span<byte> pixels = bitmap.PixelSpan();
        int line = (yPos * pitch) + (xPos >> 3);
        int bitOffset = xPos & 7;
        int src = (int)cursor;
        int srcLimit = (int)limit;
        ushort register = 0;
        int bufferedBits = 0;

        for (int row = height; row > 0; row--, line += pitch)
        {
            int dst = line;
            int remaining = lineBits;
            if (bitOffset != 0)
            {
                int first = lineBits < 8 - bitOffset ? lineBits : 8 - bitOffset;
                if (row == height)
                {
                    register = file[src++];
                    bufferedBits = bitOffset;
                }
                else if (bufferedBits < first)
                {
                    if (src < srcLimit)
                    {
                        register |= file[src++];
                    }

                    bufferedBits += 8 - first;
                }
                else
                {
                    register >>= 8;
                    bufferedBits -= first;
                }

                uint mask = (~(0xFFU << first)) << (8 - first - bitOffset);
                if ((uint)dst < (uint)pixels.Length)
                {
                    pixels[dst] |= (byte)(((register >> bufferedBits) & 0xFF) & mask);
                }

                dst++;
                register <<= 8;
                remaining = lineBits - first;
            }

            for (; remaining >= 8; remaining -= 8)
            {
                register |= file[src++];
                if ((uint)dst < (uint)pixels.Length)
                {
                    pixels[dst] |= (byte)((register >> bufferedBits) & 0xFF);
                }

                dst++;
                register <<= 8;
            }

            if (remaining > 0)
            {
                if (bufferedBits < remaining)
                {
                    if (src < srcLimit)
                    {
                        register |= file[src++];
                    }

                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= (byte)(((register >> bufferedBits) & 0xFF) & (0xFF00U >> remaining));
                    }

                    bufferedBits += 8 - remaining;
                    register <<= 8;
                }
                else
                {
                    if ((uint)dst < (uint)pixels.Length)
                    {
                        pixels[dst] |= (byte)(((register >> bufferedBits) & 0xFF) & (0xFF00U >> remaining));
                    }

                    bufferedBits -= remaining;
                }
            }
        }

        return FontError.None;
    }

    // tt_sbit_decoder_load_compound.
    private static FontError LoadCompound(
        ReadOnlySpan<byte> file,
        long cursor,
        long limit,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        int xPos,
        int yPos,
        int recurseCount)
    {
        sbyte horiBearingX = unchecked((sbyte)metrics.HoriBearingX);
        sbyte horiBearingY = unchecked((sbyte)metrics.HoriBearingY);
        byte horiAdvance = unchecked((byte)metrics.HoriAdvance);
        sbyte vertBearingX = unchecked((sbyte)metrics.VertBearingX);
        sbyte vertBearingY = unchecked((sbyte)metrics.VertBearingY);
        byte vertAdvance = unchecked((byte)metrics.VertAdvance);

        if (cursor + 2 > limit)
        {
            return FontError.InvalidFileFormat;
        }

        ushort componentCount = BigEndian.UInt16(file, (int)cursor);
        cursor += 2;
        if (cursor + (4L * componentCount) > limit)
        {
            return FontError.InvalidFileFormat;
        }

        FontError error = FontError.None;
        for (int i = 0; i < componentCount; i++)
        {
            uint componentGlyph = BigEndian.UInt16(file, (int)cursor);
            sbyte dx = unchecked((sbyte)file[(int)cursor + 2]);
            sbyte dy = unchecked((sbyte)file[(int)cursor + 3]);
            cursor += 4;
            error = LoadEblcImage(file, ref decoder, ref metrics, componentGlyph, xPos + dx, yPos + dy,
                recurseCount + 1);
            if (error != FontError.None)
            {
                break;
            }
        }

        metrics.HoriBearingX = horiBearingX;
        metrics.HoriBearingY = horiBearingY;
        metrics.HoriAdvance = horiAdvance;
        metrics.VertBearingX = vertBearingX;
        metrics.VertBearingY = vertBearingY;
        metrics.VertAdvance = vertAdvance;
        metrics.Width = unchecked((byte)decoder.Bitmap.Width);
        metrics.Height = unchecked((byte)decoder.Bitmap.Rows);
        return error;
    }

    // tt_sbit_decoder_load_png.
    private static FontError LoadEblcPng(
        ReadOnlySpan<byte> file,
        long cursor,
        long limit,
        ref EblcDecoder decoder,
        ref SbitMetrics metrics,
        int xPos,
        int yPos)
    {
        if (limit - cursor < 4)
        {
            return FontError.InvalidFileFormat;
        }

        uint pngLength = BigEndian.UInt32(file, (int)cursor);
        cursor += 4;
        if ((ulong)(limit - cursor) < pngLength)
        {
            return FontError.InvalidFileFormat;
        }

        ReadOnlySpan<byte> pngData = file.Slice((int)cursor, (int)pngLength);
        return LoadSbitPng(
            decoder.Bitmap, xPos, yPos, decoder.BitDepth, ref metrics, pngData, populateMapAndMetrics: false);
    }

    // tt_face_load_sbix_image.
    private FontError LoadSbixGlyph(
        ReadOnlySpan<byte> file,
        int rawStrikeIndex,
        uint glyph,
        int glyphCount,
        FontStrikeMetrics sizeMetrics,
        MetricsTable horizontalMetrics,
        FontGlyphBitmap bitmap,
        ref SbitMetrics metrics)
    {
        metrics.Width = 0;
        metrics.Height = 0;
        long entryAt = _tableOffset + TableHeaderLength + ((long)rawStrikeIndex * SbixStrikeEntryLength);
        if (!BigEndian.Fits(file.Length, entryAt, SbixStrikeEntryLength))
        {
            return FontError.InvalidFileFormat;
        }

        uint strikeOffset = BigEndian.UInt32(file, (int)entryAt);
        int recurseDepth = 0;
        bool flipped = false;
        short originOffsetX;
        short originOffsetY;
        FontError error;

        while (true)
        {
            if (glyph > (uint)glyphCount)
            {
                return FontError.InvalidArgument;
            }

            if (strikeOffset >= (ulong)_dataLength
                || (ulong)_dataLength - strikeOffset < 4UL + (glyph * 4UL) + 8UL)
            {
                return FontError.InvalidFileFormat;
            }

            long offsetAt = _dataOffset + strikeOffset + 4L + (glyph * 4L);
            if (!BigEndian.Fits(file.Length, offsetAt, 8))
            {
                return FontError.Truncated;
            }

            uint glyphStart = BigEndian.UInt32(file, (int)offsetAt);
            uint glyphEnd = BigEndian.UInt32(file, (int)offsetAt + 4);
            if (glyphStart == glyphEnd)
            {
                return FontError.MissingBitmap;
            }

            if (glyphStart > glyphEnd || glyphEnd - glyphStart < 8
                || (ulong)_dataLength - strikeOffset < glyphEnd)
            {
                return FontError.InvalidFileFormat;
            }

            long recordAt = _dataOffset + strikeOffset + glyphStart;
            int recordLength = (int)(glyphEnd - glyphStart);
            if (!BigEndian.Fits(file.Length, recordAt, recordLength))
            {
                return FontError.Truncated;
            }

            originOffsetX = BigEndian.Int16(file, (int)recordAt);
            originOffsetY = BigEndian.Int16(file, (int)recordAt + 2);
            uint graphicType = BigEndian.UInt32(file, (int)recordAt + 4);

            if (graphicType == TagFlip)
            {
                flipped = !flipped;
                graphicType = TagDupe;
            }

            if (graphicType == TagDupe)
            {
                if (recurseDepth++ < MaxSbixDepth && recordLength >= 10)
                {
                    glyph = BigEndian.UInt16(file, (int)recordAt + 8);
                    continue;
                }

                return FontError.InvalidFileFormat;
            }

            if (graphicType == TagPng)
            {
                ReadOnlySpan<byte> pngData = file.Slice((int)recordAt + 8, recordLength - 8);
                error = LoadSbitPng(bitmap, 0, 0, 32, ref metrics, pngData, populateMapAndMetrics: true);
                if (flipped && error == FontError.None)
                {
                    FlipHorizontalBgra(bitmap.PixelSpan(), bitmap.Width, bitmap.Rows);
                }

                break;
            }

            if (graphicType is TagJpg or TagTiff or TagRgbl)
            {
                return FontError.UnknownFileFormat;
            }

            return FontError.NotSupported;
        }

        if (error != FontError.None)
        {
            return error;
        }

        horizontalMetrics.Get(file, glyph, out _, out ushort horiAdvance);
        metrics.HoriBearingX = originOffsetX;
        metrics.VertBearingX = originOffsetX;
        metrics.HoriBearingY = unchecked((short)(originOffsetY + metrics.Height));
        metrics.VertBearingY = originOffsetY;
        metrics.HoriAdvance = unchecked((ushort)((uint)horiAdvance * sizeMetrics.XPpem / _headUnitsPerEm));

        ushort vertAdvance;
        if (_hasVertical)
        {
            _verticalMetrics.Get(file, glyph, out _, out vertAdvance);
        }
        else if (_hasOs2)
        {
            vertAdvance = unchecked((ushort)Math.Abs(_typoAscender - _typoDescender));
        }
        else
        {
            vertAdvance = unchecked((ushort)Math.Abs(_horizontal.Ascender - _horizontal.Descender));
        }

        metrics.VertAdvance = unchecked((ushort)((uint)vertAdvance * sizeMetrics.XPpem / _headUnitsPerEm));
        return FontError.None;
    }

    // Load_SBit_Png in sfnt/pngshim.c, decoding with CushtyUI.Imaging.Codecs and premultiplying RGBA -> BGRA.
    private static FontError LoadSbitPng(
        FontGlyphBitmap bitmap,
        int xOffset,
        int yOffset,
        int bitDepth,
        ref SbitMetrics metrics,
        ReadOnlySpan<byte> pngData,
        bool populateMapAndMetrics)
    {
        if (xOffset < 0 || yOffset < 0)
        {
            return FontError.InvalidArgument;
        }

        if (!populateMapAndMetrics
            && ((uint)xOffset + metrics.Width > (uint)bitmap.Width
                || (uint)yOffset + metrics.Height > (uint)bitmap.Rows
                || bitDepth != 32
                || bitmap.PixelMode != FontPixelMode.Bgra))
        {
            return FontError.InvalidArgument;
        }

        if (!ImageCodec.TryReadPngHeader(pngData, out long pngWidth, out long pngHeight))
        {
            return FontError.InvalidFileFormat;
        }

        if (!populateMapAndMetrics && (pngWidth != metrics.Width || pngHeight != metrics.Height))
        {
            return FontError.None;
        }

        if (populateMapAndMetrics && (pngWidth > MaxPngDimension || pngHeight > MaxPngDimension))
        {
            return FontError.ArrayTooLarge;
        }

        if (!ImageCodec.TryDecodePng(
            pngData, MaxPngPixels, ref bitmap.ScratchBuffer, out int decodedWidth, out int decodedHeight, out _))
        {
            return FontError.InvalidFileFormat;
        }

        if (populateMapAndMetrics)
        {
            metrics.Width = (ushort)decodedWidth;
            metrics.Height = (ushort)decodedHeight;
            bitmap.Width = decodedWidth;
            bitmap.Rows = decodedHeight;
            bitmap.PixelMode = FontPixelMode.Bgra;
            bitmap.Pitch = decodedWidth * 4;
            bitmap.NumGrays = 256;
            bitmap.ReservePixels(decodedHeight * bitmap.Pitch, clear: false);
        }

        ReadOnlySpan<byte> src = bitmap.ScratchBuffer;
        Span<byte> dst = bitmap.PixelSpan();
        int pitch = bitmap.Pitch;
        for (int y = 0; y < decodedHeight; y++)
        {
            int srcRow = y * decodedWidth * 4;
            int dstRow = ((yOffset + y) * pitch) + (xOffset * 4);
            for (int x = 0; x < decodedWidth; x++)
            {
                int srcAt = srcRow + (x * 4);
                int dstAt = dstRow + (x * 4);
                uint alpha = src[srcAt + 3];
                if (alpha == 0)
                {
                    dst[dstAt] = 0;
                    dst[dstAt + 1] = 0;
                    dst[dstAt + 2] = 0;
                    dst[dstAt + 3] = 0;
                }
                else if (alpha == 255)
                {
                    dst[dstAt] = src[srcAt + 2];
                    dst[dstAt + 1] = src[srcAt + 1];
                    dst[dstAt + 2] = src[srcAt];
                    dst[dstAt + 3] = 255;
                }
                else
                {
                    dst[dstAt] = MultiplyAlpha(alpha, src[srcAt + 2]);
                    dst[dstAt + 1] = MultiplyAlpha(alpha, src[srcAt + 1]);
                    dst[dstAt + 2] = MultiplyAlpha(alpha, src[srcAt]);
                    dst[dstAt + 3] = (byte)alpha;
                }
            }
        }

        return FontError.None;
    }

    // multiply_alpha in sfnt/pngshim.c.
    private static byte MultiplyAlpha(uint alpha, uint color)
    {
        uint temp = (alpha * color) + 0x80;
        return (byte)((temp + (temp >> 8)) >> 8);
    }

    private static void FlipHorizontalBgra(Span<byte> pixels, int width, int rows)
    {
        int rowBytes = width * 4;
        for (int y = 0; y < rows; y++)
        {
            int rowStart = y * rowBytes;
            int left = 0;
            int right = width - 1;
            while (left < right)
            {
                int leftAt = rowStart + (left * 4);
                int rightAt = rowStart + (right * 4);
                for (int channel = 0; channel < 4; channel++)
                {
                    (pixels[leftAt + channel], pixels[rightAt + channel]) =
                        (pixels[rightAt + channel], pixels[leftAt + channel]);
                }

                left++;
                right--;
            }
        }
    }

    // load_truetype_glyph(..., header_only: true) + tt_get_metrics.
    private void ReadGlyphHeaderMetrics(
        ReadOnlySpan<byte> file,
        uint glyph,
        MetricsTable horizontalMetrics,
        GlyphLocations locations,
        out short contourCount,
        out short yMin,
        out short leftBearing,
        out ushort linearHori,
        out ushort linearVert)
    {
        contourCount = 0;
        yMin = 0;
        short yMax = 0;
        long offset = locations.Get(file, glyph, out long length);
        if (length > 0 && locations.GlyphsOffset != 0)
        {
            long at = locations.GlyphsOffset + offset;
            if (length >= 10 && BigEndian.Fits(file.Length, at, 10))
            {
                contourCount = BigEndian.Int16(file, (int)at);
                if (contourCount != 0)
                {
                    yMin = BigEndian.Int16(file, (int)at + 4);
                    yMax = BigEndian.Int16(file, (int)at + 8);
                }
            }
        }

        horizontalMetrics.Get(file, glyph, out leftBearing, out linearHori);
        GetVerticalMetrics(file, glyph, yMax, out _, out linearVert);
    }

    // TT_Get_VMetrics in truetype/ttgload.c.
    private void GetVerticalMetrics(
        ReadOnlySpan<byte> file, uint glyph, short yMax, out short topBearing, out ushort advanceHeight)
    {
        if (_hasVertical)
        {
            _verticalMetrics.Get(file, glyph, out topBearing, out advanceHeight);
        }
        else if (_hasOs2)
        {
            topBearing = unchecked((short)(_typoAscender - yMax));
            advanceHeight = unchecked((ushort)Math.Abs(_typoAscender - _typoDescender));
        }
        else
        {
            topBearing = unchecked((short)(_horizontal.Ascender - yMax));
            advanceHeight = unchecked((ushort)Math.Abs(_horizontal.Ascender - _horizontal.Descender));
        }
    }

    private struct EblcDecoder
    {
        public long TableOffset;
        public long TableLimit;
        public long DataOffset;
        public long DataLength;
        public uint StrikeIndexArray;
        public uint StrikeIndexCount;
        public byte BitDepth;
        public bool MetricsLoaded;
        public bool BitmapAllocated;
        public FontGlyphBitmap Bitmap;
    }

    private struct SbitMetrics
    {
        public ushort Height;
        public ushort Width;
        public short HoriBearingX;
        public short HoriBearingY;
        public ushort HoriAdvance;
        public short VertBearingX;
        public short VertBearingY;
        public ushort VertAdvance;
    }
}
