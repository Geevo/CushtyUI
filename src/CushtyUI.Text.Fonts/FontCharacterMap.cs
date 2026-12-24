namespace CushtyUI.Text.Fonts;

/// <summary>What a cmap subtable's codes are, numbered as FreeType's FT_ENCODING_ tags are.</summary>
public enum FontEncoding : uint
{
    /// <summary>An encoding not named here.</summary>
    None = 0,

    /// <summary>Unicode: the Unicode platform, and Windows' BMP and full repertoire subtables.</summary>
    Unicode = 0x756E6963,

    /// <summary>Windows' symbol subtable.</summary>
    MicrosoftSymbol = 0x73796D62,

    /// <summary>Macintosh Roman.</summary>
    AppleRoman = 0x61726D6E,

    /// <summary>Shift JIS.</summary>
    ShiftJis = 0x736A6973,

    /// <summary>The People's Republic of China's GB 2312.</summary>
    Prc = 0x67622020,

    /// <summary>Big5.</summary>
    Big5 = 0x62696735,

    /// <summary>Korean Wansung.</summary>
    Wansung = 0x77616E73,

    /// <summary>Korean Johab.</summary>
    Johab = 0x6A6F6861,
}

/// <summary>One cmap subtable a face has: its platform and encoding ids, its format and what its codes are.</summary>
public readonly record struct FontCharacterMap(ushort Platform, ushort Encoding, int Format, FontEncoding Kind);
