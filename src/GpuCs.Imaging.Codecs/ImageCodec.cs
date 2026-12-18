namespace GpuCs.Imaging.Codecs;

/// <summary>A decoded image: straight (not premultiplied) alpha RGBA, 8 bits a channel, rows top to bottom.</summary>
public readonly record struct DecodedImage(int Width, int Height, byte[] Rgba);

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

        return TgaDecoder.Matches(data) ? ImageFormat.Tga : ImageFormat.Unknown;
    }

    /// <summary>
    /// Decodes <paramref name="data"/>. False, with <paramref name="error"/>, when it is not a format decoded
    /// here, is damaged, or states more than <paramref name="maxPixels"/> pixels: that is checked before
    /// anything is allocated for them.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, long maxPixels, out DecodedImage image, out string? error)
    {
        image = default;
        error = null;
        try
        {
            switch (Identify(data))
            {
                case ImageFormat.Png:
                    image = PngDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.Gif:
                    image = GifDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.Bmp:
                    image = BmpDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.Qoi:
                    image = QoiDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.Tga:
                    image = TgaDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.Jpeg:
                    image = JpegDecoder.Decode(data, maxPixels);
                    return true;

                case ImageFormat.WebP:
                    image = WebpDecoder.Decode(data, maxPixels);
                    return true;

                default:
                    error = "Not an image format that is decoded here.";
                    return false;
            }
        }
        catch (InvalidDataException refused)
        {
            error = refused.Message;
            return false;
        }
    }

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
