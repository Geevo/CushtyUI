using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Imaging.Codecs;

/// <summary>
/// Truevision TGA, from its specification: colour-mapped, true-colour and greyscale images, plain or run-length
/// encoded, 8 bits with a map or as grey, 15 and 16 bits as five a colour, 24 and 32 bits, bottom-up or top-down.
/// The file has no signature, so it is known by a header in which every field is one the format allows. Rows
/// stored right to left and interleaved rows are not read, as SDL_image does not read them.
/// </summary>
internal static class TgaDecoder
{
    private const int HeaderLength = 18;

    private const int ColourMapped = 1;
    private const int TrueColour = 2;
    private const int Greyscale = 3;

    // Added to a type for its run-length encoded form.
    private const int RunLengthEncoded = 8;

    private const int OriginRight = 0x10;
    private const int OriginTop = 0x20;
    private const int Interleaved = 0xC0;

    /// <summary>Whether the first 18 bytes can be a TGA header and nothing in them says otherwise.</summary>
    public static bool Matches(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderLength)
        {
            return false;
        }

        int mapType = data[1];
        int type = data[2] & ~RunLengthEncoded;
        bool runLength = (data[2] & RunLengthEncoded) != 0;
        int mapLength = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
        int mapBits = data[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        int pixelBits = data[16];
        int flags = data[17];
        bool typeKnown = data[2] is ColourMapped or TrueColour or Greyscale
            || (runLength && type is ColourMapped or TrueColour or Greyscale);
        bool depthFits = type switch
        {
            ColourMapped => pixelBits == 8 && mapType == 1 && mapLength is > 0 and <= 256
                && mapBits is 15 or 16 or 24 or 32,
            Greyscale => pixelBits == 8,
            _ => pixelBits is 15 or 16 or 24 or 32,
        };

        // With no colour map its three fields are zero, which also tells a TGA from a cursor file.
        bool mapFits = mapType == 1
            ? mapBits is 15 or 16 or 24 or 32
            : mapType == 0 && data.Slice(3, 5).IndexOfAnyExcept((byte)0) < 0;
        bool layoutRead = (flags & (OriginRight | Interleaved)) == 0;
        return typeKnown && depthFits && mapFits && layoutRead && width > 0 && height > 0;
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (!Matches(data))
        {
            throw new InvalidDataException("Not a TGA file that is read.");
        }

        int idLength = data[0];
        bool hasMap = data[1] == 1;
        int type = data[2] & ~RunLengthEncoded;
        bool runLength = (data[2] & RunLengthEncoded) != 0;
        int mapLength = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
        int mapBits = data[7];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        int pixelBits = data[16];
        bool topDown = (data[17] & OriginTop) != 0;
        ImageCodec.CheckSize(width, height, maxPixels);

        int position = HeaderLength + idLength;
        Span<uint> palette = stackalloc uint[256];
        if (hasMap)
        {
            int entry = (mapBits + 7) / 8;
            if ((long)mapLength * entry > data.Length - position)
            {
                throw new InvalidDataException("The TGA is cut short.");
            }

            if (type == ColourMapped)
            {
                int transparentIndex = ReadPalette(data.Slice(position, mapLength * entry), mapBits, palette);
                if (transparentIndex >= 0)
                {
                    palette[transparentIndex] &= 0x00FFFFFFu;
                }
            }

            position += mapLength * entry;
        }

        if (position > data.Length)
        {
            throw new InvalidDataException("The TGA is cut short.");
        }

        int bytes = (pixelBits + 7) / 8;
        int storedLength = width * height * bytes;
        byte[]? rented = null;
        try
        {
            ReadOnlySpan<byte> stored;
            if (runLength)
            {
                rented = ArrayPool<byte>.Shared.Rent(storedLength);
                Span<byte> buffer = rented.AsSpan(0, storedLength);
                ReadRunLength(data[position..], buffer, bytes);
                stored = buffer;
            }
            else
            {
                if (storedLength > data.Length - position)
                {
                    throw new InvalidDataException("The TGA is cut short.");
                }

                stored = data.Slice(position, storedLength);
            }

            byte[] rgba = new byte[width * height * 4];
            DecodeRows(stored, rgba, width, height, bytes, type, topDown, palette, mapLength);
            return new DecodedImage(width, height, rgba);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static void DecodeRows(
        ReadOnlySpan<byte> stored, Span<byte> rgba, int width, int height, int bytes, int type, bool topDown,
        ReadOnlySpan<uint> palette, int mapLength)
    {
        if (type == TrueColour)
        {
            if (bytes == 4)
            {
                BmpDecoder.ReadBgra32(
                    stored, rgba, width, height, width * 4, topDown, forceOpaque: false, alphaIfUsed: false);
                return;
            }

            if (bytes == 3)
            {
                BmpDecoder.ReadBgr24(stored, rgba, width, height, width * 3, topDown);
                return;
            }

            // 15- or 16-bit: five bits a colour, the sixteenth bit not used.
            Span<uint> rgbaPixels = MemoryMarshal.Cast<byte, uint>(rgba);
            for (int y = 0; y < height; y++)
            {
                int storedRow = topDown ? y : height - 1 - y;
                ReadOnlySpan<byte> row = stored.Slice(storedRow * width * 2, width * 2);
                Span<uint> destRow = rgbaPixels.Slice(y * width, width);
                for (int x = 0; x < width; x++)
                {
                    int packed = row[x * 2] | (row[(x * 2) + 1] << 8);
                    uint red = FiveToEight((packed >> 10) & 0x1F);
                    uint green = FiveToEight((packed >> 5) & 0x1F);
                    uint blue = FiveToEight(packed & 0x1F);
                    destRow[x] = red | (green << 8) | (blue << 16) | 0xFF000000u;
                }
            }

            return;
        }

        Span<uint> destPixels = MemoryMarshal.Cast<byte, uint>(rgba);
        if (type == Greyscale)
        {
            for (int y = 0; y < height; y++)
            {
                int storedRow = topDown ? y : height - 1 - y;
                ReadOnlySpan<byte> row = stored.Slice(storedRow * width, width);
                Span<uint> destRow = destPixels.Slice(y * width, width);
                for (int x = 0; x < width; x++)
                {
                    uint grey = row[x];
                    destRow[x] = (grey * 0x00010101u) | 0xFF000000u;
                }
            }

            return;
        }

        ref uint pal = ref MemoryMarshal.GetReference(palette);
        for (int y = 0; y < height; y++)
        {
            int storedRow = topDown ? y : height - 1 - y;
            ReadOnlySpan<byte> row = stored.Slice(storedRow * width, width);
            Span<uint> destRow = destPixels.Slice(y * width, width);
            for (int x = 0; x < width; x++)
            {
                int index = row[x];
                if (index >= mapLength)
                {
                    throw new InvalidDataException("A TGA pixel is past its colour map's end.");
                }

                destRow[x] = Unsafe.Add(ref pal, index);
            }
        }
    }

    // The colour map as packed RGBA uints. Returns the last entry of a 32-bit map whose alpha is under half,
    // which SDL_image makes the one transparent colour; -1 with none.
    private static int ReadPalette(ReadOnlySpan<byte> map, int mapBits, Span<uint> palette)
    {
        int entry = (mapBits + 7) / 8;
        int transparent = -1;
        for (int colour = 0; colour * entry < map.Length; colour++)
        {
            int offset = colour * entry;
            if (entry == 2)
            {
                // Five bits a colour, left as the top five of eight: what SDL_image's map holds.
                int packed = map[offset] | (map[offset + 1] << 8);
                uint red = (uint)((packed >> 7) & 0xF8);
                uint green = (uint)((packed >> 2) & 0xF8);
                uint blue = (uint)((packed << 3) & 0xFF);
                palette[colour] = red | (green << 8) | (blue << 16) | 0xFF000000u;
            }
            else
            {
                uint red = map[offset + 2];
                uint green = map[offset + 1];
                uint blue = map[offset];
                if (entry == 4 && map[offset + 3] < 128)
                {
                    transparent = colour;
                }

                palette[colour] = red | (green << 8) | (blue << 16) | 0xFF000000u;
            }
        }

        return transparent;
    }

    private static uint FiveToEight(int value)
    {
        return (uint)((value << 3) | (value >> 2));
    }

    // Packets of up to 128 pixels: one pixel repeated, or that many as they are. A packet may run past a row's end.
    private static void ReadRunLength(ReadOnlySpan<byte> data, Span<byte> stored, int bytes)
    {
        const int Repeated = 0x80;
        int position = 0;
        int written = 0;
        while (written < stored.Length)
        {
            if (position >= data.Length)
            {
                throw new InvalidDataException("The TGA is cut short.");
            }

            int packet = data[position++];
            int count = (packet & 0x7F) + 1;
            int length = Math.Min(count * bytes, stored.Length - written);
            if ((packet & Repeated) != 0)
            {
                if (bytes > data.Length - position)
                {
                    throw new InvalidDataException("The TGA is cut short.");
                }

                ReadOnlySpan<byte> value = data.Slice(position, bytes);
                for (int index = 0; index < length; index++)
                {
                    stored[written + index] = value[index % bytes];
                }

                position += bytes;
            }
            else
            {
                if (length > data.Length - position)
                {
                    throw new InvalidDataException("The TGA is cut short.");
                }

                data.Slice(position, length).CopyTo(stored.Slice(written, length));
                position += length;
            }

            written += length;
        }
    }
}
