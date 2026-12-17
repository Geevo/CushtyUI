using System.Buffers.Binary;
using System.Numerics;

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

        byte[] rgba = new byte[width * height * 4];
        if (pixelsOffset > data.Length)
        {
            throw new InvalidDataException("The BMP is cut short.");
        }

        ReadOnlySpan<byte> pixels = data[(int)pixelsOffset..];
        if (bitCount <= 8)
        {
            Span<byte> palette = stackalloc byte[256 * 4];
            int colours = ReadPalette(data, afterHeader, core, bitCount, coloursUsed, palette);
            byte[] indices = new byte[width * height];
            if (runLength)
            {
                ReadRunLength(pixels, indices, width, height, compression == RunLength8);
            }
            else
            {
                ReadIndices(pixels, indices, width, height, bitCount, topDown);
            }

            for (int pixel = 0; pixel < indices.Length; pixel++)
            {
                int index = indices[pixel];
                if (index >= colours)
                {
                    throw new InvalidDataException("A BMP pixel is past its palette's end.");
                }

                palette.Slice(index * 4, 4).CopyTo(rgba.AsSpan(pixel * 4));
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

    // The palette, as RGBA. A file holds blue, green, red and, but in the oldest header, a byte to spare.
    private static int ReadPalette(
        ReadOnlySpan<byte> data, int at, bool core, int bitCount, uint coloursUsed, Span<byte> palette)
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
            ReadOnlySpan<byte> source = data.Slice(at + (colour * entry), 3);
            palette[colour * 4] = source[2];
            palette[(colour * 4) + 1] = source[1];
            palette[(colour * 4) + 2] = source[0];
            palette[(colour * 4) + 3] = 255;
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

    private static void ReadIndices(
        ReadOnlySpan<byte> pixels, Span<byte> indices, int width, int height, int bitCount, bool topDown)
    {
        int rowLength = RowLength(width, bitCount);
        int mask = (1 << bitCount) - 1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = Row(pixels, rowLength, topDown ? y : height - 1 - y);
            Span<byte> destination = indices.Slice(y * width, width);
            for (int x = 0; x < width; x++)
            {
                int bit = x * bitCount;
                int shift = 8 - bitCount - (bit & 7);
                destination[x] = (byte)((row[bit >> 3] >> shift) & mask);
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
        int bytes = bitCount / 8;
        bool alphaUsed = false;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = Row(pixels, rowLength, topDown ? y : height - 1 - y);
            Span<byte> destination = rgba.Slice(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                ReadOnlySpan<byte> source = row.Slice(x * bytes, bytes);
                uint pixel = bytes switch
                {
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(source),
                    3 => source[0] | ((uint)source[1] << 8) | ((uint)source[2] << 16),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(source),
                };
                byte alpha = masks.Alpha == 0 ? (byte)255 : Channel(pixel, masks.Alpha);
                alphaUsed |= alpha != 0;
                destination[x * 4] = Channel(pixel, masks.Red);
                destination[(x * 4) + 1] = Channel(pixel, masks.Green);
                destination[(x * 4) + 2] = Channel(pixel, masks.Blue);
                destination[(x * 4) + 3] = alpha;
            }
        }

        if (masks.AlphaIfUsed && !alphaUsed)
        {
            for (int pixel = 3; pixel < rgba.Length; pixel += 4)
            {
                rgba[pixel] = 255;
            }
        }
    }

    // One colour out of a pixel by its mask, its bits repeated to fill eight.
    private static byte Channel(uint pixel, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        int shift = BitOperations.TrailingZeroCount(mask);
        int bits = BitOperations.PopCount(mask);
        uint value = (pixel & mask) >> shift;
        if (bits >= 8)
        {
            return (byte)(value >> (bits - 8));
        }

        // The value from the top bit down, again and again until the byte is full: 5 bits 10110 give 10110101.
        uint spread = 0;
        for (int place = 8 - bits; place > -bits; place -= bits)
        {
            spread |= place >= 0 ? value << place : value >> -place;
        }

        return (byte)spread;
    }
}
