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

    public Span<byte> Pixel(int x, int y) => Pixels.AsSpan((y * Width + x) * 4, 4);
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
        using var file = File.Create(path);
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
        using (var z = new ZLibStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            int stride = image.Width * 4;
            byte[] row = new byte[stride + 1];
            for (int y = 0; y < image.Height; y++)
            {
                // Filter 1 (Sub): small and deterministic.
                row[0] = 1;
                ReadOnlySpan<byte> src = image.Pixels.AsSpan(y * stride, stride);
                for (int i = 0; i < stride; i++) row[i + 1] = (byte)(src[i] - (i >= 4 ? src[i - 4] : 0));
                z.Write(row);
            }
        }
        WriteChunk(output, "IDAT"u8, raw.GetBuffer().AsSpan(0, (int)raw.Length));
        WriteChunk(output, "IEND"u8, default);
    }

    public static RgbaImage Load(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    public static RgbaImage Read(Stream input)
    {
        Span<byte> sig = stackalloc byte[8];
        input.ReadExactly(sig);
        if (!sig.SequenceEqual(Signature)) throw new InvalidDataException("Not a PNG file.");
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
                    throw new InvalidDataException("Only 8-bit, non-interlaced RGB or RGBA PNGs are supported.");
                channels = data[9] == 6 ? 4 : 3;
            }
            else if (type == 0x49444154) idat.Write(data); // IDAT
            else if (type == 0x49454E44) break;            // IEND
        }
        if (channels == 0) throw new InvalidDataException("PNG has no IHDR.");

        var image = new RgbaImage(width, height);
        int stride = width * channels;
        byte[] prev = new byte[stride], cur = new byte[stride];
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        for (int y = 0; y < height; y++)
        {
            int filter = z.ReadByte();
            z.ReadExactly(cur);
            Unfilter(filter, cur, prev, channels);
            Span<byte> dst = image.Pixels.AsSpan(y * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                dst[x * 4] = cur[x * channels];
                dst[x * 4 + 1] = cur[x * channels + 1];
                dst[x * 4 + 2] = cur[x * channels + 2];
                dst[x * 4 + 3] = channels == 4 ? cur[x * channels + 3] : (byte)255;
            }
            (prev, cur) = (cur, prev);
        }
        return image;
    }

    private static void Unfilter(int filter, Span<byte> cur, ReadOnlySpan<byte> prev, int bpp)
    {
        for (int i = 0; i < cur.Length; i++)
        {
            int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
            cur[i] = filter switch
            {
                0 => cur[i],
                1 => (byte)(cur[i] + a),
                2 => (byte)(cur[i] + b),
                3 => (byte)(cur[i] + ((a + b) >> 1)),
                4 => (byte)(cur[i] + Paeth(a, b, c)),
                _ => throw new InvalidDataException($"Bad PNG filter {filter}."),
            };
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, data.Length);
        output.Write(buf);
        output.Write(type);
        output.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, type), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(buf, crc);
        output.Write(buf);
    }

    private static uint[]? s_crcTable;

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        uint[] table = s_crcTable ??= MakeTable();
        foreach (byte b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
}

/// <summary>Result of comparing two images with a per-channel tolerance.</summary>
public readonly record struct ImageDiff(bool SameSize, int MaxDelta, int PixelsOverTolerance, int FirstX, int FirstY)
{
    public bool Within => SameSize && PixelsOverTolerance == 0;

    public override string ToString() => !SameSize ? "sizes differ"
        : PixelsOverTolerance == 0 ? $"match (max channel delta {MaxDelta})"
        : $"{PixelsOverTolerance} pixels over tolerance, max channel delta {MaxDelta}, first at ({FirstX}, {FirstY})";

    /// <summary>Compares per channel; a pixel is over tolerance if any channel differs by more than <paramref name="tolerance"/>.</summary>
    public static ImageDiff Compare(RgbaImage expected, RgbaImage actual, int tolerance, RgbaImage? diffOut = null)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height) return new ImageDiff(false, 255, -1, 0, 0);
        int max = 0, over = 0, fx = -1, fy = -1;
        byte[] e = expected.Pixels, a = actual.Pixels;
        for (int i = 0; i < e.Length; i += 4)
        {
            int d = 0;
            for (int c = 0; c < 4; c++) d = Math.Max(d, Math.Abs(e[i + c] - a[i + c]));
            max = Math.Max(max, d);
            bool bad = d > tolerance;
            if (bad && over++ == 0) { fx = i / 4 % expected.Width; fy = i / 4 / expected.Width; }
            if (diffOut != null)
            {
                // Grey copy of the expected image, with differences in red (over tolerance) or yellow (within).
                byte g = (byte)((e[i] + e[i + 1] + e[i + 2]) / 6 + 20);
                diffOut.Pixels[i] = bad ? (byte)255 : d > 0 ? (byte)255 : g;
                diffOut.Pixels[i + 1] = bad ? (byte)0 : d > 0 ? (byte)220 : g;
                diffOut.Pixels[i + 2] = bad ? (byte)0 : d > 0 ? (byte)0 : g;
                diffOut.Pixels[i + 3] = 255;
            }
        }
        return new ImageDiff(true, max, over, fx, fy);
    }
}
