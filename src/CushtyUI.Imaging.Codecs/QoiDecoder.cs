using System.Buffers.Binary;

namespace CushtyUI.Imaging.Codecs;

/// <summary>
/// QOI, the Quite OK Image format, from its one-page specification: each pixel is the one before, one seen
/// lately, a small difference from the one before, or spelled out.
/// </summary>
internal static class QoiDecoder
{
    private const int HeaderLength = 14;

    // The eight bytes every file ends with, which are not pixels.
    private const int EndMarkerLength = 8;
    private const int SeenPixels = 64;

    private const byte ChunkRgb = 0xFE;
    private const byte ChunkRgba = 0xFF;
    private const byte ChunkMask = 0xC0;
    private const byte ChunkIndex = 0x00;
    private const byte ChunkDifference = 0x40;
    private const byte ChunkLuma = 0x80;

    public static bool Matches(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("qoif"u8);
    }

    public static DecodedImage Decode(ReadOnlySpan<byte> data, long maxPixels)
    {
        if (data.Length < HeaderLength + EndMarkerLength || !Matches(data))
        {
            throw new InvalidDataException("Not a QOI file.");
        }

        uint statedWidth = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        uint statedHeight = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        int channels = data[12];
        int colourSpace = data[13];
        if (statedWidth == 0 || statedHeight == 0 || channels is < 3 or > 4 || colourSpace > 1)
        {
            throw new InvalidDataException("The QOI file's header is wrong.");
        }

        ImageCodec.CheckSize(statedWidth, statedHeight, maxPixels);
        int width = (int)statedWidth;
        int height = (int)statedHeight;
        byte[] rgba = new byte[width * height * 4];
        Span<uint> seen = stackalloc uint[SeenPixels];
        seen.Clear();

        // As the specification starts: opaque black before the first pixel.
        byte red = 0;
        byte green = 0;
        byte blue = 0;
        byte alpha = 255;
        int run = 0;
        int position = HeaderLength;
        int end = data.Length - EndMarkerLength;
        for (int pixel = 0; pixel < rgba.Length; pixel += 4)
        {
            if (run > 0)
            {
                run--;
            }
            else if (position < end)
            {
                byte op = data[position++];
                if (op == ChunkRgb && end - position >= 3)
                {
                    red = data[position];
                    green = data[position + 1];
                    blue = data[position + 2];
                    position += 3;
                }
                else if (op == ChunkRgba && end - position >= 4)
                {
                    red = data[position];
                    green = data[position + 1];
                    blue = data[position + 2];
                    alpha = data[position + 3];
                    position += 4;
                }
                else if (op is ChunkRgb or ChunkRgba)
                {
                    throw new InvalidDataException("The QOI file is cut short.");
                }
                else
                {
                    switch (op & ChunkMask)
                    {
                        case ChunkIndex:
                            {
                                uint packed = seen[op];
                                red = (byte)packed;
                                green = (byte)(packed >> 8);
                                blue = (byte)(packed >> 16);
                                alpha = (byte)(packed >> 24);
                                break;
                            }

                        case ChunkDifference:
                            red += (byte)(((op >> 4) & 3) - 2);
                            green += (byte)(((op >> 2) & 3) - 2);
                            blue += (byte)((op & 3) - 2);
                            break;

                        case ChunkLuma:
                            {
                                if (position >= end)
                                {
                                    throw new InvalidDataException("The QOI file is cut short.");
                                }

                                int second = data[position++];
                                int greenChange = (op & 0x3F) - 32;
                                red += (byte)(greenChange - 8 + ((second >> 4) & 0x0F));
                                green += (byte)greenChange;
                                blue += (byte)(greenChange - 8 + (second & 0x0F));
                                break;
                            }

                        default:
                            run = op & 0x3F;
                            break;
                    }
                }

                int slot = ((red * 3) + (green * 5) + (blue * 7) + (alpha * 11)) % SeenPixels;
                seen[slot] = red | ((uint)green << 8) | ((uint)blue << 16) | ((uint)alpha << 24);
            }

            // Past the data's end the last pixel goes on, as the reference decoder has it.
            rgba[pixel] = red;
            rgba[pixel + 1] = green;
            rgba[pixel + 2] = blue;
            rgba[pixel + 3] = alpha;
        }

        return new DecodedImage(width, height, rgba);
    }
}
