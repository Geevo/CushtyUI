using System.Buffers.Binary;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// A window icon from straight-alpha RGBA, as an icon resource Windows reads: a 32-bit DIB and its mask.
/// </summary>
internal static unsafe class Win32Icon
{
    private const int HeaderBytes = 40; // BITMAPINFOHEADER
    private const uint IconVersion = 0x00030000;

    /// <summary>The icon's handle, or 0 when Windows can't make one.</summary>
    public static nint Create(int width, int height, ReadOnlySpan<byte> rgba)
    {
        int maskStride = ((width + 31) / 32) * 4;
        int pixelBytes = width * height * 4;
        int size = HeaderBytes + pixelBytes + (maskStride * height);
        byte[] resource = new byte[size];
        Span<byte> header = resource;
        BinaryPrimitives.WriteInt32LittleEndian(header, HeaderBytes);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], height * 2); // the colours and the mask, stacked
        BinaryPrimitives.WriteInt16LittleEndian(header[12..], 1); // planes
        BinaryPrimitives.WriteInt16LittleEndian(header[14..], 32); // bits a pixel
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], pixelBytes + (maskStride * height));

        // Rows bottom to top, each pixel B, G, R, A. The mask has a bit for each, the leftmost highest, set where
        // nothing shows: what draws an icon by its mask alone has no alpha to go by. Such a pixel stays black, as the
        // mask's way of drawing turns over what is behind any other colour.
        Span<byte> pixels = resource.AsSpan(HeaderBytes, pixelBytes);
        Span<byte> mask = resource.AsSpan(HeaderBytes + pixelBytes);
        for (int row = 0; row < height; row++)
        {
            ReadOnlySpan<byte> source = rgba.Slice(row * width * 4, width * 4);
            Span<byte> target = pixels.Slice((height - 1 - row) * width * 4, width * 4);
            Span<byte> hidden = mask.Slice((height - 1 - row) * maskStride, maskStride);
            for (int x = 0; x < width; x++)
            {
                int at = x * 4;
                if (source[at + 3] == 0)
                {
                    hidden[x / 8] |= (byte)(0x80 >> (x % 8));
                    continue;
                }

                target[at] = source[at + 2];
                target[at + 1] = source[at + 1];
                target[at + 2] = source[at];
                target[at + 3] = source[at + 3];
            }
        }

        fixed (byte* bits = resource)
        {
            return Win32.CreateIconFromResourceEx(bits, (uint)size, 1, IconVersion, width, height, 0);
        }
    }
}
