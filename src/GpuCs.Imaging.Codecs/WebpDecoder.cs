using System.Buffers.Binary;

namespace GpuCs.Imaging.Codecs;

/// <summary>
/// WebP (Google's container specification over RIFF): a simple or an extended file, lossless (VP8L) or lossy
/// (VP8) with its alpha plane, and an animation's first frame on the animation's canvas. The lossy planes are
/// turned to RGB as libwebp turns them, so a picture is the same to the last bit as SDL_image gave: chroma
/// brought to full size by its 9-3-3-1 filter, and its fixed-point YUV to RGB.
/// </summary>
internal static class WebpDecoder
{
    private const int RiffHeaderLength = 12;
    private const int ChunkHeaderLength = 8;
    private const uint LossyChunk = 0x20385056; // "VP8 "
    private const uint LosslessChunk = 0x4C385056; // "VP8L"
    private const uint ExtendedChunk = 0x58385056; // "VP8X"
    private const uint AlphaChunk = 0x48504C41; // "ALPH"
    private const uint FrameChunk = 0x464D4E41; // "ANMF"

    // The extended header's flag for an animation.
    private const int AnimationFlag = 0x02;

    // An animation frame's header: where it sits, its size, how long it shows and how it is drawn.
    private const int FrameHeaderLength = 16;

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.Length >= RiffHeaderLength && data.StartsWith("RIFF"u8)
            && data.Slice(8, 4).SequenceEqual("WEBP"u8);
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (!Matches(data))
        {
            throw new InvalidDataException("Not a WebP file.");
        }

        ReadOnlySpan<byte> chunks = data[RiffHeaderLength..];
        bool animated = false;
        int canvasWidth = 0;
        int canvasHeight = 0;
        int position = 0;
        ReadOnlySpan<byte> alpha = default;
        while (TryReadChunk(chunks, ref position, out uint name, out int start, out int length))
        {
            ReadOnlySpan<byte> chunk = chunks.Slice(start, length);
            switch (name)
            {
                case ExtendedChunk when chunk.Length >= 10:
                    animated = (chunk[0] & AnimationFlag) != 0;
                    canvasWidth = 1 + (chunk[4] | (chunk[5] << 8) | (chunk[6] << 16));
                    canvasHeight = 1 + (chunk[7] | (chunk[8] << 8) | (chunk[9] << 16));
                    break;

                case AlphaChunk:
                    alpha = chunk;
                    break;

                case LossyChunk or LosslessChunk when !animated:
                    return DecodeImage(name, chunk, alpha, maxPixels);

                case FrameChunk when animated:
                    ImageCodec.CheckSize(canvasWidth, canvasHeight, maxPixels);
                    return DecodeFirstFrame(chunk, canvasWidth, canvasHeight, maxPixels);
            }
        }

        throw new InvalidDataException("The WebP file holds no image.");
    }

    // Chunks are a four-letter name, a length and that many bytes, padded to an even number. A last chunk that
    // runs past the file's end is read as far as the file goes.
    private static bool TryReadChunk(
        ReadOnlySpan<byte> chunks, ref int position, out uint name, out int start, out int length)
    {
        (name, start, length) = (0, 0, 0);
        if (chunks.Length - position < ChunkHeaderLength)
        {
            return false;
        }

        name = BinaryPrimitives.ReadUInt32LittleEndian(chunks[position..]);
        uint stated = BinaryPrimitives.ReadUInt32LittleEndian(chunks[(position + 4)..]);
        start = position + ChunkHeaderLength;
        length = (int)Math.Min(stated, (uint)(chunks.Length - start));
        position = start + length + (length & 1);
        return true;
    }

    private static DecodedImage DecodeImage(
        uint kind, ReadOnlySpan<byte> image, ReadOnlySpan<byte> alpha, long maxPixels)
    {
        if (kind == LosslessChunk)
        {
            uint[] pixels = WebpLosslessDecoder.Decode(image, maxPixels, out int width, out int height, out bool used);
            byte[] rgba = new byte[width * height * 4];
            for (int index = 0; index < pixels.Length; index++)
            {
                uint pixel = pixels[index];
                rgba[index * 4] = (byte)(pixel >> 16);
                rgba[(index * 4) + 1] = (byte)(pixel >> 8);
                rgba[(index * 4) + 2] = (byte)pixel;

                // A file that says it uses no alpha is opaque, whatever its pixels hold.
                rgba[(index * 4) + 3] = used ? (byte)(pixel >> 24) : (byte)255;
            }

            return new DecodedImage(width, height, rgba);
        }

        YuvImage planes = WebpLossyDecoder.Decode(image, maxPixels);
        byte[] colours = ToRgba(planes);
        if (!alpha.IsEmpty)
        {
            ApplyAlpha(alpha, planes.Width, planes.Height, colours);
        }

        return new DecodedImage(planes.Width, planes.Height, colours);
    }

    // An animation's first frame: decoded, and set on the animation's canvas, which is transparent elsewhere.
    private static DecodedImage DecodeFirstFrame(
        ReadOnlySpan<byte> frame, int canvasWidth, int canvasHeight, long maxPixels)
    {
        if (frame.Length < FrameHeaderLength)
        {
            throw new InvalidDataException("The WebP animation's frame is cut short.");
        }

        int left = 2 * (frame[0] | (frame[1] << 8) | (frame[2] << 16));
        int top = 2 * (frame[3] | (frame[4] << 8) | (frame[5] << 16));
        ReadOnlySpan<byte> chunks = frame[FrameHeaderLength..];
        ReadOnlySpan<byte> alpha = default;
        int position = 0;
        while (TryReadChunk(chunks, ref position, out uint name, out int start, out int length))
        {
            ReadOnlySpan<byte> chunk = chunks.Slice(start, length);
            if (name == AlphaChunk)
            {
                alpha = chunk;
                continue;
            }

            if (name is not (LossyChunk or LosslessChunk))
            {
                continue;
            }

            DecodedImage image = DecodeImage(name, chunk, alpha, maxPixels);
            if (left + image.Width > canvasWidth || top + image.Height > canvasHeight)
            {
                throw new InvalidDataException("The WebP animation's frame is outside its canvas.");
            }

            byte[] canvas = new byte[canvasWidth * canvasHeight * 4];
            for (int row = 0; row < image.Height; row++)
            {
                image.Rgba.AsSpan(row * image.Width * 4, image.Width * 4)
                    .CopyTo(canvas.AsSpan((((top + row) * canvasWidth) + left) * 4));
            }

            return new DecodedImage(canvasWidth, canvasHeight, canvas);
        }

        throw new InvalidDataException("The WebP animation's frame holds no image.");
    }

    // Alpha -----------------------------------------------------------------------------------------

    // The alpha plane: a byte saying how it is stored, then the values raw or as a lossless image whose green
    // is the alpha, each row perhaps filtered against the pixels before it.
    private static void ApplyAlpha(ReadOnlySpan<byte> chunk, int width, int height, byte[] rgba)
    {
        const int Raw = 0;
        const int Lossless = 1;
        if (chunk.Length <= 1)
        {
            return;
        }

        int method = chunk[0] & 3;
        int filter = (chunk[0] >> 2) & 3;
        int reserved = chunk[0] >> 6;
        ReadOnlySpan<byte> stored = chunk[1..];
        byte[] values = new byte[width * height];
        if (method == Raw && reserved == 0)
        {
            if (stored.Length < values.Length)
            {
                throw new InvalidDataException("The WebP image's alpha plane is cut short.");
            }

            stored[..values.Length].CopyTo(values);
        }
        else if (method == Lossless && reserved == 0)
        {
            uint[] pixels = WebpLosslessDecoder.DecodeHeaderless(stored, width, height);
            for (int index = 0; index < values.Length; index++)
            {
                values[index] = (byte)(pixels[index] >> 8);
            }
        }
        else
        {
            throw new InvalidDataException("The WebP image's alpha plane is stored in a way that isn't known.");
        }

        Unfilter(values, width, height, filter);
        for (int index = 0; index < values.Length; index++)
        {
            rgba[(index * 4) + 3] = values[index];
        }
    }

    // Each value was sent as its difference from a prediction: the value to the left, the one above, or left
    // plus above less the corner. The first row is always predicted from the left, starting from nothing.
    private static void Unfilter(byte[] values, int width, int height, int filter)
    {
        const int None = 0;
        const int Horizontal = 1;
        const int Vertical = 2;
        if (filter == None)
        {
            return;
        }

        for (int y = 0; y < height; y++)
        {
            Span<byte> row = values.AsSpan(y * width, width);
            if (y == 0 || filter == Horizontal)
            {
                byte predicted = y == 0 ? (byte)0 : values[(y - 1) * width];
                for (int x = 0; x < width; x++)
                {
                    predicted = (byte)(predicted + row[x]);
                    row[x] = predicted;
                }

                continue;
            }

            ReadOnlySpan<byte> above = values.AsSpan((y - 1) * width, width);
            if (filter == Vertical)
            {
                for (int x = 0; x < width; x++)
                {
                    row[x] = (byte)(above[x] + row[x]);
                }

                continue;
            }

            int corner = above[0];
            int left = above[0];
            for (int x = 0; x < width; x++)
            {
                int top = above[x];
                left = (byte)(row[x] + Math.Clamp(left + top - corner, 0, 255));
                corner = top;
                row[x] = (byte)left;
            }
        }
    }

    // Colour ----------------------------------------------------------------------------------------

    // The planes as RGBA. Chroma is half size: each output row pair takes its chroma from the two chroma rows
    // it lies between, three parts of the nearer to one of the farther, and likewise across; the first and the
    // last row have only the one.
    private static byte[] ToRgba(YuvImage planes)
    {
        int width = planes.Width;
        int height = planes.Height;
        byte[] rgba = new byte[width * height * 4];
        UpsampleRows(planes, 0, -1, 0, 0, rgba);
        int chromaRow = 0;
        for (int y = 1; y + 1 < height; y += 2)
        {
            UpsampleRows(planes, y, y + 1, chromaRow, chromaRow + 1, rgba);
            chromaRow++;
        }

        if ((height & 1) == 0)
        {
            UpsampleRows(planes, height - 1, -1, chromaRow, chromaRow, rgba);
        }

        return rgba;
    }

    // Two output rows (or one, where bottomRow is -1) from the chroma row above them and the one below.
    private static void UpsampleRows(
        YuvImage planes, int topRow, int bottomRow, int topChromaRow, int bottomChromaRow, byte[] rgba)
    {
        int width = planes.Width;
        int chromaWidth = (width + 1) / 2;
        bool two = bottomRow >= 0;
        int topStart = topChromaRow * planes.ChromaStride;
        int bottomStart = bottomChromaRow * planes.ChromaStride;
        ReadOnlySpan<byte> topBlue = planes.BlueDifference.AsSpan(topStart, chromaWidth);
        ReadOnlySpan<byte> topRed = planes.RedDifference.AsSpan(topStart, chromaWidth);
        ReadOnlySpan<byte> bottomBlue = planes.BlueDifference.AsSpan(bottomStart, chromaWidth);
        ReadOnlySpan<byte> bottomRed = planes.RedDifference.AsSpan(bottomStart, chromaWidth);
        ReadOnlySpan<byte> topLuma = planes.Luma.AsSpan(topRow * planes.LumaStride, width);
        ReadOnlySpan<byte> bottomLuma = two ? planes.Luma.AsSpan(bottomRow * planes.LumaStride, width) : default;
        Span<byte> topOut = rgba.AsSpan(topRow * width * 4, width * 4);
        Span<byte> bottomOut = two ? rgba.AsSpan(bottomRow * width * 4, width * 4) : default;

        // Blue and red differences ride together, 16 bits apart, so one sum filters both.
        const uint Round2 = 0x00020002;
        const uint Round8 = 0x00080008;
        int lastPair = (width - 1) >> 1;
        uint topLeft = Pack(topBlue[0], topRed[0]);
        uint left = Pack(bottomBlue[0], bottomRed[0]);
        Write(topLuma[0], ((3 * topLeft) + left + Round2) >> 2, topOut);
        if (two)
        {
            Write(bottomLuma[0], ((3 * left) + topLeft + Round2) >> 2, bottomOut);
        }

        for (int x = 1; x <= lastPair; x++)
        {
            uint top = Pack(topBlue[x], topRed[x]);
            uint current = Pack(bottomBlue[x], bottomRed[x]);
            uint sum = topLeft + top + left + current + Round8;
            uint diagonal12 = (sum + (2 * (top + left))) >> 3;
            uint diagonal03 = (sum + (2 * (topLeft + current))) >> 3;
            Write(topLuma[(2 * x) - 1], (diagonal12 + topLeft) >> 1, topOut[(((2 * x) - 1) * 4)..]);
            Write(topLuma[2 * x], (diagonal03 + top) >> 1, topOut[(2 * x * 4)..]);
            if (two)
            {
                Write(bottomLuma[(2 * x) - 1], (diagonal03 + left) >> 1, bottomOut[(((2 * x) - 1) * 4)..]);
                Write(bottomLuma[2 * x], (diagonal12 + current) >> 1, bottomOut[(2 * x * 4)..]);
            }

            topLeft = top;
            left = current;
        }

        if ((width & 1) == 0)
        {
            Write(topLuma[width - 1], ((3 * topLeft) + left + Round2) >> 2, topOut[((width - 1) * 4)..]);
            if (two)
            {
                Write(bottomLuma[width - 1], ((3 * left) + topLeft + Round2) >> 2, bottomOut[((width - 1) * 4)..]);
            }
        }
    }

    private static uint Pack(byte blue, byte red)
    {
        return blue | ((uint)red << 16);
    }

    // One pixel from its luma and the packed chroma: libwebp's YUV to RGB, 14 bits of fraction cut to 6.
    private static void Write(int luma, uint chroma, Span<byte> pixel)
    {
        int blue = (int)(chroma & 0xFF);
        int red = (int)(chroma >> 16) & 0xFF;
        int scaled = (luma * 19077) >> 8;
        pixel[0] = Clip(scaled + ((red * 26149) >> 8) - 14234);
        pixel[1] = Clip(scaled - ((blue * 6419) >> 8) - ((red * 13320) >> 8) + 8708);
        pixel[2] = Clip(scaled + ((blue * 33050) >> 8) - 17685);
        pixel[3] = 255;
    }

    private static byte Clip(int value)
    {
        const int Fraction = 6;
        const int Whole = (256 << Fraction) - 1;
        if ((value & ~Whole) == 0)
        {
            return (byte)(value >> Fraction);
        }

        return value < 0 ? (byte)0 : (byte)255;
    }
}
