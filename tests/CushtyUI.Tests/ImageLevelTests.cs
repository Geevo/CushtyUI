using CushtyUI.Imaging;
using CushtyUI.Imaging.Codecs;

namespace CushtyUI.Tests;

public class ImageLevelTests
{
    [Test]
    public async Task ConvertingBackToStraightAlphaMatchesIntegerDivision()
    {
        // All colour and alpha pairs, including malformed colours over alpha, then a short tail.
        byte[] pixels = new byte[((256 * 256) + 3) * 4];
        byte[] expected = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length / 4; i++)
        {
            int alpha = i % 256;
            expected[(i * 4) + 3] = pixels[(i * 4) + 3] = (byte)alpha;
            for (int channel = 0; channel < 3; channel++)
            {
                int offset = (i * 4) + channel;
                byte colour = (byte)((i / 256) + (channel * 37));
                pixels[offset] = colour;
                expected[offset] = alpha == 0 ? colour : (byte)Math.Min(255, ((colour * 255) + (alpha / 2)) / alpha);
            }
        }

        DecodedImage.Unpremultiply(pixels);
        await Assert.That(pixels.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task EveryColourAndAlphaPairRoundsToTheNearestByte()
    {
        byte[] pixels = new byte[256 * 256 * 4];
        byte[] expected = new byte[pixels.Length];
        for (int alpha = 0; alpha <= 255; alpha++)
        {
            for (int colour = 0; colour <= 255; colour++)
            {
                int offset = ((colour * 256) + alpha) * 4;
                pixels[offset] = (byte)colour;
                pixels[offset + 1] = (byte)(255 - colour);
                pixels[offset + 2] = (byte)(colour ^ alpha);
                pixels[offset + 3] = (byte)alpha;
                for (int channel = 0; channel < 3; channel++)
                {
                    expected[offset + channel] = (byte)(((pixels[offset + channel] * alpha) + 127) / 255);
                }

                expected[offset + 3] = (byte)alpha;
            }
        }

        ImageLevel[] levels = ImageSource.BuildLevels(256, 256, pixels);
        await Assert.That(levels[0].Pixels.AsSpan().SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task PaintOnlyPremultipliesTheImageInALargerBuffer()
    {
        byte[] pixels = new byte[32];
        pixels.AsSpan().Fill(128);
        using var image = ImageSource.Paint(5, 1, () => pixels);
        await Assert.That(image.State).IsEqualTo(ImageState.Ready);
        await Assert.That(pixels[16]).IsEqualTo((byte)64);
        await Assert.That(pixels.AsSpan(20).IndexOfAnyExcept((byte)128)).IsEqualTo(-1);
    }

    [Test]
    [Arguments(1, 33)]
    [Arguments(33, 1)]
    [Arguments(7, 8)]
    [Arguments(8, 9)]
    [Arguments(13, 19)]
    [Arguments(31, 17)]
    [Arguments(64, 64)]
    public async Task EveryMipAveragesFourPixelsRoundingOnceAndRepeatingOddEdges(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        byte[] original = (byte[])pixels.Clone();
        ImageLevel[] levels = ImageSource.BuildLevels(width, height, pixels, straightAlpha: false);
        await Assert.That(levels[0].Pixels.AsSpan().SequenceEqual(original)).IsTrue();
        for (int level = 1; level < levels.Length; level++)
        {
            ImageLevel source = levels[level - 1];
            ImageLevel target = levels[level];
            byte[] expected = new byte[target.Width * target.Height * 4];
            for (int y = 0; y < target.Height; y++)
            {
                for (int x = 0; x < target.Width; x++)
                {
                    for (int channel = 0; channel < 4; channel++)
                    {
                        int sum = Pixel(x * 2, y * 2) + Pixel((x * 2) + 1, y * 2)
                            + Pixel(x * 2, (y * 2) + 1) + Pixel((x * 2) + 1, (y * 2) + 1);
                        expected[(((y * target.Width) + x) * 4) + channel] = (byte)((sum + 2) / 4);

                        byte Pixel(int column, int row)
                        {
                            column = Math.Min(column, source.Width - 1);
                            row = Math.Min(row, source.Height - 1);
                            return source.Pixels[(((row * source.Width) + column) * 4) + channel];
                        }
                    }
                }
            }

            await Assert.That(target.Pixels.AsSpan().SequenceEqual(expected)).IsTrue().Because($"level {level}");
        }
    }
}
