using System.Buffers.Binary;
using System.Numerics;

namespace CushtyUI.Imaging.Codecs;

// The DXGI format numbers in a DDS header are also the ones Direct3D takes for the texture.
internal enum BlockFormat
{
    Unsupported = 0,
    Bc1 = 71,
    Bc3 = 77,
    Bc7 = 98,
}

// The level covers Width by Height pixels. Layout still sees the dimensions in the file's header.
internal readonly record struct DdsLevel(
    int ImageWidth, int ImageHeight, int Width, int Height, BlockFormat Format, bool StraightAlpha,
    int Offset, int RowBytes, int Length)
{
    public ReadOnlySpan<byte> Blocks(ReadOnlySpan<byte> file) => file.Slice(Offset, Length);

    // Choose the smallest complete mip that covers the requested physical size. A missing size means level zero.
    public static DdsLevel Read(ReadOnlySpan<byte> data, long maxPixels, int targetWidth = 0, int targetHeight = 0)
    {
        static uint Word(ReadOnlySpan<byte> bytes, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

        const int HeaderBytes = 128; // Four-byte signature and a 124-byte header.
        const int ExtendedHeaderBytes = HeaderBytes + 20;
        const uint FourCc = 4;
        const uint CubeOrVolume = 0x20fe00;
        if (data.Length < HeaderBytes || !data.StartsWith("DDS "u8) ||
            Word(data, 4) != 124 || Word(data, 76) != 32 || (Word(data, 80) & FourCc) == 0 ||
            (Word(data, 112) & CubeOrVolume) != 0 || Word(data, 24) > 1)
        {
            throw new InvalidDataException("Expected a single block-compressed 2D DDS texture.");
        }

        int width = (int)Word(data, 16);
        int height = (int)Word(data, 12);
        uint levels = Math.Max(1u, Word(data, 28));
        // The largest Direct3D 11 texture is 16384 pixels across, with 15 levels down to one pixel.
        if (width is < 1 or > 16384 || height is < 1 or > 16384 ||
            levels > 1 + BitOperations.Log2((uint)Math.Max(width, height)))
        {
            throw new InvalidDataException("Invalid DDS dimensions or mip count.");
        }

        ImageCodec.CheckSize(width, height, maxPixels);
        int imageWidth = width, imageHeight = height;
        int offset = HeaderBytes;
        BlockFormat format;
        bool straightAlpha = true;
        switch (Word(data, 84))
        {
            case 0x31545844: // DXT1
                format = BlockFormat.Bc1;
                break;
            case 0x35545844: // DXT5
                format = BlockFormat.Bc3;
                break;
            case 0x30315844: // DX10
                // One 2D texture, without the cube flag or an array of slices.
                if (data.Length < ExtendedHeaderBytes || Word(data, 132) != 3 ||
                    (Word(data, 136) & 4) != 0 || Word(data, 140) != 1)
                {
                    throw new InvalidDataException("Expected one 2D DDS texture with a DX10 header.");
                }

                // Typeless, UNORM and sRGB files all supply display bytes.
                format = Word(data, 128) switch
                {
                    70 or 71 or 72 => BlockFormat.Bc1,
                    76 or 77 or 78 => BlockFormat.Bc3,
                    97 or 98 or 99 => BlockFormat.Bc7,
                    _ => BlockFormat.Unsupported,
                };
                uint alphaMode = Word(data, 144) & 7; // Unknown, straight, premultiplied or opaque.
                if (format == BlockFormat.Unsupported || alphaMode > 3)
                {
                    throw new InvalidDataException("Unsupported DDS block format or alpha mode.");
                }

                straightAlpha = alphaMode != 2;
                offset = ExtendedHeaderBytes;
                break;
            default:
                throw new InvalidDataException("Expected DXT1, DXT5 or DX10 blocks in the DDS.");
        }

        int blockBytes = format == BlockFormat.Bc1 ? 8 : 16;
        for (int level = 0; ; level++)
        {
            // Even the smallest mip takes a whole 4 by 4 block.
            int blocksAcross = (width + 3) / 4;
            int rowBytes = blocksAcross * blockBytes;
            int bytes = rowBytes * ((height + 3) / 4);
            if (bytes > data.Length - offset)
            {
                throw new InvalidDataException("The DDS ends before the selected mip is complete.");
            }

            int nextWidth = Math.Max(1, width / 2);
            int nextHeight = Math.Max(1, height / 2);
            if (level + 1 == levels || (targetWidth == 0 && targetHeight == 0) ||
                nextWidth < targetWidth || nextHeight < targetHeight)
            {
                return new DdsLevel(imageWidth, imageHeight, width, height, format, straightAlpha,
                    offset, rowBytes, bytes);
            }

            offset += bytes;
            width = nextWidth;
            height = nextHeight;
        }
    }

    // Decode a block at a time, cropping the unused texels of partial blocks at the right and bottom edges.
    public byte[] Decode(ReadOnlySpan<byte> blocks, bool keepAlphaMode = false)
    {
        byte[] rgba = new byte[Width * Height * 4];
        DecodeInto(blocks, rgba, keepAlphaMode);
        return rgba;
    }

    public void DecodeInto(ReadOnlySpan<byte> blocks, Span<byte> rgba, bool keepAlphaMode = false)
    {
        int blockBytes = Format == BlockFormat.Bc1 ? 8 : 16;
        Span<byte> tile = stackalloc byte[4 * 4 * 4];
        for (int y = 0; y < Height; y += 4)
        {
            for (int x = 0; x < Width; x += 4)
            {
                if (Format == BlockFormat.Bc7)
                {
                    Bc7Decoder.Decode(blocks[..16], tile);
                }
                else
                {
                    DecodeDxt(blocks[..blockBytes], tile);
                }

                blocks = blocks[blockBytes..];
                int rowBytes = Math.Min(4, Width - x) * 4;
                for (int row = 0; row < 4 && y + row < Height; row++)
                {
                    int offset = (((y + row) * Width) + x) * 4;
                    tile.Slice(row * 16, rowBytes).CopyTo(rgba[offset..]);
                }
            }
        }

        if (!StraightAlpha && !keepAlphaMode)
        {
            DecodedImage.Unpremultiply(rgba);
        }
    }

    // DXT1 and DXT5 end in a pair of RGB565 colours followed by 16 two-bit indices. Only DXT1 can use
    // the fourth index for transparent black. DXT5 has its own alpha palette before the colours.
    private static void DecodeDxt(ReadOnlySpan<byte> block, Span<byte> tile)
    {
        ReadOnlySpan<byte> colours = block[^8..];
        int first = BinaryPrimitives.ReadUInt16LittleEndian(colours);
        int second = BinaryPrimitives.ReadUInt16LittleEndian(colours[2..]);
        uint indices = BinaryPrimitives.ReadUInt32LittleEndian(colours[4..]);
        bool separateAlpha = block.Length == 16;
        bool transparent = !separateAlpha && first <= second;
        Span<byte> palette = stackalloc byte[16];
        Expand565(first, palette);
        Expand565(second, palette[4..]);
        for (int channel = 0; channel < 3; channel++)
        {
            int start = palette[channel], end = palette[channel + 4];
            if (transparent)
            {
                palette[channel + 8] = (byte)((start + end) / 2);
                palette[channel + 12] = 0;
            }
            else
            {
                palette[channel + 8] = (byte)(((2 * start) + end + 1) / 3);
                palette[channel + 12] = (byte)((start + (2 * end) + 1) / 3);
            }
        }

        palette[3] = palette[7] = palette[11] = 255;
        palette[15] = transparent ? (byte)0 : (byte)255;
        for (int pixel = 0; pixel < 16; pixel++)
        {
            palette.Slice((int)(indices & 3) * 4, 4).CopyTo(tile[(pixel * 4)..]);
            indices >>= 2;
        }

        if (separateAlpha)
        {
            DecodeAlpha(block, tile);
        }
    }

    private static void Expand565(int value, Span<byte> colour)
    {
        int red = value >> 11, green = (value >> 5) & 63, blue = value & 31;
        colour[0] = (byte)((red << 3) | (red >> 2));
        colour[1] = (byte)((green << 2) | (green >> 4));
        colour[2] = (byte)((blue << 3) | (blue >> 2));
    }

    private static void DecodeAlpha(ReadOnlySpan<byte> block, Span<byte> tile)
    {
        Span<byte> alpha = stackalloc byte[8];
        alpha[0] = block[0];
        alpha[1] = block[1];
        alpha[6] = 0;
        alpha[7] = 255;
        int steps = alpha[0] > alpha[1] ? 7 : 5;
        for (int i = 1; i < steps; i++)
        {
            int mix = ((steps - i) * alpha[0]) + (i * alpha[1]);
            alpha[i + 1] = (byte)((mix + (steps / 2)) / steps);
        }

        ulong indices = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
        for (int channel = 3; channel < tile.Length; channel += 4)
        {
            tile[channel] = alpha[(int)(indices & 7)];
            indices >>= 3;
        }
    }
}
