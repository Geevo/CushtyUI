using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace GpuCs.Imaging.Codecs;

/// <summary>
/// Windows and OS/2 bitmaps, from Microsoft's description of the format: 1, 4 and 8 bits with a palette, plain
/// or run-length encoded, and 16, 24 and 32 bits by the default layout or by the file's own colour masks,
/// bottom-up or top-down. A 32-bit bitmap with no masks has an alpha channel if any of its fourth bytes isn't
/// zero, as SDL takes it.
/// </summary>
internal static class BmpDecoder
{
    private const int FileHeaderLength = 14;
    private const int CoreHeaderLength = 12;
    private const int InfoHeaderLength = 40;
    private const int Os2HeaderLength = 64;

    // The headers that carry colour masks themselves: BITMAPV2INFOHEADER, and V3 with the alpha mask.
    private const int MasksHeaderLength = 52;
    private const int AlphaMaskHeaderLength = 56;

    private const uint Uncompressed = 0;
    private const uint RunLength8 = 1;
    private const uint RunLength4 = 2;
    private const uint BitFields = 3;
    private const uint AlphaBitFields = 6;

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.Length >= 2 && data[0] == 'B' && data[1] == 'M';
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (data.Length < FileHeaderLength + CoreHeaderLength || !Matches(data))
        {
            throw new InvalidDataException("Not a BMP file.");
        }

        uint pixelsOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[10..]);
        ReadOnlySpan<byte> header = data[FileHeaderLength..];
        uint headerLength = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (headerLength > header.Length || (headerLength != CoreHeaderLength && headerLength < InfoHeaderLength))
        {
            throw new InvalidDataException("The BMP's header is wrong.");
        }

        long statedWidth;
        long statedHeight;
        int bitCount;
        uint compression = Uncompressed;
        uint coloursUsed = 0;
        bool core = headerLength == CoreHeaderLength;
        if (core)
        {
            statedWidth = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            statedHeight = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        }
        else
        {
            statedWidth = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            statedHeight = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
            bitCount = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
            compression = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
            coloursUsed = BinaryPrimitives.ReadUInt32LittleEndian(header[32..]);
        }

        // A negative height is a bitmap whose first row is its top one.
        bool topDown = statedHeight < 0;
        statedHeight = Math.Abs(statedHeight);
        if (statedWidth <= 0 || statedHeight == 0)
        {
            throw new InvalidDataException("The BMP's size is wrong.");
        }

        ImageCodec.CheckSize(statedWidth, statedHeight, maxPixels);
        int width = (int)statedWidth;
        int height = (int)statedHeight;
        bool runLength = compression is RunLength8 or RunLength4;
        bool masked = compression is BitFields or AlphaBitFields;
        bool known = bitCount is 1 or 4 or 8 or 16 or 24 or 32
            && (compression == Uncompressed || masked || runLength)
            && (!masked || bitCount is 16 or 32)
            && (compression != RunLength8 || bitCount == 8)
            && (compression != RunLength4 || bitCount == 4)
            && !(runLength && topDown);
        if (!known)
        {
            throw new InvalidDataException("The BMP is of a kind that isn't read.");
        }

        var masks = default(Masks);
        int afterHeader = FileHeaderLength + (int)headerLength;
        if (bitCount > 8)
        {
            masks = ReadMasks(data, headerLength, bitCount, masked, compression == AlphaBitFields, ref afterHeader);
        }

        if (pixelsOffset > data.Length)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        byte[] rgba = new byte[width * height * 4];
        ReadOnlySpan<byte> pixels = data[(int)pixelsOffset..];
        if (bitCount <= 8)
        {
            Span<uint> palette = stackalloc uint[256];
            int colours = ReadPalette(data, afterHeader, core, bitCount, coloursUsed, palette);
            if (runLength)
            {
                int pixelCount = width * height;
                byte[] rented = ArrayPool<byte>.Shared.Rent(pixelCount);
                try
                {
                    Span<byte> indices = rented.AsSpan(0, pixelCount);
                    indices.Clear();
                    ReadRunLength(pixels, indices, width, height, compression == RunLength8);
                    MapIndices(indices, palette, colours, MemoryMarshal.Cast<byte, uint>(rgba.AsSpan()));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
            else
            {
                ReadPalettedRows(pixels, rgba, width, height, bitCount, topDown, palette, colours);
            }
        }
        else
        {
            ReadColours(pixels, rgba, width, height, bitCount, topDown, masks);
        }

        return new DecodedImage(width, height, rgba);
    }

    // Where each colour is in a 16- or 32-bit pixel.
    private struct Masks
    {
        public uint Red;
        public uint Green;
        public uint Blue;
        public uint Alpha;

        // A 32-bit bitmap with no masks: its fourth byte is alpha only if some pixel uses it.
        public bool AlphaIfUsed;
    }

    private readonly struct ChannelShift(uint mask)
    {
        public readonly uint Mask = mask;
        public readonly int Shift = mask == 0 ? 0 : BitOperations.TrailingZeroCount(mask);
        public readonly int Bits = mask == 0 ? 0 : BitOperations.PopCount(mask);

        public byte Extract(uint pixel)
        {
            if (Mask == 0)
            {
                return 0;
            }

            uint value = (pixel & Mask) >> Shift;
            if (Bits >= 8)
            {
                return (byte)(value >> (Bits - 8));
            }

            uint spread = 0;
            for (int place = 8 - Bits; place > -Bits; place -= Bits)
            {
                spread |= place >= 0 ? value << place : value >> -place;
            }

            return (byte)spread;
        }
    }

    private static Masks ReadMasks(
        ReadOnlySpan<byte> data, uint headerLength, int bitCount, bool masked, bool alphaMasked, ref int afterHeader)
    {
        var masks = default(Masks);
        if (!masked)
        {
            if (bitCount == 16)
            {
                (masks.Red, masks.Green, masks.Blue) = (0x7C00, 0x03E0, 0x001F);
            }
            else
            {
                (masks.Red, masks.Green, masks.Blue) = (0x00FF0000, 0x0000FF00, 0x000000FF);
                masks.Alpha = bitCount == 32 ? 0xFF000000 : 0;
                masks.AlphaIfUsed = bitCount == 32;
            }

            return masks;
        }

        // The masks follow the first 40 bytes of the header: inside a longer header, or after a 40-byte one.
        int at = FileHeaderLength + InfoHeaderLength;
        bool inHeader = headerLength >= MasksHeaderLength && headerLength != Os2HeaderLength;
        bool hasAlpha = inHeader ? headerLength >= AlphaMaskHeaderLength : alphaMasked;
        int needed = hasAlpha ? 16 : 12;
        if (data.Length - at < needed)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        masks.Red = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
        masks.Green = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]);
        masks.Blue = BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8)..]);
        masks.Alpha = hasAlpha ? BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 12)..]) : 0;
        if (!inHeader)
        {
            afterHeader += needed;
        }

        return masks;
    }

    // The palette, as packed RGBA uints. A file holds blue, green, red and, except in the oldest header, a spare byte.
    private static int ReadPalette(
        ReadOnlySpan<byte> data, int at, bool core, int bitCount, uint coloursUsed, Span<uint> palette)
    {
        int most = 1 << bitCount;
        int colours = coloursUsed == 0 ? most : (int)Math.Min(coloursUsed, (uint)most);
        int entry = core ? 3 : 4;
        if ((long)colours * entry > data.Length - at)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        for (int colour = 0; colour < colours; colour++)
        {
            int offset = at + (colour * entry);
            palette[colour] = data[offset + 2]
                | ((uint)data[offset + 1] << 8)
                | ((uint)data[offset] << 16)
                | 0xFF000000u;
        }

        return colours;
    }

    // Rows are padded to four bytes, and stored bottom row first unless the bitmap is top-down.
    private static int RowLength(int width, int bitCount)
    {
        return (int)(((((long)width * bitCount) + 31) / 32) * 4);
    }

    private static ReadOnlySpan<byte> Row(ReadOnlySpan<byte> pixels, int rowLength, int stored)
    {
        long start = (long)stored * rowLength;
        if (start + rowLength > pixels.Length)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        return pixels.Slice((int)start, rowLength);
    }

    private static void MapIndices(
        ReadOnlySpan<byte> indices, ReadOnlySpan<uint> palette, int colours, Span<uint> destination)
    {
        ref byte source = ref MemoryMarshal.GetReference(indices);
        ref uint pal = ref MemoryMarshal.GetReference(palette);
        ref uint dest = ref MemoryMarshal.GetReference(destination);
        if (colours == 256)
        {
            int pixel = 0;
            int limit = indices.Length - 3;
            for (; pixel < limit; pixel += 4)
            {
                Unsafe.Add(ref dest, pixel) = Unsafe.Add(ref pal, Unsafe.Add(ref source, pixel));
                Unsafe.Add(ref dest, pixel + 1) = Unsafe.Add(ref pal, Unsafe.Add(ref source, pixel + 1));
                Unsafe.Add(ref dest, pixel + 2) = Unsafe.Add(ref pal, Unsafe.Add(ref source, pixel + 2));
                Unsafe.Add(ref dest, pixel + 3) = Unsafe.Add(ref pal, Unsafe.Add(ref source, pixel + 3));
            }

            for (; pixel < indices.Length; pixel++)
            {
                Unsafe.Add(ref dest, pixel) = Unsafe.Add(ref pal, Unsafe.Add(ref source, pixel));
            }

            return;
        }

        for (int pixel = 0; pixel < indices.Length; pixel++)
        {
            int index = Unsafe.Add(ref source, pixel);
            if (index >= colours)
            {
                throw new InvalidDataException("A BMP pixel is past its palette's end.");
            }

            Unsafe.Add(ref dest, pixel) = Unsafe.Add(ref pal, index);
        }
    }

    private static void ReadPalettedRows(
        ReadOnlySpan<byte> pixels, Span<byte> rgba, int width, int height, int bitCount, bool topDown,
        ReadOnlySpan<uint> palette, int colours)
    {
        int rowLength = RowLength(width, bitCount);
        if ((long)height * rowLength > pixels.Length)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        Span<uint> rgbaPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        ref uint pal = ref MemoryMarshal.GetReference(palette);
        if (bitCount == 8)
        {
            for (int y = 0; y < height; y++)
            {
                int stored = topDown ? y : height - 1 - y;
                ReadOnlySpan<byte> row = pixels.Slice(stored * rowLength, width);
                Span<uint> destRow = rgbaPixels.Slice(y * width, width);
                MapIndices(row, palette, colours, destRow);
            }

            return;
        }

        int mask = (1 << bitCount) - 1;
        for (int y = 0; y < height; y++)
        {
            int stored = topDown ? y : height - 1 - y;
            ReadOnlySpan<byte> row = pixels.Slice(stored * rowLength, rowLength);
            Span<uint> destRow = rgbaPixels.Slice(y * width, width);
            for (int x = 0; x < width; x++)
            {
                int bit = x * bitCount;
                int shift = 8 - bitCount - (bit & 7);
                int index = (row[bit >> 3] >> shift) & mask;
                if (index >= colours)
                {
                    throw new InvalidDataException("A BMP pixel is past its palette's end.");
                }

                destRow[x] = Unsafe.Add(ref pal, index);
            }
        }
    }

    // RLE8 and RLE4: pairs of a count and a value, or a zero and an escape. Rows run from the bottom.
    private static void ReadRunLength(
        ReadOnlySpan<byte> pixels, Span<byte> indices, int width, int height, bool eightBit)
    {
        const byte EndOfLine = 0;
        const byte EndOfBitmap = 1;
        const byte Move = 2;
        int position = 0;
        int x = 0;
        int y = height - 1;
        while (position + 1 < pixels.Length && y >= 0)
        {
            int count = pixels[position++];
            int value = pixels[position++];
            if (count > 0)
            {
                // A run: one value, or in RLE4 its two halves in turn.
                for (int index = 0; index < count && x < width; index++)
                {
                    bool high = (index & 1) == 0;
                    int pixel = eightBit ? value : (high ? value >> 4 : value & 0x0F);
                    indices[(y * width) + x] = (byte)pixel;
                    x++;
                }

                continue;
            }

            switch (value)
            {
                case EndOfLine:
                    x = 0;
                    y--;
                    break;

                case EndOfBitmap:
                    return;

                case Move:
                    if (position + 1 >= pixels.Length)
                    {
                        return;
                    }

                    x += pixels[position++];
                    y -= pixels[position++];
                    break;

                default:
                    {
                        // Pixels as they are, padded to a whole number of 16-bit words.
                        int bytes = eightBit ? value : (value + 1) / 2;
                        if (position + bytes > pixels.Length)
                        {
                            throw new InvalidDataException("The BMP is cut short.");
                        }

                        for (int index = 0; index < value; index++)
                        {
                            int source = pixels[position + (eightBit ? index : index / 2)];
                            bool high = (index & 1) == 0;
                            int pixel = eightBit ? source : (high ? source >> 4 : source & 0x0F);
                            if (x < width && y >= 0)
                            {
                                indices[(y * width) + x] = (byte)pixel;
                            }

                            x++;
                        }

                        position += bytes + (bytes & 1);
                        break;
                    }
            }
        }
    }

    private static void ReadColours(
        ReadOnlySpan<byte> pixels, Span<byte> rgba, int width, int height, int bitCount, bool topDown, Masks masks)
    {
        int rowLength = RowLength(width, bitCount);
        if ((long)height * rowLength > pixels.Length)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        if (bitCount == 24)
        {
            ReadBgr24(pixels, rgba, width, height, rowLength, topDown);
            return;
        }

        bool standardBgra = bitCount == 32
            && masks.Red == 0x00FF0000
            && masks.Green == 0x0000FF00
            && masks.Blue == 0x000000FF
            && (masks.Alpha == 0xFF000000 || masks.Alpha == 0);
        if (standardBgra)
        {
            ReadBgra32(pixels, rgba, width, height, rowLength, topDown, masks.Alpha == 0, masks.AlphaIfUsed);
            return;
        }

        int bytes = bitCount / 8;
        var redShift = new ChannelShift(masks.Red);
        var greenShift = new ChannelShift(masks.Green);
        var blueShift = new ChannelShift(masks.Blue);
        var alphaShift = new ChannelShift(masks.Alpha);
        bool opaque = masks.Alpha == 0;
        bool alphaUsed = false;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = Row(pixels, rowLength, topDown ? y : height - 1 - y);
            Span<byte> destination = rgba.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                int offset = x * bytes;
                uint pixel = bytes == 2
                    ? BinaryPrimitives.ReadUInt16LittleEndian(row[offset..])
                    : BinaryPrimitives.ReadUInt32LittleEndian(row[offset..]);
                byte alpha = opaque ? (byte)255 : alphaShift.Extract(pixel);
                alphaUsed |= alpha != 0;
                int destOffset = x * 4;
                destination[destOffset] = redShift.Extract(pixel);
                destination[destOffset + 1] = greenShift.Extract(pixel);
                destination[destOffset + 2] = blueShift.Extract(pixel);
                destination[destOffset + 3] = alpha;
            }
        }

        if (masks.AlphaIfUsed && !alphaUsed)
        {
            FillOpaqueAlpha(rgba);
        }
    }

    internal static void ReadBgr24(
        ReadOnlySpan<byte> pixels, Span<byte> rgba, int width, int height, int rowLength, bool topDown)
    {
        Vector128<byte> shuffle = Vector128.Create(
            2, 1, 0, 0x80, 5, 4, 3, 0x80, 8, 7, 6, 0x80, 11, 10, 9, 0x80);
        Vector128<byte> alphaMask = Vector128.Create(0xFF000000u).AsByte();
        ref byte srcBase = ref MemoryMarshal.GetReference(pixels);
        ref byte dstBase = ref MemoryMarshal.GetReference(rgba);
        for (int y = 0; y < height; y++)
        {
            int stored = topDown ? y : height - 1 - y;
            ref byte src = ref Unsafe.Add(ref srcBase, (nint)stored * rowLength);
            ref byte dst = ref Unsafe.Add(ref dstBase, (nint)y * width * 4);
            int x = 0;
            if (Ssse3.IsSupported)
            {
                // Read 16 bytes safely: stop when fewer than 16 source bytes remain (6 pixels = 18 bytes).
                int limit = width - 5;
                for (; x < limit; x += 4)
                {
                    Vector128<byte> loaded = Vector128.LoadUnsafe(ref src, (nuint)(x * 3));
                    Vector128<byte> swapped = Sse2.Or(Ssse3.Shuffle(loaded, shuffle), alphaMask);
                    swapped.StoreUnsafe(ref dst, (nuint)(x * 4));
                }
            }

            for (; x < width; x++)
            {
                int srcOffset = x * 3;
                uint pixel = Unsafe.Add(ref src, srcOffset + 2)
                    | ((uint)Unsafe.Add(ref src, srcOffset + 1) << 8)
                    | ((uint)Unsafe.Add(ref src, srcOffset) << 16)
                    | 0xFF000000u;
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, x * 4), pixel);
            }
        }
    }

    internal static void ReadBgra32(
        ReadOnlySpan<byte> pixels, Span<byte> rgba, int width, int height, int rowLength, bool topDown,
        bool forceOpaque, bool alphaIfUsed)
    {
        Vector128<byte> shuffle = Vector128.Create(
            2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15).AsByte();
        Vector128<byte> alphaMask = Vector128.Create(0xFF000000u).AsByte();
        Vector128<uint> greenAlphaMask = Vector128.Create(0xFF00FF00u);
        Vector128<uint> blueMask = Vector128.Create(0x000000FFu);
        Vector128<uint> redMask = Vector128.Create(0x00FF0000u);
        Vector128<byte> alphaSeen = Vector128<byte>.Zero;
        uint scalarAlphaSeen = 0;

        ref byte srcBase = ref MemoryMarshal.GetReference(pixels);
        ref byte dstBase = ref MemoryMarshal.GetReference(rgba);
        for (int y = 0; y < height; y++)
        {
            int stored = topDown ? y : height - 1 - y;
            ref byte src = ref Unsafe.Add(ref srcBase, (nint)stored * rowLength);
            ref byte dst = ref Unsafe.Add(ref dstBase, (nint)y * width * 4);
            int x = 0;
            if (Ssse3.IsSupported)
            {
                int limit = width - 3;
                for (; x < limit; x += 4)
                {
                    Vector128<byte> loaded = Vector128.LoadUnsafe(ref src, (nuint)(x * 4));
                    Vector128<byte> swapped = Ssse3.Shuffle(loaded, shuffle);
                    if (forceOpaque)
                    {
                        swapped = Sse2.Or(swapped, alphaMask);
                    }
                    else
                    {
                        alphaSeen = Sse2.Or(alphaSeen, swapped);
                    }

                    swapped.StoreUnsafe(ref dst, (nuint)(x * 4));
                }
            }
            else if (Sse2.IsSupported)
            {
                int limit = width - 3;
                for (; x < limit; x += 4)
                {
                    Vector128<uint> loaded = Vector128.LoadUnsafe(ref src, (nuint)(x * 4)).AsUInt32();
                    Vector128<uint> greenAlpha = Sse2.And(loaded, greenAlphaMask);
                    Vector128<uint> blue = Sse2.ShiftLeftLogical(Sse2.And(loaded, blueMask), 16);
                    Vector128<uint> red = Sse2.ShiftRightLogical(Sse2.And(loaded, redMask), 16);
                    Vector128<byte> swapped = Sse2.Or(greenAlpha, Sse2.Or(blue, red)).AsByte();
                    if (forceOpaque)
                    {
                        swapped = Sse2.Or(swapped, alphaMask);
                    }
                    else
                    {
                        alphaSeen = Sse2.Or(alphaSeen, swapped);
                    }

                    swapped.StoreUnsafe(ref dst, (nuint)(x * 4));
                }
            }

            for (; x < width; x++)
            {
                uint bgra = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, x * 4));
                uint alpha = forceOpaque ? 0xFF000000u : (bgra & 0xFF000000u);
                scalarAlphaSeen |= alpha;
                uint swapped = (bgra & 0x0000FF00u)
                    | ((bgra & 0x00FF0000u) >> 16)
                    | ((bgra & 0x000000FFu) << 16)
                    | alpha;
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, x * 4), swapped);
            }
        }

        if (alphaIfUsed && !forceOpaque)
        {
            bool anyAlpha = scalarAlphaSeen != 0;
            if (!anyAlpha && Sse2.IsSupported)
            {
                Vector128<byte> masked = Sse2.And(alphaSeen, alphaMask);
                anyAlpha = Sse2.MoveMask(Sse2.CompareEqual(masked, Vector128<byte>.Zero)) != 0xFFFF;
            }

            if (!anyAlpha)
            {
                FillOpaqueAlpha(rgba);
            }
        }
    }

    private static void FillOpaqueAlpha(Span<byte> rgba)
    {
        int index = 0;
        if (Sse2.IsSupported)
        {
            Vector128<byte> alphaMask = Vector128.Create(0xFF000000u).AsByte();
            ref byte dst = ref MemoryMarshal.GetReference(rgba);
            int limit = rgba.Length - 15;
            for (; index < limit; index += 16)
            {
                Vector128<byte> loaded = Vector128.LoadUnsafe(ref dst, (nuint)index);
                Sse2.Or(loaded, alphaMask).StoreUnsafe(ref dst, (nuint)index);
            }
        }

        for (int alpha = index + 3; alpha < rgba.Length; alpha += 4)
        {
            rgba[alpha] = 255;
        }
    }
}
