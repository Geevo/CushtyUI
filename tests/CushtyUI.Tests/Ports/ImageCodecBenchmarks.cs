using System.Buffers.Binary;
using System.Diagnostics;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Measures speed and managed allocations of each C# image decoder against SDL_image.
/// </summary>
public class ImageCodecBenchmarks
{
    private sealed record Case(string Name, byte[] Data, bool Tga = false);

    [Test]
    public async Task MeasureDecodersAgainstSdlImage()
    {
        Oracle.Require();
        SdlImage? oracle = SdlImage.TryCreate();
        if (oracle == null)
        {
            Skip.Test("no SDL_image to compare with");
        }

        string images = Path.Combine(AppContext.BaseDirectory, "Images");
        List<Case> cases =
        [
            new("PNG 1024x1024 RGBA", MakePng(1024, 1024)),
            new("JPEG photo.jpg", File.ReadAllBytes(Path.Combine(images, "photo.jpg"))),
            new("JPEG large-420", File.ReadAllBytes(Path.Combine(images, "jpeg", "large-420.jpg"))),
            new("JPEG large-prog-444", File.ReadAllBytes(Path.Combine(images, "jpeg", "large-progressive-444.jpg"))),
            new("WebP lossless-large", File.ReadAllBytes(Path.Combine(images, "webp", "lossless-large.webp"))),
            new("WebP lossless-few", File.ReadAllBytes(Path.Combine(images, "webp", "lossless-large-few.webp"))),
            new("WebP lossy-large", File.ReadAllBytes(Path.Combine(images, "webp", "lossy-large.webp"))),
            new("WebP lossy-alpha", File.ReadAllBytes(Path.Combine(images, "webp", "lossy-large-alpha.webp"))),
            new("BMP 1024x1024 24b", MakeBmp24(1024, 1024)),
            new("BMP 1024x1024 32b", MakeBmp32(1024, 1024)),
            new("BMP 1024x1024 8b", MakeBmp8(1024, 1024)),
            new("QOI 1024x1024", MakeQoi(1024, 1024)),
            new("TGA 1024x1024 32b", MakeTga32(1024, 1024), Tga: true),
        ];

        Console.WriteLine(
            $"{"Case",-22} {"Port ms",8} {"SDL ms",8} {"Ratio",7} {"Alloc B",10} {"Img B",10} {"Mem x",7}");
        foreach (Case item in cases)
        {
            Measure(oracle, item);
        }

        await Assert.That(cases.Count).IsGreaterThan(0);
    }

    private static void Measure(SdlImage oracle, Case item)
    {
        // Warmup and verify exact match first.
        bool portOk = ImageCodec.TryDecode(item.Data, ImageHeader.MaxPixels, out DecodedImage portImage, out _);
        bool sdlOk = oracle.TryDecodeWithSdl(
            item.Data, out int sdlWidth, out int sdlHeight, out byte[] sdlRgba, out _, item.Tga);
        if (!portOk || !sdlOk || portImage.Width != sdlWidth || portImage.Height != sdlHeight
            || !portImage.Rgba.AsSpan().SequenceEqual(sdlRgba))
        {
            throw new InvalidOperationException($"Mismatch on benchmark case {item.Name}");
        }

        for (int warm = 0; warm < 3; warm++)
        {
            ImageCodec.TryDecode(item.Data, ImageHeader.MaxPixels, out _, out _);
            oracle.TryDecodeWithSdl(item.Data, out _, out _, out _, out _, item.Tga);
        }

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        ImageCodec.TryDecode(item.Data, ImageHeader.MaxPixels, out DecodedImage measured, out _);
        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        GC.KeepAlive(measured);

        double portMs = MedianMs(() =>
        {
            ImageCodec.TryDecode(item.Data, ImageHeader.MaxPixels, out DecodedImage img, out _);
            GC.KeepAlive(img);
        });
        double sdlMs = MedianMs(() =>
        {
            oracle.TryDecodeWithSdl(item.Data, out _, out _, out byte[] img, out _, item.Tga);
            GC.KeepAlive(img);
        });

        long imageBytes = (long)portImage.Width * portImage.Height * 4;
        double ratio = portMs / sdlMs;
        double memRatio = (double)allocBytes / imageBytes;
        Console.WriteLine(
            $"{item.Name,-22} {portMs,8:F3} {sdlMs,8:F3} {ratio,6:F2}x "
            + $"{allocBytes,10:N0} {imageBytes,10:N0} {memRatio,6:F2}x");
    }

    private static double MedianMs(Action action)
    {
        // Calibrate inner loop count so each sample takes at least ~10 ms.
        int reps = 1;
        while (true)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < reps; i++)
            {
                action();
            }

            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (elapsed >= 10.0 || reps >= 256)
            {
                break;
            }

            reps *= 2;
        }

        const int Samples = 7;
        Span<double> times = stackalloc double[Samples];
        for (int sample = 0; sample < Samples; sample++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < reps; i++)
            {
                action();
            }

            times[sample] = Stopwatch.GetElapsedTime(start).TotalMilliseconds / reps;
        }

        times.Sort();
        return times[Samples / 2];
    }

    private static byte[] MakePng(int width, int height)
    {
        var image = new RgbaImage(width, height);
        byte[] pixels = image.Pixels;
        var random = new Random(42);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = ((y * width) + x) * 4;
                pixels[offset] = (byte)((x * 255 / width) ^ (y & 31));
                pixels[offset + 1] = (byte)((y * 255 / height) + (random.Next(16) - 8));
                pixels[offset + 2] = (byte)(((x + y) * 127 / width) + random.Next(8));
                pixels[offset + 3] = (byte)(200 + ((x + y) & 55));
            }
        }

        using var stream = new MemoryStream();
        Png.Write(image, stream);
        return stream.ToArray();
    }

    private static byte[] MakeBmp24(int width, int height)
    {
        int rowStride = ((width * 3) + 3) & ~3;
        int pixelBytes = rowStride * height;
        byte[] data = new byte[54 + pixelBytes];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 24);
        for (int i = 54; i < data.Length; i++)
        {
            data[i] = (byte)(i * 31);
        }

        return data;
    }

    private static byte[] MakeBmp32(int width, int height)
    {
        int pixelBytes = width * height * 4;
        byte[] data = new byte[54 + pixelBytes];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 32);
        for (int i = 54; i < data.Length; i++)
        {
            data[i] = (byte)((i * 17) | 1);
        }

        return data;
    }

    private static byte[] MakeBmp8(int width, int height)
    {
        int rowStride = (width + 3) & ~3;
        int paletteOffset = 54;
        int pixelOffset = paletteOffset + (256 * 4);
        byte[] data = new byte[pixelOffset + (rowStride * height)];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), (uint)pixelOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 8);
        for (int colour = 0; colour < 256; colour++)
        {
            data[paletteOffset + (colour * 4)] = (byte)colour;
            data[paletteOffset + (colour * 4) + 1] = (byte)(colour * 3);
            data[paletteOffset + (colour * 4) + 2] = (byte)(colour * 7);
        }

        for (int i = pixelOffset; i < data.Length; i++)
        {
            data[i] = (byte)(i * 13);
        }

        return data;
    }

    private static byte[] MakeQoi(int width, int height)
    {
        // Simple QOI with runs and RGB literals.
        using var stream = new MemoryStream();
        stream.Write("qoif"u8);
        Span<byte> header = stackalloc byte[10];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 4;
        header[9] = 0;
        stream.Write(header);
        int total = width * height;
        int remaining = total;
        int step = 0;
        while (remaining > 0)
        {
            stream.WriteByte(0xFE);
            stream.WriteByte((byte)(step * 37));
            stream.WriteByte((byte)(step * 73));
            stream.WriteByte((byte)(step * 19));
            remaining--;
            int run = Math.Min(remaining, 7);
            if (run > 0)
            {
                stream.WriteByte((byte)(0xC0 | (run - 1)));
                remaining -= run;
            }

            step++;
        }

        stream.Write([0, 0, 0, 0, 0, 0, 0, 1]);
        return stream.ToArray();
    }

    private static byte[] MakeTga32(int width, int height)
    {
        byte[] data = new byte[18 + (width * height * 4)];
        data[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)height);
        data[16] = 32;
        data[17] = 0x20;
        for (int i = 18; i < data.Length; i++)
        {
            data[i] = (byte)(i * 23);
        }

        return data;
    }
}
