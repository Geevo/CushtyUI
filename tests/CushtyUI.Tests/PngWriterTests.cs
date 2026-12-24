using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

/// <summary>The PNGs of the headless tools: read back as they were, in three channels where nothing shows through.
/// </summary>
public class PngWriterTests
{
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
