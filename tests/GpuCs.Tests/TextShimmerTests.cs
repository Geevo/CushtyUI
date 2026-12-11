using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A chat app runs a light across "Working" and "Thinking"; gpu-cs's one sweep moved a fill across a skeleton's blocks,
// and nothing lit glyphs, so the port drew the words still. LoopKind.Shimmer lights a text's glyphs where a light
// crossing it is, on the compositor, the rest faded.
public class TextShimmerTests
{
    private sealed class WorkingApp : ComponentApp<Msg>
    {
        protected override void Render()
        {
            Root.Pad(20).Fill(Colors.Background);
            using (Row())
            {
                Text("Working through the files now", id: 1).Loop(LoopKind.Shimmer, 2);
            }
        }

        protected override void Update(UiContext ui, Msg message)
        {
        }
    }

    [Test]
    public async Task AShimmerLightsTheGlyphsALightCrossesInTurn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WorkingApp { Theme = Theme.Light };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 80, Fonts = fonts });
        host.Settle();
        RectF text = host.Find("Working through the files now").Bounds;
        int third = (int)(text.Width / 3);
        float[] left = new float[20], right = new float[20];
        for (int frame = 0; frame < 20; frame++)
        {
            host.Advance(0.1);
            RgbaImage image = host.Capture();
            left[frame] = Ink(image, (int)text.X, (int)text.Y, third, (int)text.Height);
            right[frame] = Ink(image, (int)text.Right - third, (int)text.Y, third, (int)text.Height);
        }

        // Each third darkens by a fifth or more as the light passes and is as it was otherwise, the start's first.
        await Assert.That(left.Max()).IsGreaterThan(left.Min() * 1.2f);
        await Assert.That(right.Max()).IsGreaterThan(right.Min() * 1.2f);
        int leftLit = Array.IndexOf(left, left.Max());
        int rightLit = Array.IndexOf(right, right.Max());
        await Assert.That((rightLit - leftLit + 20) % 20).IsBetween(2, 12);
    }

    // How dark a box is against white, from 0 to 1: dark text on a light page.
    private static float Ink(RgbaImage image, int x, int y, int width, int height)
    {
        long sum = 0;
        for (int row = y; row < y + height; row++)
        {
            for (int column = x; column < x + width; column++)
            {
                sum += 255 - image.Pixel(column, row)[1];
            }
        }

        return sum / (255f * width * height);
    }
}
