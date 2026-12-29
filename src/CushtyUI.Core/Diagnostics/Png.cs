using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using CushtyUI.Imaging.Codecs;
using AdvSimd = System.Runtime.Intrinsics.Arm.AdvSimd;

namespace CushtyUI.Diagnostics;

/// <summary>An 8-bit RGBA image: rows top to bottom, 4 bytes per pixel.</summary>
public sealed class RgbaImage
{
    /// <summary>A transparent image of this size, in pixels.</summary>
    public RgbaImage(int width, int height) : this(width, height, null) { }

    // A supplied array belongs to this image and holds exactly four bytes per pixel.
    internal RgbaImage(int width, int height, byte[]? pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[width * height * 4];
    }

    /// <summary>How wide it is, in pixels.</summary>
    public int Width { get; }
    /// <summary>How high it is, in pixels.</summary>
    public int Height { get; }
    /// <summary>Red, green, blue and alpha, a byte each, for every pixel of the top row and then those below.</summary>
    public byte[] Pixels { get; }

    /// <summary>The four bytes of one pixel, to read or write.</summary>
    public Span<byte> Pixel(int x, int y) => Pixels.AsSpan(((y * Width) + x) * 4, 4);
}

/// <summary>
/// PNG for the headless tools and the tests: written as 8-bit RGB, or RGBA where it isn't opaque, with
/// CushtyUI's own compressor (<see cref="Deflate"/>), read with its PNG decoder, so neither brings the runtime's zlib
/// into an executable.
/// </summary>
public static class Png
{
    // A 1080p window fits. Don't retain a very large photo in the shared pool.
    private const int MaxPooledBytes = 8 * 1024 * 1024;

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Whether these are a PNG file's bytes, by how they start.</summary>
    internal static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    /// <summary>Writes the image to a PNG file, over any there.</summary>
    public static void Save(RgbaImage image, string path)
    {
        using FileStream file = File.Create(path);
        Write(image, file);
    }

    /// <summary>Writes the image as a PNG to a stream.</summary>
    public static void Write(RgbaImage image, Stream output) =>
        Write(image, output, Deflate.Compress);

    /// <summary>The image as a PNG file's bytes.</summary>
    internal static byte[] Encode(RgbaImage image)
    {
        int channels = IsOpaque(image.Pixels) ? 3 : 4;
        byte[] compressed = Compress(image, channels, Deflate.Compress);
        const int Overhead = 8 + 13 + (3 * 12); // signature, header fields and three chunk envelopes
        byte[] result = GC.AllocateUninitializedArray<byte>(checked(Overhead + compressed.Length));
        using var file = new MemoryStream(result);
        WriteChunks(image, file, channels, compressed);
        return result;
    }

    /// <summary>Written with a compressor of the caller's, giving a zlib stream: the tests' goldens take a stronger
    /// one.</summary>
    internal static void Write(RgbaImage image, Stream output, Func<ReadOnlyMemory<byte>, byte[]> compress)
    {
        int channels = IsOpaque(image.Pixels) ? 3 : 4;
        WriteChunks(image, output, channels, Compress(image, channels, compress));
    }

    private static void WriteChunks(RgbaImage image, Stream output, int channels, byte[] compressed)
    {
        output.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], image.Height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = channels == 3 ? (byte)2 : (byte)6;  // RGB or RGBA
        ihdr[10] = ihdr[11] = ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);
        WriteChunk(output, "IDAT"u8, compressed);
        WriteChunk(output, "IEND"u8, default);
    }

    private static byte[] Compress(RgbaImage image, int channels, Func<ReadOnlyMemory<byte>, byte[]> compress)
    {
        // Filter 0 (none) on each row: a window is flat colour and repeated glyphs, which compress best as they are.
        int stride = checked((image.Width * channels) + 1);
        int length = checked(stride * image.Height);
        byte[] rows = length <= MaxPooledBytes
            ? ArrayPool<byte>.Shared.Rent(length)
            : GC.AllocateUninitializedArray<byte>(length);
        try
        {
            for (int y = 0; y < image.Height; y++)
            {
                rows[y * stride] = 0;
                Span<byte> row = rows.AsSpan((y * stride) + 1, stride - 1);
                ReadOnlySpan<byte> source = image.Pixels.AsSpan(y * image.Width * 4, image.Width * 4);
                if (channels == 4)
                {
                    source.CopyTo(row);
                }
                else
                {
                    PackRgb(source, row);
                }
            }

            return compress(rows.AsMemory(0, length));
        }
        finally
        {
            if (length <= MaxPooledBytes)
            {
                ArrayPool<byte>.Shared.Return(rows);
            }
        }
    }

    private static void PackRgb(ReadOnlySpan<byte> source, Span<byte> row)
    {
        // Baseline x64 NativeAOT supports Vector128 but can lower a byte shuffle to a software loop.
        if (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported)
        {
            // Keep twelve bytes of each sixteen. The next store overwrites the spare four, even at the tail.
            var rgb = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0, 0, 0, 0);
            while (row.Length >= 16)
            {
                var pixels = Vector128.Create(source);
                var packed = Ssse3.IsSupported ? Ssse3.Shuffle(pixels, rgb) : Vector128.Shuffle(pixels, rgb);
                packed.CopyTo(row);
                source = source[16..];
                row = row[12..];
            }
        }

        for (int i = 0; i < source.Length / 4; i++)
        {
            source.Slice(i * 4, 3).CopyTo(row[(i * 3)..]);
        }
    }

    private static bool IsOpaque(ReadOnlySpan<byte> pixels)
    {
        if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            var mask = Vector.AsVectorByte(new Vector<uint>(0xff000000u));
            while (pixels.Length >= Vector<byte>.Count)
            {
                if ((new Vector<byte>(pixels) & mask) != mask)
                {
                    return false;
                }

                pixels = pixels[Vector<byte>.Count..];
            }
        }

        for (int alpha = 3; alpha < pixels.Length; alpha += 4)
        {
            if (pixels[alpha] != 255)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads a PNG file. Throws where it isn't one that can be read.</summary>
    public static RgbaImage Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Read(file);
    }

    /// <summary>Reads any PNG the decoder reads (<see cref="ImageCodec.TryDecodePng"/>), as 8-bit RGBA.</summary>
    /// <exception cref="InvalidDataException">It isn't a PNG, or is damaged.</exception>
    public static RgbaImage Read(Stream input)
    {
        if (input is MemoryStream memory && memory.TryGetBuffer(out ArraySegment<byte> segment)
            && memory.Position <= segment.Count)
        {
            ReadOnlySpan<byte> rest = segment.AsSpan((int)memory.Position);
            memory.Position = segment.Count;
            return Decode(rest);
        }

        long remaining = input is FileStream or MemoryStream && input.CanSeek ? input.Length - input.Position : -1;
        if (remaining is >= 0 and <= MaxPooledBytes)
        {
            int length = (int)remaining;
            byte[] file = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                input.ReadExactly(file.AsSpan(0, length));
                return Decode(file.AsSpan(0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(file);
            }
        }

        using var copy = new MemoryStream();
        input.CopyTo(copy);
        return Decode(copy.GetBuffer().AsSpan(0, (int)copy.Length));
    }

    private static RgbaImage Decode(ReadOnlySpan<byte> data)
    {
        // RgbaImage keeps its pixels in one array, four bytes each.
        const long MostPixels = int.MaxValue / 4;
        byte[] rgba = [];
        if (!ImageCodec.TryDecodePng(data, MostPixels, ref rgba, out int width, out int height, out string? error))
        {
            throw new InvalidDataException(error);
        }

        // Starting with an empty buffer makes the decoder allocate exactly the image's pixels.
        return new RgbaImage(width, height, rgba);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        output.Write(type);
        output.Write(data);
        uint crc = Crc32.Of(data, Crc32.Of(type));
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }
}

/// <summary>Result of comparing two images with a per-channel tolerance.</summary>
public readonly record struct ImageDiff(bool SameSize, int MaxDelta, int PixelsOverTolerance, int FirstX, int FirstY)
{
    /// <summary>The images are the same size and no pixel differs by more than the tolerance.</summary>
    public bool Within => SameSize && PixelsOverTolerance == 0;

    /// <summary>What differs, in words: for a test's message.</summary>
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
        int offset = 0;
        if (diffOut == null && tolerance >= 0 && Vector.IsHardwareAccelerated && want.Length >= Vector<byte>.Count)
        {
            var threshold = new Vector<byte>((byte)Math.Min(tolerance, 255));
            var largest = Vector<byte>.Zero;
            var counts = Vector<uint>.Zero;
            for (; offset <= want.Length - Vector<byte>.Count; offset += Vector<byte>.Count)
            {
                var left = new Vector<byte>(want, offset);
                var right = new Vector<byte>(got, offset);
                Vector<byte> delta = Vector.Max(left, right) - Vector.Min(left, right);
                largest = Vector.Max(largest, delta);

                // A pixel counts once even when several channels differ. Each bad lane is all ones (-1).
                var channels = Vector.AsVectorUInt32(Vector.GreaterThan(delta, threshold));
                var bad = ~Vector.Equals(channels, Vector<uint>.Zero);
                counts -= bad;
                if (fx < 0 && bad != Vector<uint>.Zero)
                {
                    int first = (offset / 4) + Vector.IndexOfWhereAllBitsSet(bad);
                    fx = first % expected.Width;
                    fy = first / expected.Width;
                }
            }

            over = (int)Vector.Sum(counts);
            for (int i = 0; i < Vector<byte>.Count; i++)
            {
                max = Math.Max(max, largest[i]);
            }
        }

        for (int i = offset; i < want.Length; i += 4)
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
