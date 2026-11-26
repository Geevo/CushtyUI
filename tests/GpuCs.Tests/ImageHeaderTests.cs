using System.Buffers.Binary;
using System.Text;
using GpuCs.Imaging;
using GpuCs.Platform.Sdl3;

namespace GpuCs.Tests;

/// <summary>
/// An image's size read from its header before it is decoded, so one that states a size past
/// <see cref="ImageHeader.MaxPixels"/> is refused before a decoder asks for the memory: an SVG of
/// 100,000 px a side would ask nanosvg for 40 GB.
/// </summary>
public class ImageHeaderTests
{
    private const int Wide = 16000, Tall = 9000;

    public static IEnumerable<Func<(string, byte[])>> Headers()
    {
        yield return () => ("PNG", Png(Wide, Tall));
        yield return () => ("JPEG", Jpeg(Wide, Tall));
        yield return () => ("GIF", Gif(Wide, Tall));
        yield return () => ("BMP", Bmp(Wide, -Tall));
        yield return () => ("QOI", Qoi(Wide, Tall));
        yield return () => ("WebP lossy", WebP("VP8 "u8, Wide, Tall));
        yield return () => ("WebP lossless", WebP("VP8L"u8, Wide, Tall));
        yield return () => ("WebP extended", WebP("VP8X"u8, Wide, Tall));
        yield return () => ("SVG", Svg($"width=\"{Wide}\" height=\"{Tall}px\""));
        yield return () => ("SVG viewBox", Svg($"viewBox=\"0 0 {Wide} {Tall}\""));
        yield return () => ("SVG percent", Svg($"width=\"100%\" height=\"100%\" viewBox=\"0,0,{Wide},{Tall}\""));
    }

    [Test]
    [MethodDataSource(nameof(Headers))]
    public async Task EachFormatsHeaderGivesItsSize(string format, byte[] data)
    {
        bool read = ImageHeader.TryReadSize(data, out long width, out long height);
        await Assert.That(read).IsTrue().Because(format);
        await Assert.That((width, height)).IsEqualTo((Wide, Tall)).Because(format);
        await Assert.That(ImageHeader.TooLarge(width, height, out _)).IsTrue();
    }

    [Test]
    public async Task AnSvgsUnitsAreTakenAtNinetySixDotsAnInch()
    {
        ImageHeader.TryReadSize(Svg("width=\"10in\" height=\"72pt\""), out long width, out long height);
        await Assert.That((width, height)).IsEqualTo((960L, 96L));
        ImageHeader.TryReadSize(Svg("height = '2.54cm'\nwidth='25.4mm'"), out width, out height);
        await Assert.That((width, height)).IsEqualTo((96L, 96L));
        bool read = ImageHeader.TryReadSize(Svg("data-width=\"5\""), out _, out _);
        await Assert.That(read).IsFalse();
    }

    // Without the header read, the PNG reached stb_image, which takes up to 16 million px a side, and failed on its
    // missing data; the SVG asked nanosvg for 40 GB.
    [Test]
    public async Task AnImageStatingTooLargeASizeIsRefusedBeforeItDecodes()
    {
        IImageDecoder decoder = SdlImage.TryCreate()!;
        byte[] png = Png(100_000, 100_000);
        decoder.TryDecode(png, out _, out _, out _, out string? error);
        await Assert.That(error).IsEqualTo("100000x100000 is larger than an image is let be");

        byte[] svg = Svg("width=\"100000\" height=\"100000\"", "<rect width=\"10\" height=\"10\" fill=\"#f00\"/>");
        decoder.TryDecode(svg, out _, out _, out _, out error);
        await Assert.That(error).IsEqualTo("100000x100000 is larger than an image is let be");
    }

    // nanosvg sizes an SVG that states neither a size nor a viewBox by what it draws, here 9,000 by 8,000 px; it
    // is drawn into a browser's 300 by 150 instead, scaled to fit.
    [Test]
    public async Task AnSvgStatingNoSizeIsDrawnIntoABrowsersDefault()
    {
        IImageDecoder decoder = SdlImage.TryCreate()!;
        byte[] svg = Svg("", "<rect width=\"9000\" height=\"8000\" fill=\"#f00\"/>");
        bool decoded = decoder.TryDecode(svg, out int width, out int height, out _, out string? error);
        await Assert.That(decoded).IsTrue().Because(error ?? "");
        await Assert.That((width, height)).IsEqualTo((169, 150));
    }

    private static byte[] Png(int width, int height)
    {
        byte[] data = new byte[33];
        byte[] signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), 13);
        "IHDR"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(20), height);
        data[24] = 8; // bit depth
        data[25] = 6; // RGBA
        return data;
    }

    // Start of image, an APP0 segment to walk past, then a baseline start of frame.
    private static byte[] Jpeg(int width, int height)
    {
        byte[] data = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0, 0, 0, 0, 1, 1, 0x11, 0];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(13), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(15), (ushort)width);
        return data;
    }

    private static byte[] Gif(int width, int height)
    {
        byte[] data = new byte[13];
        "GIF89a"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)height);
        return data;
    }

    private static byte[] Bmp(int width, int height)
    {
        byte[] data = new byte[54];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        return data;
    }

    private static byte[] Qoi(int width, int height)
    {
        byte[] data = new byte[14];
        "qoif"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), height);
        return data;
    }

    private static byte[] WebP(ReadOnlySpan<byte> chunk, int width, int height)
    {
        byte[] data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        chunk.CopyTo(data.AsSpan(12));
        if (chunk.SequenceEqual("VP8X"u8))
        {
            WriteUInt24(data.AsSpan(24), width - 1);
            WriteUInt24(data.AsSpan(27), height - 1);
        }
        else if (chunk.SequenceEqual("VP8L"u8))
        {
            uint bits = (uint)(width - 1) | ((uint)(height - 1) << 14);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(21), bits);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), (ushort)height);
        }

        return data;
    }

    private static void WriteUInt24(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    private static byte[] Svg(string attributes, string body = "")
    {
        string text = $"<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" {attributes}>{body}</svg>";
        return Encoding.UTF8.GetBytes(text);
    }
}
