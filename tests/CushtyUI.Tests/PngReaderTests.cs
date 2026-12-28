using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

public class PngReaderTests
{
    [Test]
    [NotInParallel]
    public async Task ReadingAllocatesOneImageOfPixels()
    {
        var picture = new RgbaImage(512, 512);
        new Random(71).NextBytes(picture.Pixels);
        using var file = new MemoryStream(Png.Encode(picture));
        long allocated;
        using (NoGc.Region())
        {
            Png.Read(file);
            file.Position = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            Png.Read(file);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        // The compressed file is over a MiB. Only the decoded pixels and a little scratch should be new.
        await Assert.That(allocated).IsLessThan(picture.Pixels.LongLength + (256 * 1024));
    }

    [Test]
    [Arguments(1)] // the row filter bytes take more room than the decoder can spare in the pixel array
    [Arguments(37)]
    public async Task EachReadOwnsItsPixels(int width)
    {
        var picture = new RgbaImage(width, 9);
        picture.Pixel(width - 1, 8).Fill(73);
        using var file = new MemoryStream();
        file.WriteByte(0);
        Png.Write(picture, file);

        file.Position = 1;
        RgbaImage first = Png.Read(file);
        await Assert.That(file.Position).IsEqualTo(file.Length);
        file.Position = 1;
        RgbaImage second = Png.Read(file);
        first.Pixels.AsSpan().Clear();

        await Assert.That(second.Pixels.AsSpan().SequenceEqual(picture.Pixels)).IsTrue();
    }
}
