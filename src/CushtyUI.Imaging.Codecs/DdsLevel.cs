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

/// <summary>
/// A validated range of compressed blocks in a DDS file. ImageWidth and ImageHeight give the original
/// dimensions for layout. Width and Height count visible texels in the selected mip. Offset and Length
/// locate its bytes and RowBytes includes the last block's padding.
/// </summary>
internal readonly record struct DdsLevel(
    int ImageWidth, int ImageHeight, int Width, int Height, BlockFormat Format, bool StraightAlpha,
    int Offset, int RowBytes, int Length)
{
    /// <summary>The selected mip alone, without the header or any adjacent levels.</summary>
    public ReadOnlySpan<byte> Blocks(ReadOnlySpan<byte> file) => file.Slice(Offset, Length);

    // Choose the smallest complete mip that covers the requested physical size. A missing size means level zero.
    public static DdsLevel Read(ReadOnlySpan<byte> data, long maxPixels, int targetWidth = 0, int targetHeight = 0)
    {
        static uint Word(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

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
        // Every visible texel is overwritten, including those in partial edge blocks.
        byte[] rgba = GC.AllocateUninitializedArray<byte>(Width * Height * 4);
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
                int stride = Width * 4;
                Span<byte> output = rgba[((y * stride) + (x * 4))..];
                if (x + 4 <= Width && y + 4 <= Height)
                {
                    // A whole block is four fixed-size copies. Only the last row or column can need clipping.
                    tile[..16].CopyTo(output);
                    tile[16..32].CopyTo(output[stride..]);
                    tile[32..48].CopyTo(output[(stride * 2)..]);
                    tile[48..].CopyTo(output[(stride * 3)..]);
                    continue;
                }

                int rowBytes = Math.Min(4, Width - x) * 4;
                for (int row = 0; row < 4 && y + row < Height; row++)
                {
                    tile.Slice(row * 16, rowBytes).CopyTo(output[(row * stride)..]);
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

        byte opacity = separateAlpha ? (byte)0 : (byte)255;
        palette[3] = opacity;
        palette[7] = opacity;
        palette[11] = opacity;
        palette[15] = transparent ? (byte)0 : opacity;
        Span<byte> alpha = stackalloc byte[8];
        ulong alphaIndices = 0;
        if (separateAlpha)
        {
            AlphaPalette(block, alpha);
            alphaIndices = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
        }

        if (BlockPixels.Supported)
        {
            BlockPixels.DecodeDxt(tile, palette, indices, separateAlpha ? alpha : [], alphaIndices);
            return;
        }

        for (int pixel = 0; pixel < 16; pixel++)
        {
            palette.Slice((int)(indices & 3) * 4, 4).CopyTo(tile[(pixel * 4)..]);
            indices >>= 2;
            if (separateAlpha)
            {
                tile[(pixel * 4) + 3] = alpha[(int)(alphaIndices & 7)];
                alphaIndices >>= 3;
            }
        }
    }

    private static void Expand565(int value, Span<byte> colour)
    {
        int red = value >> 11, green = (value >> 5) & 63, blue = value & 31;
        colour[0] = (byte)((red << 3) | (red >> 2));
        colour[1] = (byte)((green << 2) | (green >> 4));
        colour[2] = (byte)((blue << 3) | (blue >> 2));
    }

    private static void AlphaPalette(ReadOnlySpan<byte> block, Span<byte> alpha)
    {
        alpha[0] = block[0];
        alpha[1] = block[1];
        alpha[6] = 0;
        alpha[7] = 255;
        if (alpha[0] > alpha[1])
        {
            for (int i = 1; i < 7; i++)
            {
                int mix = ((7 - i) * alpha[0]) + (i * alpha[1]);
                alpha[i + 1] = (byte)((mix + 3) / 7);
            }
        }
        else
        {
            for (int i = 1; i < 5; i++)
            {
                int mix = ((5 - i) * alpha[0]) + (i * alpha[1]);
                alpha[i + 1] = (byte)((mix + 2) / 5);
            }
        }
    }
}
