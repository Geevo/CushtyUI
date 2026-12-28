using System.IO.Compression;
using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

/// <summary>The PNGs of the headless tools: read back as they were, in three channels where nothing shows through.
/// </summary>
public class PngWriterTests
{
    [Test]
    [NotInParallel]
    public async Task WritingAnotherBlockReusesItsScratch()
    {
        // One piece runs entirely here. Its compressed data is tiny, but the match tables alone are 256 KiB.
        byte[] flat = new byte[512 * 1024];
        long allocated;
        using (NoGc.Region())
        {
            Deflate.Compress(flat);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Deflate.Compress(flat);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(allocated).IsLessThan(64L * 1024);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(32 * 1024 + 1)] // wraps the match window
    [Arguments(1024 * 1024)] // exactly one piece
    [Arguments(2 * 1024 * 1024 + 3)] // two pieces and a short tail
    public async Task ReusingBuffersKeepsTheStreamIntact(int size)
    {
        byte[] noise = new byte[size];
        new Random(71).NextBytes(noise);
        byte[] first = Deflate.Compress(noise);
        byte[] flat = new byte[size];
        byte[] second = Deflate.Compress(flat);
        await Assert.That(Unpack(first).AsSpan().SequenceEqual(noise)).IsTrue();
        await Assert.That(first.AsSpan().SequenceEqual(Deflate.Compress(noise))).IsTrue();
        await Assert.That(Unpack(second).AsSpan().SequenceEqual(flat)).IsTrue();
    }

    private static byte[] Unpack(byte[] encoded)
    {
        using var stream = new ZLibStream(new MemoryStream(encoded), CompressionMode.Decompress);
        using var unpacked = new MemoryStream();
        stream.CopyTo(unpacked);
        return unpacked.ToArray();
    }

    [Test]
    [Arguments(255, 2)] // RGB
    [Arguments(254, 6)] // RGBA
    public async Task AnImageIsReadBackAsItWasWritten(int lastAlpha, int colourType)
    {
        var image = new RgbaImage(37, 11);
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            image.Pixels[i] = i % 4 == 3 ? (byte)255 : (byte)(i * 7);
        }

        image.Pixels[^1] = (byte)lastAlpha;
        var file = new MemoryStream();
        Png.Write(image, file);
        const int ColourTypeAt = 25;
        await Assert.That((int)file.ToArray()[ColourTypeAt]).IsEqualTo(colourType);

        file.Position = 0;
        RgbaImage read = Png.Read(file);
        await Assert.That((read.Width, read.Height)).IsEqualTo((image.Width, image.Height));
        await Assert.That(read.Pixels.AsSpan().SequenceEqual(image.Pixels)).IsTrue();
    }
}
