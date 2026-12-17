using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace GpuCs.Imaging.Codecs;

/// <summary>
/// PNG (the W3C's Portable Network Graphics specification, third edition), written from it: every colour type
/// and bit depth, palettes, the tRNS chunk's transparency and Adam7 interlacing, to straight-alpha RGBA of 8
/// bits. A 16-bit sample keeps its high byte. Colour management (gAMA, iCCP, sRGB) is not applied, as SDL_image
/// did not apply it. An animated PNG gives its default image.
/// </summary>
internal static class PngDecoder
{
    private static ReadOnlySpan<byte> FileSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private const uint Header = 0x49484452; // IHDR
    private const uint Palette = 0x504C5445; // PLTE
    private const uint Transparency = 0x74524E53; // tRNS
    private const uint Data = 0x49444154; // IDAT
    private const uint End = 0x49454E44; // IEND

    private const int Grey = 0;
    private const int Rgb = 2;
    private const int Indexed = 3;
    private const int GreyAlpha = 4;
    private const int RgbAlpha = 6;

    // Adam7: where each of the seven passes starts and how far apart its pixels are, across and down.
    private static ReadOnlySpan<byte> PassStartX => [0, 4, 0, 2, 0, 1, 0];
    private static ReadOnlySpan<byte> PassStartY => [0, 0, 4, 0, 2, 0, 1];
    private static ReadOnlySpan<byte> PassStepX => [8, 8, 4, 4, 2, 2, 1];
    private static ReadOnlySpan<byte> PassStepY => [8, 8, 8, 4, 4, 2, 2];

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.StartsWith(FileSignature);
    }

    /// <summary>The size the header states, before anything is decoded.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> data, out long width, out long height)
    {
        const int HeaderData = 16;
        bool present = data.Length >= HeaderData + 8 && Matches(data)
            && BinaryPrimitives.ReadUInt32BigEndian(data[12..]) == Header;
        width = present ? BinaryPrimitives.ReadUInt32BigEndian(data[HeaderData..]) : 0;
        height = present ? BinaryPrimitives.ReadUInt32BigEndian(data[(HeaderData + 4)..]) : 0;
        return present;
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (!Matches(data))
        {
            throw new InvalidDataException("Not a PNG file.");
        }

        int width = 0;
        int height = 0;
        int bitDepth = 0;
        int colourType = 0;
        bool interlaced = false;
        bool headerSeen = false;
        ReadOnlySpan<byte> palette = default;
        ReadOnlySpan<byte> transparency = default;
        int compressedLength = 0;
        int dataChunks = 0;
        int firstDataStart = 0;
        int firstDataLength = 0;
        bool ended = false;

        // First pass over the chunks: the header, the palette, and how much compressed data there is.
        int position = FileSignature.Length;
        while (!ended)
        {
            uint type = ReadChunk(data, ref position, out int chunkStart, out int chunkLength, verify: true);
            ReadOnlySpan<byte> chunk = data.Slice(chunkStart, chunkLength);
            if (!headerSeen && type != Header)
            {
                throw new InvalidDataException("A PNG's first chunk is its header.");
            }

            switch (type)
            {
                case Header:
                    if (headerSeen || chunk.Length != 13)
                    {
                        throw new InvalidDataException("The PNG's header is wrong.");
                    }

                    headerSeen = true;
                    uint statedWidth = BinaryPrimitives.ReadUInt32BigEndian(chunk);
                    uint statedHeight = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
                    bitDepth = chunk[8];
                    colourType = chunk[9];
                    CheckHeader(statedWidth, statedHeight, bitDepth, colourType, chunk[10], chunk[11], chunk[12]);
                    bool tooLarge = statedWidth > maxPixels || statedHeight > maxPixels
                        || (long)statedWidth * statedHeight > maxPixels;
                    if (tooLarge)
                    {
                        throw new InvalidDataException(
                            $"{statedWidth}x{statedHeight} is larger than an image is let be.");
                    }

                    width = (int)statedWidth;
                    height = (int)statedHeight;
                    interlaced = chunk[12] == 1;
                    break;

                case Palette:
                    if (chunk.Length == 0 || chunk.Length % 3 != 0 || chunk.Length > 256 * 3)
                    {
                        throw new InvalidDataException("The PNG's palette is wrong.");
                    }

                    palette = chunk;
                    break;

                case Transparency:
                    transparency = chunk;
                    break;

                case Data:
                    if (dataChunks == 0)
                    {
                        firstDataStart = chunkStart;
                        firstDataLength = chunkLength;
                    }

                    dataChunks++;
                    compressedLength = checked(compressedLength + chunk.Length);
                    break;

                case End:
                    ended = true;
                    break;

                default:
                    // A chunk this doesn't know. One whose name starts with a capital is critical: the image
                    // can't be shown rightly without it.
                    bool critical = (type & 0x20000000) == 0;
                    if (critical)
                    {
                        throw new InvalidDataException("The PNG has a critical chunk that isn't understood.");
                    }

                    break;
            }
        }

        if (colourType == Indexed && palette.IsEmpty)
        {
            throw new InvalidDataException("The PNG is indexed and has no palette.");
        }

        if (compressedLength == 0)
        {
            throw new InvalidDataException("The PNG has no image data.");
        }

        int channels = colourType switch
        {
            Rgb => 3,
            GreyAlpha => 2,
            RgbAlpha => 4,
            _ => 1,
        };
        int bitsPerPixel = channels * bitDepth;

        // A filter works on whole bytes: the pixel to the left is this many bytes back, at least one.
        int filterStride = Math.Max(1, bitsPerPixel / 8);
        long filteredLength = 0;
        int passes = interlaced ? 7 : 1;
        for (int pass = 0; pass < passes; pass++)
        {
            (int passWidth, int passHeight) = PassSize(width, height, pass, interlaced);
            if (passWidth > 0 && passHeight > 0)
            {
                filteredLength += (RowBytes(passWidth, bitsPerPixel) + 1L) * passHeight;
            }
        }

        if (filteredLength > int.MaxValue)
        {
            throw new InvalidDataException("The PNG is larger than an image is let be.");
        }

        byte[]? rentedCompressed = null;
        byte[] rentedFiltered = ArrayPool<byte>.Shared.Rent((int)filteredLength);
        try
        {
            ReadOnlySpan<byte> compressed;
            if (dataChunks == 1)
            {
                compressed = data.Slice(firstDataStart, firstDataLength);
            }
            else
            {
                rentedCompressed = ArrayPool<byte>.Shared.Rent(compressedLength);
                int gathered = 0;
                position = FileSignature.Length;
                while (gathered < compressedLength)
                {
                    uint type = ReadChunk(data, ref position, out int chunkStart, out int chunkLength, verify: false);
                    if (type == Data)
                    {
                        data.Slice(chunkStart, chunkLength).CopyTo(rentedCompressed.AsSpan(gathered));
                        gathered += chunkLength;
                    }
                }

                compressed = rentedCompressed.AsSpan(0, compressedLength);
            }

            Span<byte> filtered = rentedFiltered.AsSpan(0, (int)filteredLength);
            int inflated = Inflate.Decompress(compressed, filtered);
            if (inflated < filtered.Length)
            {
                throw new InvalidDataException("The PNG has less image data than its size needs.");
            }

            byte[] rgba = new byte[width * height * 4];
            bool wholeRows = !interlaced && bitDepth == 8;
            if (wholeRows && colourType == RgbAlpha)
            {
                int rowBytes = width * 4;
                ReadOnlySpan<byte> previous = default;
                int rowStart = 0;
                for (int y = 0; y < height; y++)
                {
                    ReadOnlySpan<byte> source = filtered.Slice(rowStart + 1, rowBytes);
                    Span<byte> destination = rgba.AsSpan(y * rowBytes, rowBytes);
                    Unfilter(filtered[rowStart], source, destination, previous, 4);
                    previous = destination;
                    rowStart += rowBytes + 1;
                }

                return new DecodedImage(width, height, rgba);
            }

            var samples = new SampleReader(colourType, bitDepth, palette, transparency);
            int offset = 0;
            for (int pass = 0; pass < passes; pass++)
            {
                (int passWidth, int passHeight) = PassSize(width, height, pass, interlaced);
                if (passWidth == 0 || passHeight == 0)
                {
                    continue;
                }

                int rowBytes = RowBytes(passWidth, bitsPerPixel);
                int startX = interlaced ? PassStartX[pass] : 0;
                int startY = interlaced ? PassStartY[pass] : 0;
                int stepX = interlaced ? PassStepX[pass] : 1;
                int stepY = interlaced ? PassStepY[pass] : 1;
                ReadOnlySpan<byte> previous = default;
                for (int passRow = 0; passRow < passHeight; passRow++)
                {
                    Span<byte> row = filtered.Slice(offset + 1, rowBytes);
                    Unfilter(filtered[offset], row, row, previous, filterStride);
                    int y = startY + (passRow * stepY);
                    Span<byte> destination = rgba.AsSpan(y * width * 4, width * 4);
                    if (wholeRows && colourType == Rgb && transparency.IsEmpty)
                    {
                        ExpandRgb24(row, destination, width);
                    }
                    else
                    {
                        for (int passColumn = 0; passColumn < passWidth; passColumn++)
                        {
                            int x = startX + (passColumn * stepX);
                            samples.Read(row, passColumn, destination.Slice(x * 4, 4));
                        }
                    }

                    previous = row;
                    offset += rowBytes + 1;
                }
            }

            return new DecodedImage(width, height, rgba);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedFiltered);
            if (rentedCompressed != null)
            {
                ArrayPool<byte>.Shared.Return(rentedCompressed);
            }
        }
    }

    private static void ExpandRgb24(ReadOnlySpan<byte> row, Span<byte> destination, int width)
    {
        ref byte src = ref MemoryMarshal.GetReference(row);
        ref byte dst = ref MemoryMarshal.GetReference(destination);
        int x = 0;
        if (Ssse3.IsSupported)
        {
            Vector128<byte> shuffle = Vector128.Create(
                0, 1, 2, 0x80, 3, 4, 5, 0x80, 6, 7, 8, 0x80, 9, 10, 11, 0x80);
            Vector128<byte> alphaMask = Vector128.Create(0xFF000000u).AsByte();
            int limit = width - 5;
            for (; x < limit; x += 4)
            {
                Vector128<byte> loaded = Vector128.LoadUnsafe(ref src, (nuint)(x * 3));
                Vector128<byte> expanded = Sse2.Or(Ssse3.Shuffle(loaded, shuffle), alphaMask);
                expanded.StoreUnsafe(ref dst, (nuint)(x * 4));
            }
        }

        for (; x < width; x++)
        {
            int srcOffset = x * 3;
            uint pixel = Unsafe.Add(ref src, srcOffset)
                | ((uint)Unsafe.Add(ref src, srcOffset + 1) << 8)
                | ((uint)Unsafe.Add(ref src, srcOffset + 2) << 16)
                | 0xFF000000u;
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, x * 4), pixel);
        }
    }

    private static void CheckHeader(
        uint width, uint height, int bitDepth, int colourType, int compression, int filter, int interlace)
    {
        bool depthAllowed = colourType switch
        {
            Grey => bitDepth is 1 or 2 or 4 or 8 or 16,
            Indexed => bitDepth is 1 or 2 or 4 or 8,
            Rgb or GreyAlpha or RgbAlpha => bitDepth is 8 or 16,
            _ => false,
        };
        const uint LargestSide = 0x7FFFFFFF;
        bool sized = width is > 0 and <= LargestSide && height is > 0 and <= LargestSide;
        if (!depthAllowed || !sized || compression != 0 || filter != 0 || interlace > 1)
        {
            throw new InvalidDataException("The PNG's header is wrong.");
        }
    }

    // A chunk: its length, its four-letter type, its data and a CRC of the type and data. Returns the type, and
    // where the data is. The checksum is checked on the first pass over the chunks only.
    private static uint ReadChunk(
        ReadOnlySpan<byte> data, ref int position, out int start, out int chunkLength, bool verify)
    {
        const int Framing = 12;
        (start, chunkLength) = (0, 0);
        if (data.Length - position < Framing)
        {
            throw new InvalidDataException("The PNG is cut short.");
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
        if (length > data.Length - position - Framing)
        {
            throw new InvalidDataException("The PNG is cut short.");
        }

        uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
        start = position + 8;
        chunkLength = (int)length;
        uint stated = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8 + (int)length)..]);
        if (verify && stated != Crc32.Of(data.Slice(position + 4, (int)length + 4)))
        {
            throw new InvalidDataException("A PNG chunk's checksum is wrong.");
        }

        position += Framing + (int)length;
        return type;
    }

    private static (int Width, int Height) PassSize(int width, int height, int pass, bool interlaced)
    {
        if (!interlaced)
        {
            return (width, height);
        }

        int passWidth = (width - PassStartX[pass] + PassStepX[pass] - 1) / PassStepX[pass];
        int passHeight = (height - PassStartY[pass] + PassStepY[pass] - 1) / PassStepY[pass];
        return (Math.Max(0, passWidth), Math.Max(0, passHeight));
    }

    private static int RowBytes(int width, int bitsPerPixel)
    {
        return (int)((((long)width * bitsPerPixel) + 7) / 8);
    }

    // Undoes a row's filter from source into destination (which may be the same span), using the unfiltered row above.
    private static void Unfilter(
        byte filter, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> above, int stride)
    {
        const byte None = 0;
        const byte Sub = 1;
        const byte Up = 2;
        const byte Average = 3;
        const byte Paeth = 4;
        int length = destination.Length;
        bool first = above.IsEmpty;
        ref byte src = ref MemoryMarshal.GetReference(source);
        ref byte dst = ref MemoryMarshal.GetReference(destination);

        switch (filter)
        {
            case None:
                if (!Unsafe.AreSame(ref src, ref dst))
                {
                    source.CopyTo(destination);
                }

                break;

            case Sub:
                UnfilterSub(ref src, ref dst, length, stride);
                break;

            case Up:
                if (first)
                {
                    if (!Unsafe.AreSame(ref src, ref dst))
                    {
                        source.CopyTo(destination);
                    }
                }
                else
                {
                    UnfilterUp(ref src, ref dst, ref MemoryMarshal.GetReference(above), length);
                }

                break;

            case Average:
                if (first)
                {
                    for (int index = 0; index < stride; index++)
                    {
                        Unsafe.Add(ref dst, index) = Unsafe.Add(ref src, index);
                    }

                    for (int index = stride; index < length; index++)
                    {
                        Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index)
                            + (Unsafe.Add(ref dst, index - stride) >> 1));
                    }
                }
                else
                {
                    UnfilterAverage(ref src, ref dst, ref MemoryMarshal.GetReference(above), length, stride);
                }

                break;

            case Paeth:
                if (first)
                {
                    UnfilterSub(ref src, ref dst, length, stride);
                }
                else
                {
                    UnfilterPaeth(ref src, ref dst, ref MemoryMarshal.GetReference(above), length, stride);
                }

                break;

            default:
                throw new InvalidDataException("A PNG row has a filter that doesn't exist.");
        }
    }

    private static void UnfilterUp(ref byte src, ref byte dst, ref byte above, int length)
    {
        int index = 0;
        if (Sse2.IsSupported)
        {
            int limit = length - 15;
            for (; index < limit; index += 16)
            {
                Vector128<byte> current = Vector128.LoadUnsafe(ref src, (nuint)index);
                Vector128<byte> prev = Vector128.LoadUnsafe(ref above, (nuint)index);
                Sse2.Add(current, prev).StoreUnsafe(ref dst, (nuint)index);
            }
        }

        for (; index < length; index++)
        {
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + Unsafe.Add(ref above, index));
        }
    }

    private static void UnfilterSub(ref byte src, ref byte dst, int length, int stride)
    {
        if (Sse2.IsSupported && stride == 4 && length >= 4)
        {
            Vector128<byte> prev = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref src)).AsByte();
            Unsafe.WriteUnaligned(ref dst, prev.AsUInt32().ToScalar());
            for (int index = 4; index < length; index += 4)
            {
                Vector128<byte> current = Vector128.CreateScalar(
                    Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, index))).AsByte();
                prev = Sse2.Add(current, prev);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, index), prev.AsUInt32().ToScalar());
            }

            return;
        }

        for (int index = 0; index < stride; index++)
        {
            Unsafe.Add(ref dst, index) = Unsafe.Add(ref src, index);
        }

        for (int index = stride; index < length; index++)
        {
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + Unsafe.Add(ref dst, index - stride));
        }
    }

    private static void UnfilterAverage(ref byte src, ref byte dst, ref byte above, int length, int stride)
    {
        if (Sse2.IsSupported && stride == 4 && length >= 4)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<ushort> up0 = Sse2.UnpackLow(
                Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref above)).AsByte(), zero).AsUInt16();
            Vector128<byte> raw0 = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref src)).AsByte();
            Vector128<byte> prev = Sse2.Add(
                raw0, Sse2.PackUnsignedSaturate(Sse2.ShiftRightLogical(up0, 1).AsInt16(), zero.AsInt16()));
            Unsafe.WriteUnaligned(ref dst, prev.AsUInt32().ToScalar());

            for (int index = 4; index < length; index += 4)
            {
                Vector128<byte> raw = Vector128.CreateScalar(
                    Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, index))).AsByte();
                Vector128<ushort> up = Sse2.UnpackLow(
                    Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref above, index))).AsByte(),
                    zero).AsUInt16();
                Vector128<ushort> left = Sse2.UnpackLow(prev, zero).AsUInt16();
                Vector128<ushort> avg = Sse2.ShiftRightLogical(Sse2.Add(left, up), 1);
                prev = Sse2.Add(raw, Sse2.PackUnsignedSaturate(avg.AsInt16(), zero.AsInt16()));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, index), prev.AsUInt32().ToScalar());
            }

            return;
        }

        for (int index = 0; index < stride; index++)
        {
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + (Unsafe.Add(ref above, index) >> 1));
        }

        for (int index = stride; index < length; index++)
        {
            int left = Unsafe.Add(ref dst, index - stride);
            int up = Unsafe.Add(ref above, index);
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + ((left + up) >> 1));
        }
    }

    private static void UnfilterPaeth(ref byte src, ref byte dst, ref byte above, int length, int stride)
    {
        if (Sse2.IsSupported && stride == 4 && length >= 4)
        {
            Vector128<byte> zero = Vector128<byte>.Zero;
            Vector128<short> zeroShort = Vector128<short>.Zero;
            Vector128<byte> upBytes = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref above)).AsByte();
            Vector128<byte> raw0 = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref src)).AsByte();
            Vector128<byte> leftBytes = Sse2.Add(raw0, upBytes);
            Unsafe.WriteUnaligned(ref dst, leftBytes.AsUInt32().ToScalar());

            Vector128<short> left = Sse2.UnpackLow(leftBytes, zero).AsInt16();
            Vector128<short> upLeft = Sse2.UnpackLow(upBytes, zero).AsInt16();

            for (int index = 4; index < length; index += 4)
            {
                Vector128<byte> raw = Vector128.CreateScalar(
                    Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, index))).AsByte();
                Vector128<short> up = Sse2.UnpackLow(
                    Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref above, index))).AsByte(),
                    zero).AsInt16();

                Vector128<short> diffA = Sse2.Subtract(up, upLeft);
                Vector128<short> diffB = Sse2.Subtract(left, upLeft);
                Vector128<short> diffC = Sse2.Add(diffA, diffB);

                Vector128<short> pa = Sse2.Max(diffA, Sse2.Subtract(zeroShort, diffA));
                Vector128<short> pb = Sse2.Max(diffB, Sse2.Subtract(zeroShort, diffB));
                Vector128<short> pc = Sse2.Max(diffC, Sse2.Subtract(zeroShort, diffC));

                Vector128<short> notA = Sse2.Or(Sse2.CompareGreaterThan(pa, pb), Sse2.CompareGreaterThan(pa, pc));
                Vector128<short> pbGtPc = Sse2.CompareGreaterThan(pb, pc);
                Vector128<short> useC = Sse2.And(notA, pbGtPc);
                Vector128<short> useB = Sse2.AndNot(pbGtPc, notA);
                Vector128<short> pred = Sse2.Or(
                    Sse2.AndNot(notA, left),
                    Sse2.Or(Sse2.And(useB, up), Sse2.And(useC, upLeft)));

                leftBytes = Sse2.Add(raw, Sse2.PackUnsignedSaturate(pred, zeroShort));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, index), leftBytes.AsUInt32().ToScalar());
                left = Sse2.UnpackLow(leftBytes, zero).AsInt16();
                upLeft = up;
            }

            return;
        }

        for (int index = 0; index < stride; index++)
        {
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + Unsafe.Add(ref above, index));
        }

        for (int index = stride; index < length; index++)
        {
            int left = Unsafe.Add(ref dst, index - stride);
            int up = Unsafe.Add(ref above, index);
            int upLeft = Unsafe.Add(ref above, index - stride);
            Unsafe.Add(ref dst, index) = (byte)(Unsafe.Add(ref src, index) + PaethPredictor(left, up, upLeft));
        }
    }

    private static int PaethPredictor(int left, int up, int upLeft)
    {
        int estimate = left + up - upLeft;
        int fromLeft = Math.Abs(estimate - left);
        int fromUp = Math.Abs(estimate - up);
        int fromUpLeft = Math.Abs(estimate - upLeft);
        if (fromLeft <= fromUp && fromLeft <= fromUpLeft)
        {
            return left;
        }

        return fromUp <= fromUpLeft ? up : upLeft;
    }

    // Turns one pixel of a row into RGBA.
    private readonly ref struct SampleReader
    {
        private readonly int _colourType;
        private readonly int _bitDepth;
        private readonly ReadOnlySpan<byte> _palette;
        private readonly ReadOnlySpan<byte> _transparency;

        // The one grey or colour the tRNS chunk makes transparent, as 16-bit samples; -1 for none.
        private readonly int _clearRed;
        private readonly int _clearGreen;
        private readonly int _clearBlue;

        public SampleReader(int colourType, int bitDepth, ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency)
        {
            _colourType = colourType;
            _bitDepth = bitDepth;
            _palette = palette;
            _transparency = transparency;
            _clearRed = -1;
            if (colourType == Grey && transparency.Length >= 2)
            {
                _clearRed = BinaryPrimitives.ReadUInt16BigEndian(transparency);
            }
            else if (colourType == Rgb && transparency.Length >= 6)
            {
                _clearRed = BinaryPrimitives.ReadUInt16BigEndian(transparency);
                _clearGreen = BinaryPrimitives.ReadUInt16BigEndian(transparency[2..]);
                _clearBlue = BinaryPrimitives.ReadUInt16BigEndian(transparency[4..]);
            }
        }

        public void Read(ReadOnlySpan<byte> row, int column, Span<byte> rgba)
        {
            switch (_colourType)
            {
                case Grey:
                    {
                        int sample = Sample(row, column, 1, 0);
                        byte grey = ToByte(sample);
                        rgba[0] = grey;
                        rgba[1] = grey;
                        rgba[2] = grey;
                        rgba[3] = sample == _clearRed ? (byte)0 : (byte)255;
                        break;
                    }

                case Indexed:
                    {
                        int index = Sample(row, column, 1, 0);
                        if ((index * 3) + 2 >= _palette.Length)
                        {
                            throw new InvalidDataException("A PNG pixel is past its palette's end.");
                        }

                        rgba[0] = _palette[index * 3];
                        rgba[1] = _palette[(index * 3) + 1];
                        rgba[2] = _palette[(index * 3) + 2];
                        rgba[3] = index < _transparency.Length ? _transparency[index] : (byte)255;
                        break;
                    }

                case GreyAlpha:
                    {
                        byte grey = ToByte(Sample(row, column, 2, 0));
                        rgba[0] = grey;
                        rgba[1] = grey;
                        rgba[2] = grey;
                        rgba[3] = ToByte(Sample(row, column, 2, 1));
                        break;
                    }

                case Rgb:
                    {
                        int red = Sample(row, column, 3, 0);
                        int green = Sample(row, column, 3, 1);
                        int blue = Sample(row, column, 3, 2);
                        bool clear = red == _clearRed && green == _clearGreen && blue == _clearBlue;
                        rgba[0] = ToByte(red);
                        rgba[1] = ToByte(green);
                        rgba[2] = ToByte(blue);
                        rgba[3] = clear ? (byte)0 : (byte)255;
                        break;
                    }

                default:
                    rgba[0] = ToByte(Sample(row, column, 4, 0));
                    rgba[1] = ToByte(Sample(row, column, 4, 1));
                    rgba[2] = ToByte(Sample(row, column, 4, 2));
                    rgba[3] = ToByte(Sample(row, column, 4, 3));
                    break;
            }
        }

        // One sample as the file holds it: 1, 2 or 4 bits packed from a byte's top, 8 bits, or 16 high byte first.
        private int Sample(ReadOnlySpan<byte> row, int column, int channels, int channel)
        {
            switch (_bitDepth)
            {
                case 16:
                    return BinaryPrimitives.ReadUInt16BigEndian(row[(((column * channels) + channel) * 2)..]);

                case 8:
                    return row[(column * channels) + channel];

                default:
                    {
                        int bit = column * _bitDepth;
                        int shift = 8 - _bitDepth - (bit & 7);
                        return (row[bit >> 3] >> shift) & ((1 << _bitDepth) - 1);
                    }
            }
        }

        // A sample as 8 bits: a 16-bit one's high byte, a smaller one spread over the whole range.
        private byte ToByte(int sample)
        {
            return _bitDepth switch
            {
                16 => (byte)(sample >> 8),
                8 => (byte)sample,
                4 => (byte)(sample * 17),
                2 => (byte)(sample * 85),
                _ => (byte)(sample * 255),
            };
        }
    }
}

/// <summary>The CRC a PNG chunk ends with (ISO 3309, the polynomial zlib and Ethernet use), slicing by 8.</summary>
internal static class Crc32
{
    private static readonly uint[] SingleTable = MakeSingleTable();
    private static uint[]? s_sliceTables;

    private static uint[] MakeSingleTable()
    {
        const uint Polynomial = 0xEDB88320;
        uint[] table = new uint[256];
        for (uint value = 0; value < 256; value++)
        {
            uint remainder = value;
            for (int bit = 0; bit < 8; bit++)
            {
                remainder = (remainder & 1) != 0 ? Polynomial ^ (remainder >> 1) : remainder >> 1;
            }

            table[value] = remainder;
        }

        return table;
    }

    private static uint[] GetSliceTables()
    {
        uint[]? existing = s_sliceTables;
        if (existing != null)
        {
            return existing;
        }

        uint[] tables = new uint[256 * 8];
        SingleTable.CopyTo(tables, 0);
        for (int slice = 1; slice < 8; slice++)
        {
            int prevOffset = (slice - 1) * 256;
            int offset = slice * 256;
            for (int value = 0; value < 256; value++)
            {
                uint prev = tables[prevOffset + value];
                tables[offset + value] = tables[prev & 0xFF] ^ (prev >> 8);
            }
        }

        s_sliceTables = tables;
        return tables;
    }

    public static uint Of(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        ref byte src = ref MemoryMarshal.GetReference(data);
        int index = 0;
        if (data.Length >= 64)
        {
            ref uint tables = ref MemoryMarshal.GetArrayDataReference(GetSliceTables());
            int limit = data.Length - 7;
            for (; index < limit; index += 8)
            {
                uint lo = crc ^ Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, index));
                uint hi = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, index + 4));
                crc = Unsafe.Add(ref tables, (7 * 256) + (int)(lo & 0xFF))
                    ^ Unsafe.Add(ref tables, (6 * 256) + (int)((lo >> 8) & 0xFF))
                    ^ Unsafe.Add(ref tables, (5 * 256) + (int)((lo >> 16) & 0xFF))
                    ^ Unsafe.Add(ref tables, (4 * 256) + (int)(lo >> 24))
                    ^ Unsafe.Add(ref tables, (3 * 256) + (int)(hi & 0xFF))
                    ^ Unsafe.Add(ref tables, (2 * 256) + (int)((hi >> 8) & 0xFF))
                    ^ Unsafe.Add(ref tables, 256 + (int)((hi >> 16) & 0xFF))
                    ^ Unsafe.Add(ref tables, (int)(hi >> 24));
            }
        }

        ref uint single = ref MemoryMarshal.GetArrayDataReference(SingleTable);
        for (; index < data.Length; index++)
        {
            crc = Unsafe.Add(ref single, (int)((crc ^ Unsafe.Add(ref src, index)) & 0xFF)) ^ (crc >> 8);
        }

        return ~crc;
    }
}
