using System.IO.Compression;
using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

/// <summary>The PNGs of the headless tools: read back as they were, in three channels where nothing shows through.
/// </summary>
public class PngWriterTests
{
    [Test]
    public async Task AFailedPieceIsReportedToTheCaller()
    {
        var error = new InvalidOperationException("piece failed");
        Exception? reported = null;
        try
        {
            SharedWork.Run(8, piece =>
            {
                if (piece == 3)
                {
                    throw error;
                }
            });
        }
        catch (InvalidOperationException caught)
        {
            reported = caught;
        }

        await Assert.That(reported).IsSameReferenceAs(error);
    }

    [Test]
    [NotInParallel]
    public async Task RepeatedScreenshotsReuseTheFilteredRows()
    {
        var picture = new RgbaImage(512, 256);
        picture.Pixels.AsSpan().Fill(255);
        long allocated;
        using (NoGc.Region())
        {
            Png.Write(picture, Stream.Null);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Png.Write(picture, Stream.Null);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(allocated).IsLessThan(64L * 1024);
    }

    [Test]
    [NotInParallel]
    public async Task CompressingNoiseAllocatesOnlyOneLargeResult()
    {
        byte[] noise = new byte[256 * 1024];
        new Random(33).NextBytes(noise);
        long allocated;
        byte[] compressed;
        using (NoGc.Region())
        {
            Deflate.Compress(noise);
            long before = GC.GetAllocatedBytesForCurrentThread();
            compressed = Deflate.Compress(noise);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(allocated).IsLessThan(compressed.LongLength + (32 * 1024));
        await Assert.That(Unpack(compressed).AsSpan().SequenceEqual(noise)).IsTrue();
    }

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
