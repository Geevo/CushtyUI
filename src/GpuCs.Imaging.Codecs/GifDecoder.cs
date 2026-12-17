using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Imaging.Codecs;

/// <summary>
/// GIF (87a and 89a, from CompuServe's specification): the first image of the file, drawn where it sits on the
/// file's logical screen, the rest of which is transparent, as is the image's transparent colour. An animation
/// is shown as its first frame. SDL_image 3.4.8 fails on a first image that doesn't start at the screen's corner
/// ("Failed to blit frame onto canvas"); this draws it where it says.
/// </summary>
internal static class GifDecoder
{
    private const int HeaderLength = 13;
    private const byte ExtensionIntroducer = 0x21;
    private const byte ImageSeparator = 0x2C;
    private const byte Trailer = 0x3B;
    private const byte GraphicControl = 0xF9;

    // Bits of the packed fields: a colour table follows, how many entries it has, rows are interlaced.
    private const int HasColourTable = 0x80;
    private const int ColourTableSize = 0x07;
    private const int InterlacedRows = 0x40;
    private const int HasTransparentColour = 0x01;

    private const int MaxCodeBits = 12;
    private const int MaxCodes = 1 << MaxCodeBits;

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8);
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (data.Length < HeaderLength || !Matches(data))
        {
            throw new InvalidDataException("Not a GIF file.");
        }

        int screenWidth = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int screenHeight = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        int screenFlags = data[10];
        int position = HeaderLength;
        ReadOnlySpan<byte> globalColours = ReadColourTable(data, ref position, screenFlags);
        int transparent = -1;
        while (true)
        {
            byte block = Byte(data, ref position);
            if (block == Trailer)
            {
                throw new InvalidDataException("The GIF holds no image.");
            }

            if (block == ExtensionIntroducer)
            {
                byte label = Byte(data, ref position);
                if (label == GraphicControl)
                {
                    transparent = ReadGraphicControl(data, position);
                }

                SkipSubBlocks(data, ref position);
                continue;
            }

            if (block == ImageSeparator)
            {
                break;
            }

            throw new InvalidDataException("The GIF has a block of no known kind.");
        }

        if (data.Length - position < 9)
        {
            throw new InvalidDataException("The GIF is cut short.");
        }

        int left = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
        int top = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 2)..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 4)..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 6)..]);
        int imageFlags = data[position + 8];
        position += 9;
        ReadOnlySpan<byte> localColours = ReadColourTable(data, ref position, imageFlags);
        ReadOnlySpan<byte> colours = localColours.IsEmpty ? globalColours : localColours;
        if (width == 0 || height == 0)
        {
            throw new InvalidDataException("The GIF's image is empty.");
        }

        // A file that states no screen is as large as its image.
        if (screenWidth == 0 || screenHeight == 0)
        {
            (screenWidth, screenHeight) = (left + width, top + height);
        }

        ImageCodec.CheckSize(screenWidth, screenHeight, maxPixels);
        ImageCodec.CheckSize(width, height, maxPixels);

        int pixelCount = width * height;
        byte[] rented = ArrayPool<byte>.Shared.Rent(pixelCount);
        try
        {
            Span<byte> indices = rented.AsSpan(0, pixelCount);
            indices.Clear();
            int minimumCodeBits = Byte(data, ref position);
            ReadPixels(data, position, minimumCodeBits, indices);

            byte[] rgba = new byte[screenWidth * screenHeight * 4];
            Span<uint> palette = stackalloc uint[256];
            int coloursCount = colours.Length / 3;
            for (int colour = 0; colour < coloursCount; colour++)
            {
                // The transparent colour keeps its red, green and blue under an alpha of zero, as SDL_image
                // leaves it: nothing of it shows.
                uint alpha = colour == transparent ? 0u : 0xFF000000u;
                palette[colour] = colours[colour * 3]
                    | ((uint)colours[(colour * 3) + 1] << 8)
                    | ((uint)colours[(colour * 3) + 2] << 16)
                    | alpha;
            }

            Span<uint> rgbaPixels = MemoryMarshal.Cast<byte, uint>(rgba.AsSpan());
            ref uint pal = ref MemoryMarshal.GetReference(palette);
            bool interlaced = (imageFlags & InterlacedRows) != 0;
            int copyWidth = Math.Min(width, Math.Max(0, screenWidth - left));
            if (copyWidth > 0)
            {
                for (int row = 0; row < height; row++)
                {
                    int y = top + (interlaced ? InterlacedRow(row, height) : row);
                    if (y >= screenHeight)
                    {
                        continue;
                    }

                    ReadOnlySpan<byte> srcRow = indices.Slice(row * width, copyWidth);
                    Span<uint> dstRow = rgbaPixels.Slice((y * screenWidth) + left, copyWidth);
                    for (int column = 0; column < copyWidth; column++)
                    {
                        int index = srcRow[column];
                        if (index < coloursCount)
                        {
                            dstRow[column] = Unsafe.Add(ref pal, index);
                        }
                    }
                }
            }

            return new DecodedImage(screenWidth, screenHeight, rgba);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static byte Byte(ReadOnlySpan<byte> data, ref int position)
    {
        if (position >= data.Length)
        {
            throw new InvalidDataException("The GIF is cut short.");
        }

        return data[position++];
    }

    // A colour table is 2 to 256 colours of three bytes, red first.
    private static ReadOnlySpan<byte> ReadColourTable(ReadOnlySpan<byte> data, ref int position, int flags)
    {
        if ((flags & HasColourTable) == 0)
        {
            return default;
        }

        int length = 3 << ((flags & ColourTableSize) + 1);
        if (length > data.Length - position)
        {
            throw new InvalidDataException("The GIF is cut short.");
        }

        ReadOnlySpan<byte> colours = data.Slice(position, length);
        position += length;
        return colours;
    }

    // The graphic control extension's one sub-block: flags, a delay, and the transparent colour's index.
    private static int ReadGraphicControl(ReadOnlySpan<byte> data, int position)
    {
        bool present = data.Length - position >= 5 && data[position] == 4;
        bool transparent = present && (data[position + 1] & HasTransparentColour) != 0;
        return transparent ? data[position + 4] : -1;
    }

    // Data comes in sub-blocks of up to 255 bytes, each with its length before it, ended by a length of zero.
    private static void SkipSubBlocks(ReadOnlySpan<byte> data, ref int position)
    {
        while (true)
        {
            int length = Byte(data, ref position);
            if (length == 0)
            {
                return;
            }

            if (length > data.Length - position)
            {
                throw new InvalidDataException("The GIF is cut short.");
            }

            position += length;
        }
    }

    // Where an interlaced image's stored row belongs: every eighth row, then the ones between, in four passes.
    private static int InterlacedRow(int stored, int height)
    {
        int firstPass = (height + 7) / 8;
        int secondPass = (height + 3) / 8;
        int thirdPass = (height + 1) / 4;
        if (stored < firstPass)
        {
            return stored * 8;
        }

        stored -= firstPass;
        if (stored < secondPass)
        {
            return (stored * 8) + 4;
        }

        stored -= secondPass;
        return stored < thirdPass ? (stored * 4) + 2 : ((stored - thirdPass) * 2) + 1;
    }

    // LZW, least significant bit first, codes growing from one more than the minimum size to twelve bits. What
    // the data doesn't reach is left as colour 0.
    private static void ReadPixels(ReadOnlySpan<byte> data, int position, int minimumCodeBits, Span<byte> indices)
    {
        if (minimumCodeBits is < 1 or >= MaxCodeBits)
        {
            throw new InvalidDataException("The GIF's code size is wrong.");
        }

        int clear = 1 << minimumCodeBits;
        int endOfData = clear + 1;
        Span<ushort> prefixes = stackalloc ushort[MaxCodes];
        Span<byte> suffixes = stackalloc byte[MaxCodes];
        Span<byte> firsts = stackalloc byte[MaxCodes];
        Span<byte> stack = stackalloc byte[MaxCodes + 1];
        for (int code = 0; code < clear; code++)
        {
            suffixes[code] = (byte)code;
            firsts[code] = (byte)code;
        }

        int codeBits = minimumCodeBits + 1;
        int nextCode = endOfData + 1;
        int previous = -1;
        uint bits = 0;
        int bitCount = 0;
        int written = 0;
        int blockLeft = 0;
        while (written < indices.Length)
        {
            // More bits, from the next sub-block when this one is used up.
            while (bitCount < codeBits)
            {
                if (blockLeft == 0)
                {
                    if (position >= data.Length || data[position] == 0)
                    {
                        return;
                    }

                    blockLeft = data[position++];
                }

                if (position >= data.Length)
                {
                    return;
                }

                bits |= (uint)data[position++] << bitCount;
                bitCount += 8;
                blockLeft--;
            }

            int code = (int)(bits & ((1u << codeBits) - 1));
            bits >>= codeBits;
            bitCount -= codeBits;
            if (code == clear)
            {
                codeBits = minimumCodeBits + 1;
                nextCode = endOfData + 1;
                previous = -1;
                continue;
            }

            if (code == endOfData)
            {
                return;
            }

            // A code is one already in the table, or the very next: the string before with its own first again.
            if (code > nextCode || (code == nextCode && previous < 0))
            {
                throw new InvalidDataException("The GIF's image data is wrong.");
            }

            int depth = 0;
            int walk = code;
            if (code == nextCode)
            {
                stack[depth++] = firsts[previous];
                walk = previous;
            }

            while (walk >= clear)
            {
                stack[depth++] = suffixes[walk];
                walk = prefixes[walk];
            }

            byte first = (byte)walk;
            stack[depth++] = first;
            while (depth > 0 && written < indices.Length)
            {
                indices[written++] = stack[--depth];
            }

            if (previous >= 0 && nextCode < MaxCodes)
            {
                prefixes[nextCode] = (ushort)previous;
                suffixes[nextCode] = first;
                firsts[nextCode] = firsts[previous];
                nextCode++;
                if (nextCode == 1 << codeBits && codeBits < MaxCodeBits)
                {
                    codeBits++;
                }
            }

            previous = code;
        }
    }
}
