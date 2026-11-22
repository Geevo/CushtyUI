using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// Two settings an app's port could only chain: its title bar's gradient (<c>.LinearGradient</c>), and a tab's
/// underline pinned to the tab's bottom and moved out from there (<c>.Pin</c> with an offset, which <c>pin:</c>
/// didn't take).
/// </summary>
public class GradientAndPinSettingTests
{
    internal sealed class BarApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ColorF red = new(1, 0, 0);
            ColorF blue = new(0, 0, 1);
            ui.Box(key: 1, width: 200, height: 40, gradient: GradientFill.Linear(red, blue, 90));
            using (ui.Column(key: 2, role: Role.Group, label: "Tab", width: 100, height: 30))
            {
                ui.Box(
                    key: 3,
                    role: Role.Group,
                    label: "Underline",
                    width: 60,
                    height: 2,
                    pin: (Align.Center, Align.End, 4, 1),
                    fill: blue);
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task AGradientGivenAsASettingRunsFromOneColourToTheOther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BarApp(),
            new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(Reddest(shot, 5, 20)).IsTrue();
        await Assert.That(Reddest(shot, 195, 20)).IsFalse();
        await Assert.That(Bluest(shot, 195, 20)).IsTrue();
    }

    [Test]
    public async Task APinSettingTakesAnOffset()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BarApp(),
            new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        RectF tab = host.Find("Tab").Bounds;
        RectF line = host.Find("Underline").Bounds;
        await Assert.That(line.X).IsEqualTo(tab.X + 20 + 4);
        await Assert.That(line.Bottom).IsEqualTo(tab.Bottom + 1);
    }

    private static bool Reddest(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return pixel[0] > 200 && pixel[2] < 60;
    }

    private static bool Bluest(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return pixel[2] > 200 && pixel[0] < 60;
    }
}
