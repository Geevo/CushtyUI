using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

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
            uint[] pixels = WebpLosslessDecoder.DecodeRented(
                image, maxPixels, out int width, out int height, out bool used);
            try
            {
                byte[] rgba = new byte[width * height * 4];
                ReadOnlySpan<byte> bgra = MemoryMarshal.AsBytes(pixels.AsSpan(0, width * height));
                BmpDecoder.ReadBgra32(
                    bgra, rgba, width, height, width * 4, topDown: true, forceOpaque: !used, alphaIfUsed: false);
                return new DecodedImage(width, height, rgba);
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(pixels);
            }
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
        if (filter == 0)
        {
            ref byte rgbaRef = ref MemoryMarshal.GetArrayDataReference(rgba);
            if (method == Raw && reserved == 0)
            {
                if (stored.Length < count)
                {
                    throw new InvalidDataException("The WebP image's alpha plane is cut short.");
                }

                ref byte srcRef = ref MemoryMarshal.GetReference(stored);
                for (int index = 0; index < count; index++)
                {
                    Unsafe.Add(ref rgbaRef, (index * 4) + 3) = Unsafe.Add(ref srcRef, index);
                }

                return;
            }

            if (method == Lossless && reserved == 0)
            {
                uint[] pixels = WebpLosslessDecoder.DecodeHeaderlessRented(stored, width, height);
                try
                {
                    ref uint src = ref MemoryMarshal.GetArrayDataReference(pixels);
                    for (int index = 0; index < count; index++)
                    {
                        Unsafe.Add(ref rgbaRef, (index * 4) + 3) = (byte)(Unsafe.Add(ref src, index) >> 8);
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
                    ref uint src = ref MemoryMarshal.GetArrayDataReference(pixels);
                    ref byte dst = ref MemoryMarshal.GetReference(values);
                    for (int index = 0; index < count; index++)
                    {
                        Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) >> 8);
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
            ref byte alphaRef = ref MemoryMarshal.GetReference(values);
            ref byte rgbaRef = ref MemoryMarshal.GetArrayDataReference(rgba);
            for (int index = 0; index < count; index++)
            {
                Unsafe.Add(ref rgbaRef, (index * 4) + 3) = Unsafe.Add(ref alphaRef, index);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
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
                int x = 0;
                if (Sse2.IsSupported)
                {
                    ref byte dst = ref MemoryMarshal.GetReference(row);
                    ref byte src = ref MemoryMarshal.GetReference(above);
                    int limit = width - 15;
                    for (; x < limit; x += 16)
                    {
                        Sse2.Add(
                            Vector128.LoadUnsafe(ref dst, (nuint)x),
                            Vector128.LoadUnsafe(ref src, (nuint)x)).StoreUnsafe(ref dst, (nuint)x);
                    }
                }

                for (; x < width; x++)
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
        byte[] chromaScratch = ArrayPool<byte>.Shared.Rent(width * 4);
        try
        {
            Span<byte> topBlueOut = chromaScratch.AsSpan(0, width);
            Span<byte> topRedOut = chromaScratch.AsSpan(width, width);
            Span<byte> bottomBlueOut = chromaScratch.AsSpan(width * 2, width);
            Span<byte> bottomRedOut = chromaScratch.AsSpan(width * 3, width);

            UpsampleRows(planes, 0, -1, 0, 0, rgba, topBlueOut, topRedOut, bottomBlueOut, bottomRedOut);
            int chromaRow = 0;
            for (int y = 1; y + 1 < height; y += 2)
            {
                UpsampleRows(
                    planes, y, y + 1, chromaRow, chromaRow + 1, rgba,
                    topBlueOut, topRedOut, bottomBlueOut, bottomRedOut);
                chromaRow++;
            }

            if ((height & 1) == 0)
            {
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
        ReadOnlySpan<byte> topBlue = planes.BlueDifference.AsSpan(topStart, chromaWidth);
        ReadOnlySpan<byte> topRed = planes.RedDifference.AsSpan(topStart, chromaWidth);
        ReadOnlySpan<byte> bottomBlue = planes.BlueDifference.AsSpan(bottomStart, chromaWidth);
        ReadOnlySpan<byte> bottomRed = planes.RedDifference.AsSpan(bottomStart, chromaWidth);

        // Blue and red differences ride together, 16 bits apart, so one sum filters both.
        const uint Round2 = 0x00020002;
        const uint Round8 = 0x00080008;
        int lastPair = (width - 1) >> 1;
        ref byte tbIn = ref MemoryMarshal.GetReference(topBlue);
        ref byte trIn = ref MemoryMarshal.GetReference(topRed);
        ref byte bbIn = ref MemoryMarshal.GetReference(bottomBlue);
        ref byte brIn = ref MemoryMarshal.GetReference(bottomRed);
        ref byte tbOut = ref MemoryMarshal.GetReference(topBlueOut);
        ref byte trOut = ref MemoryMarshal.GetReference(topRedOut);
        ref byte bbOut = ref MemoryMarshal.GetReference(bottomBlueOut);
        ref byte brOut = ref MemoryMarshal.GetReference(bottomRedOut);

        uint topLeft = Pack(tbIn, trIn);
        uint left = Pack(bbIn, brIn);
        uint c0 = ((3 * topLeft) + left + Round2) >> 2;
        tbOut = (byte)c0;
        trOut = (byte)(c0 >> 16);
        if (two)
        {
            uint b0 = ((3 * left) + topLeft + Round2) >> 2;
            bbOut = (byte)b0;
            brOut = (byte)(b0 >> 16);
        }

        for (int x = 1; x <= lastPair; x++)
        {
            uint top = Pack(Unsafe.Add(ref tbIn, x), Unsafe.Add(ref trIn, x));
            uint current = Pack(Unsafe.Add(ref bbIn, x), Unsafe.Add(ref brIn, x));
            uint sum = topLeft + top + left + current + Round8;
            uint diagonal12 = (sum + (2 * (top + left))) >> 3;
            uint diagonal03 = (sum + (2 * (topLeft + current))) >> 3;
            int odd = (2 * x) - 1;
            int even = 2 * x;

            uint tOdd = (diagonal12 + topLeft) >> 1;
            uint tEven = (diagonal03 + top) >> 1;
            Unsafe.Add(ref tbOut, odd) = (byte)tOdd;
            Unsafe.Add(ref trOut, odd) = (byte)(tOdd >> 16);
            Unsafe.Add(ref tbOut, even) = (byte)tEven;
            Unsafe.Add(ref trOut, even) = (byte)(tEven >> 16);

            if (two)
            {
                uint bOdd = (diagonal03 + left) >> 1;
                uint bEven = (diagonal12 + current) >> 1;
                Unsafe.Add(ref bbOut, odd) = (byte)bOdd;
                Unsafe.Add(ref brOut, odd) = (byte)(bOdd >> 16);
                Unsafe.Add(ref bbOut, even) = (byte)bEven;
                Unsafe.Add(ref brOut, even) = (byte)(bEven >> 16);
            }

            topLeft = top;
            left = current;
        }

        if ((width & 1) == 0)
        {
            uint tLast = ((3 * topLeft) + left + Round2) >> 2;
            Unsafe.Add(ref tbOut, width - 1) = (byte)tLast;
            Unsafe.Add(ref trOut, width - 1) = (byte)(tLast >> 16);
            if (two)
            {
                uint bLast = ((3 * left) + topLeft + Round2) >> 2;
                Unsafe.Add(ref bbOut, width - 1) = (byte)bLast;
                Unsafe.Add(ref brOut, width - 1) = (byte)(bLast >> 16);
            }
        }

        YuvRowToRgba(
            planes.Luma.AsSpan(topRow * planes.LumaStride, width), topBlueOut, topRedOut,
            rgba.AsSpan(topRow * width * 4, width * 4), width);
        if (two)
        {
            YuvRowToRgba(
                planes.Luma.AsSpan(bottomRow * planes.LumaStride, width), bottomBlueOut, bottomRedOut,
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

            ref byte yRef = ref MemoryMarshal.GetReference(luma);
            ref byte uRef = ref MemoryMarshal.GetReference(blue);
            ref byte vRef = ref MemoryMarshal.GetReference(red);
            ref byte outRef = ref MemoryMarshal.GetReference(destination);
            int limit = width - 7;
            for (; x < limit; x += 8)
            {
                Vector128<ushort> y16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(
                        Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref yRef, x))).AsByte(),
                        zero).AsUInt16(),
                    8);
                Vector128<ushort> u16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(
                        Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref uRef, x))).AsByte(),
                        zero).AsUInt16(),
                    8);
                Vector128<ushort> v16 = Sse2.ShiftLeftLogical(
                    Sse2.UnpackLow(
                        Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref vRef, x))).AsByte(),
                        zero).AsUInt16(),
                    8);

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
                Sse2.UnpackLow(rg.AsInt16(), ba.AsInt16()).AsByte().StoreUnsafe(ref outRef, (nuint)(x * 4));
                Sse2.UnpackHigh(rg.AsInt16(), ba.AsInt16()).AsByte().StoreUnsafe(ref outRef, (nuint)((x * 4) + 16));
            }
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
