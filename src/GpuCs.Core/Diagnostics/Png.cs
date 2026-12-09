using System.Buffers.Binary;
using System.IO.Compression;

namespace GpuCs.Diagnostics;

/// <summary>An 8-bit RGBA image: rows top to bottom, 4 bytes per pixel.</summary>
public sealed class RgbaImage
{
    public RgbaImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public Span<byte> Pixel(int x, int y) => Pixels.AsSpan(((y * Width) + x) * 4, 4);
}

/// <summary>
/// Minimal PNG encoder and decoder for test images (8-bit RGBA and RGB, non-interlaced), built on the
/// runtime's zlib: no native dependency. Not for arbitrary PNGs: palette, 16-bit and interlaced images
/// are rejected.
/// </summary>
public static class Png
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void Save(RgbaImage image, string path)
    {
        using FileStream file = File.Create(path);
        Write(image, file);
    }

    public static void Write(RgbaImage image, Stream output)
    {
        output.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], image.Height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        ihdr[10] = ihdr[11] = ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        var raw = new MemoryStream();
        using (var deflate = new ZLibStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            int stride = image.Width * 4;
            byte[] row = new byte[stride + 1];
            for (int y = 0; y < image.Height; y++)
            {
                // Filter 1 (Sub): small and deterministic.
                row[0] = 1;
                ReadOnlySpan<byte> source = image.Pixels.AsSpan(y * stride, stride);
                for (int i = 0; i < stride; i++)
                {
                    row[i + 1] = (byte)(source[i] - (i >= 4 ? source[i - 4] : 0));
                }

                deflate.Write(row);
            }
        }

        WriteChunk(output, "IDAT"u8, raw.GetBuffer().AsSpan(0, (int)raw.Length));
        WriteChunk(output, "IEND"u8, default);
    }

    public static RgbaImage Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Read(file);
    }

    public static RgbaImage Read(Stream input)
    {
        Span<byte> signature = stackalloc byte[8];
        input.ReadExactly(signature);
        if (!signature.SequenceEqual(Signature))
        {
            throw new InvalidDataException("Not a PNG file.");
        }

        int width = 0, height = 0, channels = 0;
        var idat = new MemoryStream();
        Span<byte> header = stackalloc byte[8];
        while (true)
        {
            input.ReadExactly(header);
            int length = BinaryPrimitives.ReadInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            byte[] data = new byte[length];
            input.ReadExactly(data);
            input.ReadExactly(header[..4]); // CRC (not checked)
            if (type == 0x49484452) // IHDR
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4));
                if (data[8] != 8 || data[12] != 0 || data[9] is not (2 or 6))
                {
                    throw new InvalidDataException("Only 8-bit, non-interlaced RGB or RGBA PNGs are supported.");
                }

                channels = data[9] == 6 ? 4 : 3;
            }
            else if (type == 0x49444154)
            {
                idat.Write(data); // IDAT
            }
            else if (type == 0x49454E44)
            {
                break;            // IEND
            }
        }

        if (channels == 0)
        {
            throw new InvalidDataException("PNG has no IHDR.");
        }

        var image = new RgbaImage(width, height);
        int stride = width * channels;
        byte[] prev = new byte[stride], cur = new byte[stride];
        idat.Position = 0;
        using var inflate = new ZLibStream(idat, CompressionMode.Decompress);
        for (int y = 0; y < height; y++)
        {
            int filter = inflate.ReadByte();
            inflate.ReadExactly(cur);
            Unfilter(filter, cur, prev, channels);
            Span<byte> target = image.Pixels.AsSpan(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                target[x * 4] = cur[x * channels];
                target[(x * 4) + 1] = cur[(x * channels) + 1];
                target[(x * 4) + 2] = cur[(x * channels) + 2];
                target[(x * 4) + 3] = channels == 4 ? cur[(x * channels) + 3] : (byte)255;
            }

            (prev, cur) = (cur, prev);
        }

        return image;
    }

    private static void Unfilter(int filter, Span<byte> current, ReadOnlySpan<byte> previous, int bytesPerPixel)
    {
        for (int i = 0; i < current.Length; i++)
        {
            int left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
            int above = previous[i];
            int aboveLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
            current[i] = filter switch
            {
                0 => current[i],
                1 => (byte)(current[i] + left),
                2 => (byte)(current[i] + above),
                3 => (byte)(current[i] + ((left + above) >> 1)),
                4 => (byte)(current[i] + Paeth(left, above, aboveLeft)),
                _ => throw new InvalidDataException($"Bad PNG filter {filter}."),
            };
        }
    }

    private static int Paeth(int left, int above, int aboveLeft)
    {
        int estimate = left + above - aboveLeft;
        int toLeft = Math.Abs(estimate - left);
        int toAbove = Math.Abs(estimate - above);
        int toAboveLeft = Math.Abs(estimate - aboveLeft);
        if (toLeft <= toAbove && toLeft <= toAboveLeft)
        {
            return left;
        }

        return toAbove <= toAboveLeft ? above : aboveLeft;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        output.Write(type);
        output.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }

    private static uint[]? s_crcTable;

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        uint[] table = s_crcTable ??= MakeTable();
        foreach (byte value in data)
        {
            crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            uint crc = index;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }

            table[index] = crc;
        }

        return table;
    }
}

/// <summary>Result of comparing two images with a per-channel tolerance.</summary>
public readonly record struct ImageDiff(bool SameSize, int MaxDelta, int PixelsOverTolerance, int FirstX, int FirstY)
{
    public bool Within => SameSize && PixelsOverTolerance == 0;

    public override string ToString()
    {
        if (!SameSize)
        {
            return "sizes differ";
        }

        if (PixelsOverTolerance == 0)
        {
            return $"match (max channel delta {MaxDelta})";
        }

        return $"{PixelsOverTolerance} pixels over tolerance, max channel delta {MaxDelta}, "
            + $"first at ({FirstX}, {FirstY})";
    }

    /// <summary>
    /// Compares per channel; a pixel is over tolerance if any channel differs by more than
    /// <paramref name="tolerance"/>.
    /// </summary>
    public static ImageDiff Compare(RgbaImage expected, RgbaImage actual, int tolerance, RgbaImage? diffOut = null)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            return new ImageDiff(false, 255, -1, 0, 0);
        }

        int max = 0, over = 0, fx = -1, fy = -1;
        byte[] want = expected.Pixels, got = actual.Pixels;
        for (int i = 0; i < want.Length; i += 4)
        {
            int delta = 0;
            for (int channel = 0; channel < 4; channel++)
            {
                delta = Math.Max(delta, Math.Abs(want[i + channel] - got[i + channel]));
            }

            max = Math.Max(max, delta);
            bool bad = delta > tolerance;
            if (bad && over++ == 0)
            {
                fx = i / 4 % expected.Width;
                fy = i / 4 / expected.Width;
            }

            if (diffOut != null)
            {
                // Grey copy of the expected image, with differences in red (over tolerance) or yellow (within).
                byte grey = (byte)(((want[i] + want[i + 1] + want[i + 2]) / 6) + 20);
                (byte red, byte green, byte blue) = (bad, delta > 0) switch
                {
                    (true, _) => ((byte)255, (byte)0, (byte)0),
                    (false, true) => ((byte)255, (byte)220, (byte)0),
                    (false, false) => (grey, grey, grey),
                };
                diffOut.Pixels[i] = red;
                diffOut.Pixels[i + 1] = green;
                diffOut.Pixels[i + 2] = blue;
                diffOut.Pixels[i + 3] = 255;
            }
        }

        return new ImageDiff(true, max, over, fx, fy);
    }
}
