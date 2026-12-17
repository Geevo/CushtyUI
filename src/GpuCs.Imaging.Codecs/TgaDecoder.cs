using System.Buffers.Binary;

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
        Span<byte> palette = stackalloc byte[256 * 4];
        int transparentIndex = -1;
        if (hasMap)
        {
            int entry = (mapBits + 7) / 8;
            if ((long)mapLength * entry > data.Length - position)
            {
                throw new InvalidDataException("The TGA is cut short.");
            }

            if (type == ColourMapped)
            {
                transparentIndex = ReadPalette(data.Slice(position, mapLength * entry), mapBits, palette);
            }

            position += mapLength * entry;
        }

        if (position > data.Length)
        {
            throw new InvalidDataException("The TGA is cut short.");
        }

        int bytes = (pixelBits + 7) / 8;
        byte[] stored = new byte[width * height * bytes];
        if (runLength)
        {
            ReadRunLength(data[position..], stored, bytes);
        }
        else
        {
            if (stored.Length > data.Length - position)
            {
                throw new InvalidDataException("The TGA is cut short.");
            }

            data.Slice(position, stored.Length).CopyTo(stored);
        }

        byte[] rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            int storedRow = topDown ? y : height - 1 - y;
            ReadOnlySpan<byte> row = stored.AsSpan(storedRow * width * bytes, width * bytes);
            Span<byte> destination = rgba.AsSpan(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                ReadOnlySpan<byte> source = row.Slice(x * bytes, bytes);
                Span<byte> pixel = destination.Slice(x * 4, 4);
                switch (type)
                {
                    case Greyscale:
                        pixel[0] = source[0];
                        pixel[1] = source[0];
                        pixel[2] = source[0];
                        pixel[3] = 255;
                        break;

                    case ColourMapped:
                        if (source[0] >= mapLength)
                        {
                            throw new InvalidDataException("A TGA pixel is past its colour map's end.");
                        }

                        palette.Slice(source[0] * 4, 4).CopyTo(pixel);
                        pixel[3] = source[0] == transparentIndex ? (byte)0 : (byte)255;
                        break;

                    default:
                        ReadColour(source, pixel);
                        break;
                }
            }
        }

        return new DecodedImage(width, height, rgba);
    }

    // The colour map as RGBA. Returns the last entry of a 32-bit map whose alpha is under half, which SDL_image
    // makes the one transparent colour; -1 with none.
    private static int ReadPalette(ReadOnlySpan<byte> map, int mapBits, Span<byte> palette)
    {
        int entry = (mapBits + 7) / 8;
        int transparent = -1;
        for (int colour = 0; colour * entry < map.Length; colour++)
        {
            ReadOnlySpan<byte> source = map.Slice(colour * entry, entry);
            Span<byte> destination = palette.Slice(colour * 4, 4);
            if (entry == 2)
            {
                // Five bits a colour, left as the top five of eight: what SDL_image's map holds.
                int packed = source[0] | (source[1] << 8);
                destination[0] = (byte)((packed >> 7) & 0xF8);
                destination[1] = (byte)((packed >> 2) & 0xF8);
                destination[2] = (byte)(packed << 3);
            }
            else
            {
                destination[0] = source[2];
                destination[1] = source[1];
                destination[2] = source[0];
                if (entry == 4 && source[3] < 128)
                {
                    transparent = colour;
                }
            }

            destination[3] = 255;
        }

        return transparent;
    }

    private static void ReadColour(ReadOnlySpan<byte> source, Span<byte> pixel)
    {
        if (source.Length == 2)
        {
            // Five bits a colour, the sixteenth bit not used, each spread over eight.
            int packed = source[0] | (source[1] << 8);
            pixel[0] = FiveToEight((packed >> 10) & 0x1F);
            pixel[1] = FiveToEight((packed >> 5) & 0x1F);
            pixel[2] = FiveToEight(packed & 0x1F);
            pixel[3] = 255;
            return;
        }

        pixel[0] = source[2];
        pixel[1] = source[1];
        pixel[2] = source[0];
        pixel[3] = source.Length == 4 ? source[3] : (byte)255;
    }

    private static byte FiveToEight(int value)
    {
        return (byte)((value << 3) | (value >> 2));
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
                if (count * bytes > data.Length - position)
                {
                    throw new InvalidDataException("The TGA is cut short.");
                }

                data.Slice(position, length).CopyTo(stored[written..]);
                position += count * bytes;
            }

            written += length;
        }
    }
}
