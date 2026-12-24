using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace CushtyUI.Imaging.Codecs;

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
            byte[] rgba = WebpLosslessDecoder.DecodeRgba(image, maxPixels, out int width, out int height);
            return new DecodedImage(width, height, rgba);
        }

        YuvImage planes = WebpLossyDecoder.Decode(image, maxPixels);
        byte[] colours;
        try
        {
            colours = ToRgba(planes);
        }
        finally
        {
            planes.ReturnBuffers();
        }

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
        int count = width * height;
        Span<uint> rgbaPixels = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan(0, count * 4));
        if (filter == 0)
        {
            if (method == Raw && reserved == 0)
            {
                if (stored.Length < count)
                {
                    throw new InvalidDataException("The WebP image's alpha plane is cut short.");
                }

                SetAlpha(rgbaPixels, stored[..count]);
                return;
            }

            if (method == Lossless && reserved == 0)
            {
                uint[] pixels = WebpLosslessDecoder.DecodeHeaderlessRented(stored, width, height);
                try
                {
                    // The alpha is the green of each pixel.
                    ReadOnlySpan<uint> green = pixels.AsSpan(0, count);
                    for (int index = 0; index < rgbaPixels.Length; index++)
                    {
                        uint alpha = (green[index] >> 8) & 0xFF;
                        rgbaPixels[index] = (rgbaPixels[index] & 0x00FFFFFFu) | (alpha << 24);
                    }
                }
                finally
                {
                    ArrayPool<uint>.Shared.Return(pixels);
                }

                return;
            }
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            Span<byte> values = rented.AsSpan(0, count);
            if (method == Raw && reserved == 0)
            {
                if (stored.Length < count)
                {
                    throw new InvalidDataException("The WebP image's alpha plane is cut short.");
                }

                stored[..count].CopyTo(values);
            }
            else if (method == Lossless && reserved == 0)
            {
                uint[] pixels = WebpLosslessDecoder.DecodeHeaderlessRented(stored, width, height);
                try
                {
                    ReadOnlySpan<uint> green = pixels.AsSpan(0, count);
                    for (int index = 0; index < values.Length; index++)
                    {
                        values[index] = (byte)(green[index] >> 8);
                    }
                }
                finally
                {
                    ArrayPool<uint>.Shared.Return(pixels);
                }
            }
            else
            {
                throw new InvalidDataException("The WebP image's alpha plane is stored in a way that isn't known.");
            }

            Unfilter(values, width, height, filter);
            SetAlpha(rgbaPixels, values);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // Each value as the fourth byte of its pixel.
    private static void SetAlpha(Span<uint> rgbaPixels, ReadOnlySpan<byte> alpha)
    {
        for (int index = 0; index < rgbaPixels.Length; index++)
        {
            rgbaPixels[index] = (rgbaPixels[index] & 0x00FFFFFFu) | ((uint)alpha[index] << 24);
        }
    }

    // Each value was sent as its difference from a prediction: the value to the left, the one above, or left
    // plus above less the corner. The first row is always predicted from the left, starting from nothing.
    private static void Unfilter(Span<byte> values, int width, int height, int filter)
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
            Span<byte> row = values.Slice(y * width, width);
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

            ReadOnlySpan<byte> above = values.Slice((y - 1) * width, width);
            if (filter == Vertical)
            {
                Span<Vector128<byte>> rowVectors = MemoryMarshal.Cast<byte, Vector128<byte>>(row);
                ReadOnlySpan<Vector128<byte>> aboveVectors = MemoryMarshal.Cast<byte, Vector128<byte>>(above);
                for (int vector = 0; vector < rowVectors.Length; vector++)
                {
                    rowVectors[vector] += aboveVectors[vector];
                }

                for (int x = rowVectors.Length * Vector128<byte>.Count; x < width; x++)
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
        byte[] rgba = planes.InPixels ? planes.Luma : new byte[width * height * 4];
        byte[] chromaScratch = ArrayPool<byte>.Shared.Rent(width * 4);
        try
        {
            Span<byte> topBlueOut = chromaScratch.AsSpan(0, width);
            Span<byte> topRedOut = chromaScratch.AsSpan(width, width);
            Span<byte> bottomBlueOut = chromaScratch.AsSpan(width * 2, width);
            Span<byte> bottomRedOut = chromaScratch.AsSpan(width * 3, width);

            planes = MovePlanesAhead(planes, 0, 0, width * 4);
            UpsampleRows(planes, 0, -1, 0, 0, rgba, topBlueOut, topRedOut, bottomBlueOut, bottomRedOut);
            int chromaRow = 0;
            for (int y = 1; y + 1 < height; y += 2)
            {
                planes = MovePlanesAhead(planes, y, chromaRow, (y + 2) * width * 4);
                UpsampleRows(
                    planes, y, y + 1, chromaRow, chromaRow + 1, rgba,
                    topBlueOut, topRedOut, bottomBlueOut, bottomRedOut);
                chromaRow++;
            }

            if ((height & 1) == 0)
            {
                planes = MovePlanesAhead(planes, height - 1, chromaRow, height * width * 4);
                UpsampleRows(
                    planes, height - 1, -1, chromaRow, chromaRow, rgba,
                    topBlueOut, topRedOut, bottomBlueOut, bottomRedOut);
            }

            return rgba;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chromaScratch);
        }
    }

    // The planes as they are, or, when they are in the image's memory and the rows about to be written, ending at
    // writtenTo, would reach the first sample still to be read, from there on moved to an array of their own.
    // That sample is the chroma row's, except at the top, where the first luma row lies before it.
    private static YuvImage MovePlanesAhead(YuvImage planes, int lumaRow, int chromaRow, int writtenTo)
    {
        int firstNeeded = Math.Min(
            planes.LumaStart + (lumaRow * planes.LumaStride), planes.BlueStart + (chromaRow * planes.ChromaStride));
        if (!planes.InPixels || writtenTo <= firstNeeded)
        {
            return planes;
        }

        byte[] ahead = planes.Luma.AsSpan(firstNeeded).ToArray();
        var starts = (planes.LumaStart - firstNeeded, planes.BlueStart - firstNeeded, planes.RedStart - firstNeeded);
        return new YuvImage(
            planes.Width, planes.Height, planes.LumaStride, planes.ChromaStride, ahead, ahead, ahead, starts);
    }

    // Two output rows (or one, where bottomRow is -1) from the chroma row above them and the one below.
    private static void UpsampleRows(
        YuvImage planes, int topRow, int bottomRow, int topChromaRow, int bottomChromaRow, byte[] rgba,
        Span<byte> topBlueOut, Span<byte> topRedOut, Span<byte> bottomBlueOut, Span<byte> bottomRedOut)
    {
        int width = planes.Width;
        int chromaWidth = (width + 1) / 2;
        bool two = bottomRow >= 0;
        int topStart = topChromaRow * planes.ChromaStride;
        int bottomStart = bottomChromaRow * planes.ChromaStride;
        ReadOnlySpan<byte> topBlue = planes.BlueDifference.AsSpan(planes.BlueStart + topStart, chromaWidth);
        ReadOnlySpan<byte> topRed = planes.RedDifference.AsSpan(planes.RedStart + topStart, chromaWidth);
        ReadOnlySpan<byte> bottomBlue = planes.BlueDifference.AsSpan(planes.BlueStart + bottomStart, chromaWidth);
        ReadOnlySpan<byte> bottomRed = planes.RedDifference.AsSpan(planes.RedStart + bottomStart, chromaWidth);

        // Blue and red differences ride together, 16 bits apart, so one sum filters both.
        const uint Round2 = 0x00020002;
        const uint Round8 = 0x00080008;
        int lastPair = (width - 1) >> 1;
        topBlueOut = topBlueOut[..width];
        topRedOut = topRedOut[..width];
        bottomBlueOut = bottomBlueOut[..width];
        bottomRedOut = bottomRedOut[..width];

        uint topLeft = Pack(topBlue[0], topRed[0]);
        uint left = Pack(bottomBlue[0], bottomRed[0]);
        uint c0 = ((3 * topLeft) + left + Round2) >> 2;
        topBlueOut[0] = (byte)c0;
        topRedOut[0] = (byte)(c0 >> 16);
        if (two)
        {
            uint b0 = ((3 * left) + topLeft + Round2) >> 2;
            bottomBlueOut[0] = (byte)b0;
            bottomRedOut[0] = (byte)(b0 >> 16);
        }

        int vectored = 1;
        if (Sse2.IsSupported)
        {
            UpsamplePairs(topBlue, bottomBlue, topBlueOut, bottomBlueOut, two, lastPair);
            vectored = UpsamplePairs(topRed, bottomRed, topRedOut, bottomRedOut, two, lastPair);
            topLeft = Pack(topBlue[vectored - 1], topRed[vectored - 1]);
            left = Pack(bottomBlue[vectored - 1], bottomRed[vectored - 1]);
        }

        for (int x = vectored; x <= lastPair; x++)
        {
            uint top = Pack(topBlue[x], topRed[x]);
            uint current = Pack(bottomBlue[x], bottomRed[x]);
            uint sum = topLeft + top + left + current + Round8;
            uint diagonal12 = (sum + (2 * (top + left))) >> 3;
            uint diagonal03 = (sum + (2 * (topLeft + current))) >> 3;
            int odd = (2 * x) - 1;
            int even = 2 * x;

            uint tOdd = (diagonal12 + topLeft) >> 1;
            uint tEven = (diagonal03 + top) >> 1;
            topBlueOut[odd] = (byte)tOdd;
            topRedOut[odd] = (byte)(tOdd >> 16);
            topBlueOut[even] = (byte)tEven;
            topRedOut[even] = (byte)(tEven >> 16);

            if (two)
            {
                uint bOdd = (diagonal03 + left) >> 1;
                uint bEven = (diagonal12 + current) >> 1;
                bottomBlueOut[odd] = (byte)bOdd;
                bottomRedOut[odd] = (byte)(bOdd >> 16);
                bottomBlueOut[even] = (byte)bEven;
                bottomRedOut[even] = (byte)(bEven >> 16);
            }

            topLeft = top;
            left = current;
        }

        if ((width & 1) == 0)
        {
            uint tLast = ((3 * topLeft) + left + Round2) >> 2;
            topBlueOut[width - 1] = (byte)tLast;
            topRedOut[width - 1] = (byte)(tLast >> 16);
            if (two)
            {
                uint bLast = ((3 * left) + topLeft + Round2) >> 2;
                bottomBlueOut[width - 1] = (byte)bLast;
                bottomRedOut[width - 1] = (byte)(bLast >> 16);
            }
        }

        YuvRowToRgba(
            planes.Luma.AsSpan(planes.LumaStart + (topRow * planes.LumaStride), width), topBlueOut, topRedOut,
            rgba.AsSpan(topRow * width * 4, width * 4), width);
        if (two)
        {
            YuvRowToRgba(
                planes.Luma.AsSpan(planes.LumaStart + (bottomRow * planes.LumaStride), width), bottomBlueOut,
                bottomRedOut,
                rgba.AsSpan(bottomRow * width * 4, width * 4), width);
        }
    }

    private static void YuvRowToRgba(
        ReadOnlySpan<byte> luma, ReadOnlySpan<byte> blue, ReadOnlySpan<byte> red, Span<byte> destination, int width)
    {
        int x = 0;
        if (Sse2.IsSupported && width >= 8)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<ushort> kY = Vector128.Create((ushort)19077);
            Vector128<ushort> kRV = Vector128.Create((ushort)26149);
            Vector128<ushort> kGU = Vector128.Create((ushort)6419);
            Vector128<ushort> kGV = Vector128.Create((ushort)13320);
            Vector128<ushort> kBU = Vector128.Create((ushort)33050);
            Vector128<short> kRedOffset = Vector128.Create((short)14234);
            Vector128<short> kGreenOffset = Vector128.Create((short)8708);
            Vector128<short> kBlueScaleOffset = Vector128.Create((short)1301);
            Vector128<ushort> kBlueTermOffset = Vector128.Create((ushort)16384);
            Vector128<byte> opaque = Vector128.Create((byte)255);

            // Eight pixels a step: eight bytes of each plane in, two vectors of RGBA out.
            int groups = width / 8;
            ReadOnlySpan<ulong> lumaGroups = MemoryMarshal.Cast<byte, ulong>(luma[..width])[..groups];
            ReadOnlySpan<ulong> blueGroups = MemoryMarshal.Cast<byte, ulong>(blue[..width]);
            ReadOnlySpan<ulong> redGroups = MemoryMarshal.Cast<byte, ulong>(red[..width]);
            Span<Vector128<byte>> outVectors = MemoryMarshal.Cast<byte, Vector128<byte>>(destination[..(width * 4)]);
            for (int group = 0; group < lumaGroups.Length; group++)
            {
                Vector128<ushort> y16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(Vector128.CreateScalar(lumaGroups[group]).AsByte(), zero).AsUInt16(), 8);
                Vector128<ushort> u16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(Vector128.CreateScalar(blueGroups[group]).AsByte(), zero).AsUInt16(), 8);
                Vector128<ushort> v16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(Vector128.CreateScalar(redGroups[group]).AsByte(), zero).AsUInt16(), 8);

                Vector128<short> scaled = Sse2.MultiplyHigh(y16, kY).AsInt16();
                Vector128<short> rTerm = Sse2.MultiplyHigh(v16, kRV).AsInt16();
                Vector128<short> gTermU = Sse2.MultiplyHigh(u16, kGU).AsInt16();
                Vector128<short> gTermV = Sse2.MultiplyHigh(v16, kGV).AsInt16();
                Vector128<ushort> bTerm = Sse2.MultiplyHigh(u16, kBU);

                Vector128<short> r16 = Sse2.ShiftRightArithmetic(
                    Sse2.Add(Sse2.Subtract(scaled, kRedOffset), rTerm), 6);
                Vector128<short> g16 = Sse2.ShiftRightArithmetic(
                    Sse2.Subtract(Sse2.Add(scaled, kGreenOffset), Sse2.Add(gTermU, gTermV)), 6);
                Vector128<short> b16 = Sse2.ShiftRightArithmetic(
                    Sse2.AddSaturate(
                        Sse2.Subtract(scaled, kBlueScaleOffset),
                        Sse2.Subtract(bTerm, kBlueTermOffset).AsInt16()),
                    6);

                Vector128<byte> r8 = Sse2.PackUnsignedSaturate(r16, Vector128<short>.Zero);
                Vector128<byte> g8 = Sse2.PackUnsignedSaturate(g16, Vector128<short>.Zero);
                Vector128<byte> b8 = Sse2.PackUnsignedSaturate(b16, Vector128<short>.Zero);

                Vector128<byte> rg = Sse2.UnpackLow(r8, g8);
                Vector128<byte> ba = Sse2.UnpackLow(b8, opaque);
                outVectors[group * 2] = Sse2.UnpackLow(rg.AsInt16(), ba.AsInt16()).AsByte();
                outVectors[(group * 2) + 1] = Sse2.UnpackHigh(rg.AsInt16(), ba.AsInt16()).AsByte();
            }

            x = groups * 8;
        }

        for (; x < width; x++)
        {
            int scaled = (luma[x] * 19077) >> 8;
            int cb = blue[x];
            int cr = red[x];
            int offset = x * 4;
            destination[offset] = Clip(scaled + ((cr * 26149) >> 8) - 14234);
            destination[offset + 1] = Clip(scaled - ((cb * 6419) >> 8) - ((cr * 13320) >> 8) + 8708);
            destination[offset + 2] = Clip(scaled + ((cb * 33050) >> 8) - 17685);
            destination[offset + 3] = 255;
        }
    }

    // The chroma pairs from 1 on, eight at a time, as UpsampleRows works out each: returns the first not done.
    private static int UpsamplePairs(
        ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> topOut, Span<byte> bottomOut, bool two,
        int lastPair)
    {
        Vector128<byte> zero = Vector128<byte>.Zero;
        Vector128<ushort> eight = Vector128.Create((ushort)8);
        int x = 1;
        for (; x + 7 <= lastPair; x += 8)
        {
            Vector128<ushort> topLeft = Widen(top, x - 1, zero);
            Vector128<ushort> above = Widen(top, x, zero);
            Vector128<ushort> left = Widen(bottom, x - 1, zero);
            Vector128<ushort> current = Widen(bottom, x, zero);
            Vector128<ushort> sum = topLeft + above + left + current + eight;
            Vector128<ushort> diagonal12 = Sse2.ShiftRightLogical(sum + ((above + left) << 1), 3);
            Vector128<ushort> diagonal03 = Sse2.ShiftRightLogical(sum + ((topLeft + current) << 1), 3);
            Vector128<ushort> topOdd = Sse2.ShiftRightLogical(diagonal12 + topLeft, 1);
            Vector128<ushort> topEven = Sse2.ShiftRightLogical(diagonal03 + above, 1);
            Interleave(topOdd, topEven, topOut[((2 * x) - 1)..]);
            if (two)
            {
                Vector128<ushort> bottomOdd = Sse2.ShiftRightLogical(diagonal03 + left, 1);
                Vector128<ushort> bottomEven = Sse2.ShiftRightLogical(diagonal12 + current, 1);
                Interleave(bottomOdd, bottomEven, bottomOut[((2 * x) - 1)..]);
            }
        }

        return x;
    }

    private static Vector128<ushort> Widen(ReadOnlySpan<byte> values, int at, Vector128<byte> zero)
    {
        Vector128<byte> eight = Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(values[at..])).AsByte();
        return Sse2.UnpackLow(eight, zero).AsUInt16();
    }

    // Sixteen bytes: an odd value, then an even one, eight times.
    private static void Interleave(Vector128<ushort> odd, Vector128<ushort> even, Span<byte> into)
    {
        Vector128<byte> odds = Sse2.PackUnsignedSaturate(odd.AsInt16(), odd.AsInt16());
        Vector128<byte> evens = Sse2.PackUnsignedSaturate(even.AsInt16(), even.AsInt16());
        Sse2.UnpackLow(odds, evens).CopyTo(into);
    }

    private static uint Pack(byte blue, byte red)
    {
        return blue | ((uint)red << 16);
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
