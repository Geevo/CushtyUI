using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Imaging.Codecs;

/// <summary>A decoded image: straight (not premultiplied) alpha RGBA, 8 bits a channel, rows top to bottom.</summary>
public readonly record struct DecodedImage(int Width, int Height, byte[] Rgba)
{
    internal static void Unpremultiply(Span<byte> pixels)
    {
        if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            // Signed lanes let even baseline x64 convert between integers and floats in one instruction.
            var mask = new Vector<int>(255);
            Span<Vector<int>> groups = MemoryMarshal.Cast<byte, Vector<int>>(pixels);
            foreach (ref Vector<int> group in groups)
            {
                Vector<int> alpha = group >>> 24;
                if (alpha == mask)
                {
                    continue;
                }

                // Alpha zero leaves the colour alone, just as 255 does. Keep the original alpha in the result.
                var divisor = Vector.ConditionalSelect(Vector.Equals(alpha, Vector<int>.Zero), mask, alpha);
                var scale = Vector.ConvertToSingle(divisor);
                var bias = Vector.ConvertToSingle(divisor >> 1);
                var red = Unscale(group & mask, scale, bias);
                var green = Unscale((group >> 8) & mask, scale, bias);
                var blue = Unscale((group >> 16) & mask, scale, bias);
                group = red | (green << 8) | (blue << 16) | (alpha << 24);
            }

            pixels = pixels[(groups.Length * Vector<byte>.Count)..];
        }

        for (int pixel = 0; pixel < pixels.Length; pixel += 4)
        {
            int alpha = pixels[pixel + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }

            for (int channel = pixel; channel < pixel + 3; channel++)
            {
                pixels[channel] = (byte)Math.Min(255, ((pixels[channel] * 255) + (alpha / 2)) / alpha);
            }
        }
    }

    private static Vector<int> Unscale(Vector<int> colour, Vector<float> divisor, Vector<float> bias)
    {
        // The numerator is an exact integer below 65536. A non-integral quotient is at least 1/255 from
        // the next integer, so rounding to float before truncation cannot change the integer result.
        var full = new Vector<float>(255);
        var scaled = ((Vector.ConvertToSingle(colour) * full) + bias) / divisor;
        return Vector.ConvertToInt32Native(Vector.Min(scaled, full));
    }
}

/// <summary>The image formats this library decodes.</summary>
public enum ImageFormat : byte
{
    /// <summary>Not a format decoded here.</summary>
    Unknown,
    Png,
    Gif,
    Bmp,
    Qoi,
    Tga,
    Jpeg,
    WebP,
    /// <summary>A 2D DirectDraw Surface with BC1, BC3 or BC7 blocks.</summary>
    Dds,
}

/// <summary>
/// Decodes image files in C#. The bytes are from outside, so a decoder takes nothing they say on trust: a file
/// that isn't what it claims is refused with a reason, never with an exception or a read out of bounds.
/// </summary>
public static class ImageCodec
{
    /// <summary>
    /// Which format <paramref name="data"/> is, by how it starts. TGA has no signature and is known last, by a
    /// header in which every field is one the format allows.
    /// </summary>
    public static ImageFormat Identify(ReadOnlySpan<byte> data)
    {
        if (PngDecoder.Matches(data))
        {
            return ImageFormat.Png;
        }

        if (GifDecoder.Matches(data))
        {
            return ImageFormat.Gif;
        }

        if (BmpDecoder.Matches(data))
        {
            return ImageFormat.Bmp;
        }

        if (QoiDecoder.Matches(data))
        {
            return ImageFormat.Qoi;
        }

        if (JpegDecoder.Matches(data))
        {
            return ImageFormat.Jpeg;
        }

        if (WebpDecoder.Matches(data))
        {
            return ImageFormat.WebP;
        }

        if (data.StartsWith("DDS "u8))
        {
            return ImageFormat.Dds;
        }

        return TgaDecoder.Matches(data) ? ImageFormat.Tga : ImageFormat.Unknown;
    }

    /// <summary>
    /// Whether <paramref name="format"/> is decoded here. PNG always is; each other format unless the app leaves it
    /// out with its feature switch (<c>CushtyUI.Imaging.Codecs.Jpeg</c>, <c>.WebP</c>, <c>.Gif</c>, <c>.Bmp</c>,
    /// <c>.Qoi</c>, <c>.Tga</c>, <c>.Dds</c> set false), which a trimmed executable leaves the decoder out of too.
    /// </summary>
    public static bool Decodes(ImageFormat format) => format switch
    {
        ImageFormat.Png => true,
        ImageFormat.Jpeg => JpegDecoded,
        ImageFormat.WebP => WebPDecoded,
        ImageFormat.Gif => GifDecoded,
        ImageFormat.Bmp => BmpDecoded,
        ImageFormat.Qoi => QoiDecoded,
        ImageFormat.Tga => TgaDecoded,
        ImageFormat.Dds => DdsDecoded,
        _ => false,
    };

    private const string JpegSwitch = "CushtyUI.Imaging.Codecs.Jpeg";
    private const string WebPSwitch = "CushtyUI.Imaging.Codecs.WebP";
    private const string GifSwitch = "CushtyUI.Imaging.Codecs.Gif";
    private const string BmpSwitch = "CushtyUI.Imaging.Codecs.Bmp";
    private const string QoiSwitch = "CushtyUI.Imaging.Codecs.Qoi";
    private const string TgaSwitch = "CushtyUI.Imaging.Codecs.Tga";
    private const string DdsSwitch = "CushtyUI.Imaging.Codecs.Dds";

    [FeatureSwitchDefinition(JpegSwitch)]
    private static bool JpegDecoded => On(JpegSwitch);

    [FeatureSwitchDefinition(WebPSwitch)]
    private static bool WebPDecoded => On(WebPSwitch);

    [FeatureSwitchDefinition(GifSwitch)]
    private static bool GifDecoded => On(GifSwitch);

    [FeatureSwitchDefinition(BmpSwitch)]
    private static bool BmpDecoded => On(BmpSwitch);

    [FeatureSwitchDefinition(QoiSwitch)]
    private static bool QoiDecoded => On(QoiSwitch);

    [FeatureSwitchDefinition(TgaSwitch)]
    private static bool TgaDecoded => On(TgaSwitch);

    /// <summary>The same feature switch guards the RGBA decoder and the direct upload path in Core.</summary>
    [FeatureSwitchDefinition(DdsSwitch)]
    internal static bool DdsDecoded => On(DdsSwitch);

    // A format is on unless its switch says otherwise.
    private static bool On(string name) => !AppContext.TryGetSwitch(name, out bool on) || on;

    /// <summary>
    /// Decodes <paramref name="data"/>. False, with <paramref name="error"/>, when it is not a format decoded
    /// here (<see cref="Decodes"/>), is damaged, or states more than <paramref name="maxPixels"/> pixels: that is
    /// checked before anything is allocated for them.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, long maxPixels, out DecodedImage image, out string? error)
    {
        image = default;
        error = null;
        try
        {
            ImageFormat format = Identify(data);
            if (Decoded(format, data, maxPixels) is { } decoded)
            {
                image = decoded;
                return true;
            }

            error = format == ImageFormat.Unknown
                ? "Not an image format that is decoded here."
                : $"{format} is left out of this app (its {SwitchOf(format)} switch is off).";
            return false;
        }
        catch (InvalidDataException refused)
        {
            error = refused.Message;
            return false;
        }
    }

    // Each decoder is called only under its own switch, so a trimmed app without one has none of its code.
    private static DecodedImage? Decoded(ImageFormat format, ReadOnlySpan<byte> data, long maxPixels)
    {
        if (format == ImageFormat.Png)
        {
            return PngDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Jpeg && JpegDecoded)
        {
            return JpegDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.WebP && WebPDecoded)
        {
            return WebpDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Gif && GifDecoded)
        {
            return GifDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Bmp && BmpDecoded)
        {
            return BmpDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Qoi && QoiDecoded)
        {
            return QoiDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Tga && TgaDecoded)
        {
            return TgaDecoder.Decode(data, maxPixels);
        }

        if (format == ImageFormat.Dds && DdsDecoded)
        {
            var level = DdsLevel.Read(data, maxPixels);
            return new DecodedImage(level.Width, level.Height, level.Decode(level.Blocks(data)));
        }

        return null;
    }

    private static string SwitchOf(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => JpegSwitch,
        ImageFormat.WebP => WebPSwitch,
        ImageFormat.Gif => GifSwitch,
        ImageFormat.Bmp => BmpSwitch,
        ImageFormat.Qoi => QoiSwitch,
        ImageFormat.Dds => DdsSwitch,
        _ => TgaSwitch,
    };

    /// <summary>The size a PNG header states, before anything is decoded.</summary>
    public static bool TryReadPngSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        return PngDecoder.TryReadSize(data, out width, out height);
    }

    /// <summary>
    /// Validates a PNG's signature, IHDR (with CRC) and pre-IDAT chunks, returning its dimensions without
    /// decompressing image data or allocating.
    /// </summary>
    public static bool TryReadPngHeader(ReadOnlySpan<byte> data, out long width, out long height)
    {
        return PngDecoder.TryReadHeader(data, out width, out height);
    }

    /// <summary>
    /// Decodes a PNG from <paramref name="data"/> into <paramref name="rgba"/>, growing the buffer only when it is
    /// too small so repeated decodes allocate nothing. Straight-alpha RGBA, 8 bits a channel, rows top to bottom.
    /// </summary>
    public static bool TryDecodePng(
        ReadOnlySpan<byte> data, long maxPixels, ref byte[] rgba, out int width, out int height, out string? error)
    {
        width = 0;
        height = 0;
        error = null;
        try
        {
            PngDecoder.DecodeInto(data, maxPixels, ref rgba, out width, out height);
            return true;
        }
        catch (InvalidDataException refused)
        {
            error = refused.Message;
            return false;
        }
    }

    /// <summary>Refuses a size past the limit, before a decoder allocates for it.</summary>
    internal static void CheckSize(long width, long height, long maxPixels)
    {
        bool tooLarge = width > maxPixels || height > maxPixels || width * height > maxPixels;
        if (tooLarge)
        {
            throw new InvalidDataException($"{width}x{height} is larger than an image is let be.");
        }
    }
}
