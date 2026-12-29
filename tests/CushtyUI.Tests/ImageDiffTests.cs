using CushtyUI.Diagnostics;

namespace CushtyUI.Tests;

public class ImageDiffTests
{
    [Test]
    public void CountingDifferencesAgreesWithDrawingThem()
    {
        var random = new Random(17);
        for (int width = 1; width <= 41; width++)
        {
            var expected = new RgbaImage(width, 3);
            var actual = new RgbaImage(width, 3);
            var drawn = new RgbaImage(width, 3);
            random.NextBytes(expected.Pixels);
            expected.Pixels.CopyTo(actual.Pixels, 0);
            Check(0);
            actual.Pixels[^1] ^= 255;
            Check(0);
            random.NextBytes(actual.Pixels.AsSpan(width * 4));
            foreach (int tolerance in (ReadOnlySpan<int>)[-1, 0, 2, 127, 250, 255, 256])
            {
                Check(tolerance);
            }

            void Check(int tolerance)
            {
                ImageDiff counted = ImageDiff.Compare(expected, actual, tolerance);
                ImageDiff painted = ImageDiff.Compare(expected, actual, tolerance, drawn);
                if (counted != painted)
                {
                    throw new InvalidOperationException(
                        $"Width {width}, tolerance {tolerance}: {counted} vs {painted}");
                }
            }
        }
    }
}
