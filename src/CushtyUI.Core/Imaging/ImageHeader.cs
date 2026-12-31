using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace CushtyUI.Imaging;

/// <summary>
/// An image's size read from its header, before anything decodes it, so a file that states a size past
/// <see cref="MaxPixels"/> is refused before a decoder asks for the memory: a 20,000 px PNG square compresses to
/// a few kB and would decode to 1.6 GB, and <c>&lt;svg width="100000" height="100000"&gt;</c> asks for a
/// 40 GB raster. Reads PNG, JPEG, GIF, WebP, BMP, QOI, DDS and SVG, the formats CushtyUI decodes but TGA.
/// </summary>
public static class ImageHeader
{
    /// <summary>
    /// 64 million pixels, 256 MB of RGBA, a 8,192 px square: past this an image is refused, w * h * 4 being past
    /// an int's reach long before a picture anyone shows.
    /// </summary>
    public const long MaxPixels = 1L << 26;

    // CSS's pixels an inch, which an SVG's units go by.
    private const double Dpi = 96;

    /// <summary>
    /// The width and height <paramref name="data"/>'s header states, an SVG's in px at 96 dpi rounded up.
    /// False when the format isn't one of those read or the header is cut short, and for an SVG that states
    /// neither its size nor a viewBox, which <see cref="SvgDecoder"/> sizes by its drawing.
    /// </summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        (width, height) = (0, 0);
        if (TryReadRasterSize(data, out width, out height))
        {
            return true;
        }

        if (!IsSvg(data) || !TryReadSvgSize(data, out double svgWidth, out double svgHeight))
        {
            return false;
        }

        // Past a long's reach, or not a number: as large as a size can say.
        width = svgWidth < long.MaxValue ? (long)Math.Ceiling(svgWidth) : long.MaxValue;
        height = svgHeight < long.MaxValue ? (long)Math.Ceiling(svgHeight) : long.MaxValue;
        return true;
    }

    /// <summary>Whether a size is past what an image is let be, and if so the error that says so.</summary>
    public static bool TooLarge(long width, long height, out string? error)
    {
        bool large = width > MaxPixels || height > MaxPixels || width * height > MaxPixels;
        error = large ? $"{width}x{height} is larger than an image is let be" : null;
        return large;
    }

    /// <summary>
    /// Whether <paramref name="data"/> is SVG: no raster signature, and <c>&lt;svg</c> in
    /// its first 4,095 bytes before any zero byte.
    /// </summary>
    public static bool IsSvg(ReadOnlySpan<byte> data)
    {
        if (Raster(data) != Format.None)
        {
            return false;
        }

        ReadOnlySpan<byte> head = data[..Math.Min(data.Length, 4095)];
        int zero = head.IndexOf((byte)0);
        if (zero >= 0)
        {
            head = head[..zero];
        }

        return head.IndexOf("<svg"u8) >= 0;
    }

    private enum Format { None, Png, Jpeg, Gif, WebP, Bmp, Qoi, Dds }

    private static Format Raster(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Format.Png;
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Format.Jpeg;
        }

        if (data.StartsWith("GIF8"u8))
        {
            return Format.Gif;
        }

        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            return Format.WebP;
        }

        if (data.StartsWith("BM"u8))
        {
            return Format.Bmp;
        }

        if (data.StartsWith("DDS "u8))
        {
            return Format.Dds;
        }

        return data.StartsWith("qoif"u8) ? Format.Qoi : Format.None;
    }

    private static bool TryReadRasterSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        (width, height) = (0, 0);
        switch (Raster(data))
        {
            case Format.Dds when data.Length >= 20:
                width = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
                height = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
                return true;
            case Format.Png when data.Length >= 24:
                width = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
                height = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
                return true;
            case Format.Gif when data.Length >= 10:
                width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
                height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
                return true;
            case Format.Qoi when data.Length >= 12:
                width = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                height = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
                return true;
            case Format.Bmp:
                return TryReadBmpSize(data, out width, out height);
            case Format.WebP:
                return TryReadWebPSize(data, out width, out height);
            case Format.Jpeg:
                return TryReadJpegSize(data, out width, out height);
            default:
                return false;
        }
    }

    private static bool TryReadBmpSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        (width, height) = (0, 0);
        if (data.Length < 26)
        {
            return false;
        }

        // An OS/2 header of 12 bytes gives 16-bit sizes; every later one 32-bit, the height negative top-down.
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        if (header == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(data[20..]);
            return true;
        }

        width = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[18..]));
        height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..]));
        return true;
    }

    private static bool TryReadWebPSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        (width, height) = (0, 0);
        if (data.Length < 30)
        {
            return false;
        }

        ReadOnlySpan<byte> chunk = data[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
            return true;
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            width = 1 + (bits & 0x3FFF);
            height = 1 + ((bits >> 14) & 0x3FFF);
            return true;
        }

        if (chunk.SequenceEqual("VP8 "u8))
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF;
            height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF;
            return true;
        }

        return false;
    }

    // The first start-of-frame marker's size, walking the segments before it.
    private static bool TryReadJpegSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        (width, height) = (0, 0);
        int at = 2;
        while (at + 4 <= data.Length)
        {
            if (data[at] != 0xFF)
            {
                return false;
            }

            byte marker = data[at + 1];
            if (marker == 0xFF)
            {
                at++; // fill byte
                continue;
            }

            bool standalone = marker is 0x01 or (>= 0xD0 and <= 0xD9);
            if (standalone)
            {
                at += 2;
                continue;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            bool frame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
            if (frame)
            {
                if (at + 9 > data.Length)
                {
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]);
                return true;
            }

            at += 2 + length;
        }

        return false;
    }

    // The root <svg>'s width and height as SvgDecoder takes them: each from its attribute in absolute units, else
    // from the viewBox.
    private static bool TryReadSvgSize(ReadOnlySpan<byte> data, out double width, out double height)
    {
        (width, height) = (0, 0);
        int open = data.IndexOf("<svg"u8);
        int close = open < 0 ? -1 : data[open..].IndexOf((byte)'>');
        if (close < 0)
        {
            return false;
        }

        string tag = Encoding.UTF8.GetString(data.Slice(open + 4, close - 4));
        double viewWidth = 0;
        double viewHeight = 0;
        string? viewBox = Attribute(tag, "viewBox");
        if (viewBox != null)
        {
            int at = 0, count = 0;
            double last = 0, beforeLast = 0;
            while (SvgDecoder.NextNumber(viewBox, ref at) is { Length: > 0 } part)
            {
                (beforeLast, last) = (last, Parse(part));
                count++;
            }

            if (count == 4)
            {
                (viewWidth, viewHeight) = (beforeLast, last);
            }
        }

        width = Length(Attribute(tag, "width"));
        height = Length(Attribute(tag, "height"));
        width = width > 0 ? width : viewWidth;
        height = height > 0 ? height : viewHeight;
        return width > 0 && height > 0;
    }

    // An attribute's value in a tag, the name standing alone: width="600", height = '400'.
    private static string? Attribute(string tag, string name)
    {
        int from = 0;
        while (true)
        {
            int at = tag.IndexOf(name, from, StringComparison.Ordinal);
            if (at < 0)
            {
                return null;
            }

            from = at + name.Length;
            bool alone = at == 0 || char.IsWhiteSpace(tag[at - 1]);
            int equals = from;
            while (equals < tag.Length && char.IsWhiteSpace(tag[equals]))
            {
                equals++;
            }

            if (!alone || equals >= tag.Length || tag[equals] != '=')
            {
                continue;
            }

            int quote = equals + 1;
            while (quote < tag.Length && char.IsWhiteSpace(tag[quote]))
            {
                quote++;
            }

            if (quote >= tag.Length || (tag[quote] != '"' && tag[quote] != '\''))
            {
                return null;
            }

            int end = tag.IndexOf(tag[quote], quote + 1);
            return end < 0 ? null : tag[(quote + 1)..end];
        }
    }

    // A length in px at 96 dpi; 0 for none, a percentage or a size by the font, where the viewBox says
    // instead.
    private static double Length(string? value)
    {
        if (value == null)
        {
            return 0;
        }

        string text = value.Trim();
        (string unit, double scale) = text switch
        {
            _ when text.EndsWith("px", StringComparison.Ordinal) => ("px", 1.0),
            _ when text.EndsWith("pt", StringComparison.Ordinal) => ("pt", Dpi / 72),
            _ when text.EndsWith("pc", StringComparison.Ordinal) => ("pc", Dpi / 6),
            _ when text.EndsWith("mm", StringComparison.Ordinal) => ("mm", Dpi / 25.4),
            _ when text.EndsWith("cm", StringComparison.Ordinal) => ("cm", Dpi / 2.54),
            _ when text.EndsWith("in", StringComparison.Ordinal) => ("in", Dpi),
            _ => ("", 1.0),
        };
        double number = Parse(text.AsSpan()[..^unit.Length]);
        return number * scale;
    }

    // A number, 0 when it isn't one; one too large to hold is infinite.
    private static double Parse(ReadOnlySpan<char> text)
    {
        bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
        return parsed && !double.IsNaN(number) ? number : 0;
    }
}
