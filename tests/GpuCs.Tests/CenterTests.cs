using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class CenterTests
{
    private const int Width = 200;
    private const int Height = 60;

    // Where the text's ink starts and ends, left to right.
    private static (int Left, int Right) Ink(Action<Ui<Msg>> text)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            text(ui);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = Width, Height = Height, Fonts = fonts });
        app.Rerender();
        host.Settle();
        RgbaImage picture = host.Capture();
        int left = Width;
        int right = 0;
        for (int i = 0; i < picture.Pixels.Length; i += 4)
        {
            if (picture.Pixels[i] > 60)
            {
                int x = i / 4 % Width;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }
        }

        return (left, right);
    }

    [Test]
    public async Task CenterOnATextCentresItsTextAsTextAlignDoes()
    {
        var white = new ColorF(1, 1, 1);
        (int left, int right) = Ink(ui => ui.Text("42").Id(1).Width(Width).TextColor(white).Center());
        (int Left, int Right) aligned = Ink(
            ui => ui.Text("42").Id(1).Width(Width).TextColor(white).TextAlign(TextAlign.Center));

        await Assert.That(left).IsGreaterThan(0);
        await Assert.That(Math.Abs(left - (Width - 1 - right))).IsLessThanOrEqualTo(3);
        await Assert.That((left, right)).IsEqualTo(aligned);
    }
}
