using System.Buffers.Binary;

namespace CushtyUI.Text.Fonts.Tables;

/// <summary>
/// The big-endian numbers a font file is made of. Each read is of bytes the caller has checked are there, with
/// <see cref="Fits"/>, so a span's own bounds check is the last word and a damaged file can't read past its end.
/// </summary>
internal static class BigEndian
{
    public static ushort UInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

    public static short Int16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16BigEndian(data[at..]);

    public static uint UInt24(ReadOnlySpan<byte> data, int at)
    {
        return ((uint)data[at] << 16) | ((uint)data[at + 1] << 8) | data[at + 2];
    }

    public static uint UInt32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data[at..]);

    public static int Int32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32BigEndian(data[at..]);

    /// <summary>Whether <paramref name="count"/> bytes from <paramref name="at"/> lie within a length.</summary>
    public static bool Fits(long length, long at, long count)
    {
        return at >= 0 && count >= 0 && at <= length && count <= length - at;
    }
}

/// <summary>The four-letter names of the tables and containers read, as the 32-bit numbers a file stores.</summary>
internal static class SfntTag
{
    public const uint Head = 0x68656164;
    public const uint AppleBitmapHead = 0x62686564;
    public const uint HorizontalHeader = 0x68686561;
    public const uint HorizontalMetrics = 0x686D7478;
    public const uint VerticalHeader = 0x76686561;
    public const uint VerticalMetrics = 0x766D7478;
    public const uint MaximumProfile = 0x6D617870;
    public const uint Os2 = 0x4F532F32;
    public const uint Name = 0x6E616D65;
    public const uint Post = 0x706F7374;
    public const uint CharacterMap = 0x636D6170;
    public const uint Locations = 0x6C6F6361;
    public const uint Glyphs = 0x676C7966;
    public const uint Cff = 0x43464620;
    public const uint Cff2 = 0x43464632;
    public const uint ColorBitmapLocations = 0x43424C43;
    public const uint ColorBitmapData = 0x43424454;
    public const uint BitmapLocations = 0x45424C43;
    public const uint BitmapData = 0x45424454;
    public const uint AppleBitmapLocations = 0x626C6F63;
    public const uint AppleBitmapData = 0x62646174;
    public const uint StandardBitmapGraphics = 0x73626978;
    public const uint Kerning = 0x6B65726E;
    public const uint Color = 0x434F4C52;
    public const uint ColorPalettes = 0x4350414C;
    public const uint Svg = 0x53564720;
    public const uint FontVariations = 0x66766172;
    public const uint AxisVariations = 0x61766172;
    public const uint GlyphVariations = 0x67766172;
    public const uint HorizontalMetricsVariations = 0x48564152;
    public const uint MetricsVariations = 0x4D564152;
    public const uint Sing = 0x53494E47;
    public const uint Meta = 0x4D455441;
    public const uint ControlValues = 0x63767420;
    public const uint FontProgram = 0x6670676D;
    public const uint ControlValueProgram = 0x70726570;

    public const uint Collection = 0x74746366;
    public const uint OpenTypeCff = 0x4F54544F;
    public const uint TrueType = 0x00010000;
    public const uint TrueTypeWindows31 = 0x00020000;
    public const uint AppleTrueType = 0x74727565;
    public const uint AppleType1 = 0x74797031;
    public const uint AppleKeyboard = 0xA56B6264;
    public const uint AppleLastResort = 0xA56C7374;
    public const uint Woff = 0x774F4646;
    public const uint Woff2 = 0x774F4632;
}
