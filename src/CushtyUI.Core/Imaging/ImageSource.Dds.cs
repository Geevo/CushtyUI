using System.Buffers.Binary;

namespace CushtyUI.Imaging;

// The DXGI format numbers in a DDS header are also the ones Direct3D takes for the texture.
internal enum BlockFormat
{
    Unsupported = 0,
    Bc1 = 71,
    Bc3 = 77,
    Bc7 = 98,
}

public sealed partial class ImageSource
{
    internal sealed record DdsLevel(BlockFormat Format, int RowBytes, byte[] Blocks, bool StraightAlpha);

    internal DdsLevel? Compressed { get; private init; }

    /// <summary>Storage retained for re-upload after device loss. Zero for a regular image.</summary>
    public int BlockBytes => Compressed?.Blocks.Length ?? 0;

    /// <summary>
    /// Copies the smallest BC1, BC3 or BC7 level of a 2D DDS that covers <paramref name="targetWidth"/> by
    /// <paramref name="targetHeight"/> physical pixels, or the full image if smaller. RGB values are display
    /// bytes and unspecified alpha is straight. Returns null for unsupported data, a level over 8 MiB or
    /// either dimension over four times its target. Only Direct3D 11 draws these images. Use a decoded
    /// image for other renderers or <see cref="SavePng"/>.
    /// </summary>
    public static ImageSource? FromDds(ReadOnlySpan<byte> data, int targetWidth, int targetHeight)
    {
        static uint Word(ReadOnlySpan<byte> bytes, int offset) =>
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

        const int HeaderBytes = 128; // Four-byte signature and a 124-byte header.
        const int ExtendedHeaderBytes = HeaderBytes + 20;
        const uint FourCc = 4;
        const uint CubeOrVolume = 0x20fe00;
        if (targetWidth < 1 || targetHeight < 1 || data.Length < HeaderBytes || !data.StartsWith("DDS "u8) ||
            Word(data, 4) != 124 || Word(data, 76) != 32 || (Word(data, 80) & FourCc) == 0 ||
            (Word(data, 112) & CubeOrVolume) != 0 || Word(data, 24) > 1)
        {
            return null;
        }

        int width = (int)Word(data, 16);
        int height = (int)Word(data, 12);
        uint levels = Math.Max(1u, Word(data, 28));
        // The largest Direct3D 11 texture is 16384 pixels across, with 15 levels down to one pixel.
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || levels > 15)
        {
            return null;
        }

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
                    return null;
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
                    return null;
                }

                straightAlpha = alphaMode != 2;
                offset = ExtendedHeaderBytes;
                break;
            default:
                return null;
        }

        const int MaxUploadBytes = 8 * 1024 * 1024;
        const long MaxReduction = 4;
        int blockBytes = format == BlockFormat.Bc1 ? 8 : 16;
        for (int level = 0; ; level++)
        {
            // Even the smallest mip takes a whole 4 by 4 block.
            int blocksAcross = (width + 3) / 4;
            int rowBytes = blocksAcross * blockBytes;
            int bytes = rowBytes * ((height + 3) / 4);
            if (bytes > data.Length - offset)
            {
                return null;
            }

            int nextWidth = Math.Max(1, width / 2);
            int nextHeight = Math.Max(1, height / 2);
            if (level + 1 == levels || nextWidth < targetWidth || nextHeight < targetHeight)
            {
                // Bound both the size of an individual upload and undersampling when no suitable mip exists.
                if (bytes > MaxUploadBytes ||
                    width > MaxReduction * targetWidth || height > MaxReduction * targetHeight)
                {
                    return null;
                }

                var blocks = new DdsLevel(format, rowBytes, data.Slice(offset, bytes).ToArray(), straightAlpha);
                var source = new ImageSource(1, null)
                {
                    Compressed = blocks,
                    PixelWidth = width,
                    PixelHeight = height,
                    _state = ImageState.Ready,
                };
                source._done.Set();
                return source;
            }

            offset += bytes;
            width = nextWidth;
            height = nextHeight;
        }
    }
}
