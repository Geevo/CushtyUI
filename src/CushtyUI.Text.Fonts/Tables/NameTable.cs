namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// The name table: a face's family, style, full and PostScript names. This one is laid out as FreeType's
/// (FreeType License) is where the format leaves a choice of how, so that the names a face gives are the ones
/// FreeType gives: the records whose strings lie outside the table are dropped as FreeType drops them, and of the
/// several records for one name, the English Windows one is taken first, then an English or Roman Macintosh one,
/// then a Unicode-platform one. Where FreeType folds a name to ASCII, this decodes it: UTF-16 for Windows and
/// Unicode records, Mac Roman for Macintosh ones, up to the first NUL.
/// </summary>
internal sealed class NameTable
{
    public const ushort FamilyId = 1;
    public const ushort StyleId = 2;
    public const ushort FullNameId = 4;
    public const ushort PostScriptId = 6;
    public const ushort TypographicFamilyId = 16;
    public const ushort TypographicStyleId = 17;
    public const ushort WwsFamilyId = 21;
    public const ushort WwsStyleId = 22;

    private const int HeaderLength = 6;
    private const int RecordLength = 12;

    // Bytes 0x80 to 0xFF of Mac Roman, the encoding of a Macintosh platform name.
    private const string MacRomanHigh =
        "ÄÅÇÉÑÖÜáàâäãåçéè" +
        "êëíìîïñóòôöõúùûü" +
        "†°¢£§•¶ß®©™´¨≠ÆØ" +
        "∞±≤≥¥µ∂∑∏π∫ªºΩæø" +
        "¿¡¬√ƒ≈∆«»… ÀÃÕŒœ" +
        "–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ" +
        "‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ" +
        "ÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";

    // FreeType's sfnt_ps_map: the bytes a PostScript name may hold, printable ASCII but for % ( ) / < > [ ] { }.
    private static ReadOnlySpan<byte> PostScriptCharacters =>
    [
        0x00, 0x00, 0x00, 0x00, 0xDE, 0x7C, 0xFF, 0xAF, 0xFF, 0xFF, 0xFF, 0xD7, 0xFF, 0xFF, 0xFF, 0x57,
    ];

    private readonly NameRecord[] _records;

    private NameTable(NameRecord[] records)
    {
        _records = records;
    }

    /// <summary>A table with no names, which a face without one, or with one FreeType refuses, has.</summary>
    public static NameTable Empty { get; } = new([]);

    /// <summary>The records kept, in the table's order.</summary>
    public ReadOnlySpan<NameRecord> Records => _records;

    /// <summary>The name table as FreeType's tt_face_load_name keeps it: an empty one where that fails.</summary>
    public static NameTable Read(ReadOnlySpan<byte> file, SfntDirectory directory)
    {
        if (!directory.TryFind(SfntTag.Name, out SfntTable table) || !BigEndian.Fits(file.Length, table.Offset, 6))
        {
            return Empty;
        }

        long position = table.Offset;
        int at = (int)position;
        ushort format = BigEndian.UInt16(file, at);
        int count = BigEndian.UInt16(file, at + 2);
        ushort storageOffset = BigEndian.UInt16(file, at + 4);
        long storageStart = position + HeaderLength + (RecordLength * (long)count);
        long storageLimit = position + table.Length;
        if (storageStart > storageLimit)
        {
            return Empty;
        }

        // Format 1's language tags, which only say here which records to drop.
        int languageTagCount = 0;
        long languageTags = 0;
        if (format == 1)
        {
            if (!BigEndian.Fits(file.Length, storageStart, 2))
            {
                return Empty;
            }

            languageTagCount = BigEndian.UInt16(file, (int)storageStart);
            languageTags = storageStart + 2;
            storageStart += 2 + (4L * languageTagCount);
            if (!BigEndian.Fits(file.Length, languageTags, 4L * languageTagCount))
            {
                return Empty;
            }
        }

        long records = position + HeaderLength;
        if (!BigEndian.Fits(file.Length, records, RecordLength * (long)count))
        {
            return Empty;
        }

        var kept = new NameRecord[count];
        int valid = 0;
        for (int i = 0; i < count; i++)
        {
            int record = (int)records + (i * RecordLength);
            ushort platform = BigEndian.UInt16(file, record);
            ushort encoding = BigEndian.UInt16(file, record + 2);
            ushort language = BigEndian.UInt16(file, record + 4);
            ushort nameId = BigEndian.UInt16(file, record + 6);
            ushort length = BigEndian.UInt16(file, record + 8);
            long offset = BigEndian.UInt16(file, record + 10) + position + storageOffset;
            if (length == 0 || offset < storageStart || offset + length > storageLimit)
            {
                continue;
            }

            if (format == 1 && language >= 0x8000)
            {
                int tag = language - 0x8000;
                if (tag >= languageTagCount
                    || !LanguageTagValid(file, languageTags + (4L * tag), position + storageOffset, storageStart,
                        storageLimit))
                {
                    continue;
                }
            }

            kept[valid++] = new NameRecord(platform, encoding, language, nameId, offset, length);
        }

        return new NameTable(valid == count ? kept : kept[..valid]);
    }

    /// <summary>
    /// The name with this id, chosen among its records as FreeType's tt_face_get_name chooses, or null when it has
    /// none. An empty string is a name.
    /// </summary>
    public string? Get(ReadOnlySpan<byte> file, ushort nameId)
    {
        int apple = -1;
        int appleRoman = -1;
        int appleEnglish = -1;
        int windows = -1;
        int unicode = -1;
        bool english = false;
        for (int i = 0; i < _records.Length; i++)
        {
            NameRecord record = _records[i];
            if (record.NameId != nameId || record.Length == 0)
            {
                continue;
            }

            switch (record.Platform)
            {
                case 0 or 2:
                    unicode = i;
                    break;
                case 1:
                    if (record.Language == 0)
                    {
                        appleEnglish = i;
                    }
                    else if (record.Encoding == 0)
                    {
                        appleRoman = i;
                    }

                    break;
                case 3:
                    if ((windows == -1 || (record.Language & 0x3FF) == 9) && record.Encoding is 0 or 1 or 10)
                    {
                        english = (record.Language & 0x3FF) == 9;
                        windows = i;
                    }

                    break;
                default:
                    break;
            }
        }

        apple = appleEnglish >= 0 ? appleEnglish : appleRoman;
        if (windows >= 0 && !(apple >= 0 && !english))
        {
            return DecodeUtf16(file, _records[windows]);
        }

        if (apple >= 0)
        {
            return DecodeMacRoman(file, _records[apple]);
        }

        return unicode >= 0 ? DecodeUtf16(file, _records[unicode]) : null;
    }

    /// <summary>
    /// Whether a Windows Unicode or Macintosh Roman record has the name, not empty, as FreeType's sfnt_get_name_id
    /// finds one.
    /// </summary>
    public bool Has(ushort nameId)
    {
        foreach (NameRecord record in _records)
        {
            bool windows = record.Platform == 3 && record.Encoding is 0 or 1;
            bool apple = record.Platform == 1 && record.Encoding == 0;
            if (record.NameId == nameId && record.Length > 0 && (windows || apple))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The PostScript name as FreeType's sfnt_get_ps_name finds it for a face that isn't a variation: the
    /// Windows record, else the Macintosh one, with every character a PostScript name can't hold left out, or null.
    /// </summary>
    public string? GetPostScriptName(ReadOnlySpan<byte> file)
    {
        int windows = -1;
        int apple = -1;
        for (int i = 0; i < _records.Length; i++)
        {
            NameRecord record = _records[i];
            if (record.NameId != PostScriptId || record.Length == 0)
            {
                continue;
            }

            if (record.Platform == 3 && record.Encoding is 0 or 1 && (record.Language == 0x409 || windows == -1))
            {
                windows = i;
            }

            if (record.Platform == 1 && record.Encoding == 0 && (record.Language == 0 || apple == -1))
            {
                apple = i;
            }
        }

        string? result = null;
        if (windows != -1)
        {
            result = PostScriptFromUtf16(file, _records[windows]);
        }

        if (result is null && apple != -1)
        {
            result = PostScriptFromBytes(file, _records[apple]);
        }

        return result;
    }

    private static bool LanguageTagValid(
        ReadOnlySpan<byte> file, long tag, long storageBase, long storageStart, long storageLimit)
    {
        long length = BigEndian.UInt16(file, (int)tag);
        long offset = BigEndian.UInt16(file, (int)tag + 2) + storageBase;
        return length != 0 && offset >= storageStart && offset + length <= storageLimit;
    }

    private static string DecodeUtf16(ReadOnlySpan<byte> file, NameRecord record)
    {
        ReadOnlySpan<byte> bytes = file.Slice((int)record.Offset, record.Length);
        int units = bytes.Length / 2;
        int end = 0;
        while (end < units && BigEndian.UInt16(bytes, 2 * end) != 0)
        {
            end++;
        }

        var chars = new char[end];
        for (int i = 0; i < end; i++)
        {
            chars[i] = (char)BigEndian.UInt16(bytes, 2 * i);
        }

        return new string(chars);
    }

    private static string DecodeMacRoman(ReadOnlySpan<byte> file, NameRecord record)
    {
        ReadOnlySpan<byte> bytes = file.Slice((int)record.Offset, record.Length);
        int end = bytes.IndexOf((byte)0);
        if (end < 0)
        {
            end = bytes.Length;
        }

        var chars = new char[end];
        for (int i = 0; i < end; i++)
        {
            byte value = bytes[i];
            chars[i] = value < 0x80 ? (char)value : MacRomanHigh[value - 0x80];
        }

        return new string(chars);
    }

    private static bool IsPostScript(int value)
    {
        return value is >= 0 and < 0x80 && (PostScriptCharacters[value >> 3] & (1 << (value & 7))) != 0;
    }

    private static string? PostScriptFromUtf16(ReadOnlySpan<byte> file, NameRecord record)
    {
        ReadOnlySpan<byte> bytes = file.Slice((int)record.Offset, record.Length);
        var chars = new char[bytes.Length / 2];
        int kept = 0;
        for (int i = 0; i < chars.Length; i++)
        {
            if (bytes[2 * i] == 0 && IsPostScript(bytes[(2 * i) + 1]))
            {
                chars[kept++] = (char)bytes[(2 * i) + 1];
            }
        }

        return kept == 0 ? null : new string(chars, 0, kept);
    }

    private static string? PostScriptFromBytes(ReadOnlySpan<byte> file, NameRecord record)
    {
        ReadOnlySpan<byte> bytes = file.Slice((int)record.Offset, record.Length);
        var chars = new char[bytes.Length];
        int kept = 0;
        foreach (byte value in bytes)
        {
            if (IsPostScript(value))
            {
                chars[kept++] = (char)value;
            }
        }

        return kept == 0 ? null : new string(chars, 0, kept);
    }
}

/// <summary>One name record kept: whose it is and where its string is in the file.</summary>
internal readonly record struct NameRecord(
    ushort Platform, ushort Encoding, ushort Language, ushort NameId, long Offset, ushort Length);
