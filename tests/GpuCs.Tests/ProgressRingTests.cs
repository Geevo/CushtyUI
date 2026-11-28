using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A progress ring draws an arc with round ends clockwise from 12 o'clock to its value over a round track, its colour
// going from one end's to the other's along it, leaves its inside clear for what it holds, and springs to a new value.
public class ProgressRingTests
{
    private sealed class RingApp : UiApp<SubMsg>
    {
        public float Value = 0.5f;

        protected override void Render(Ui<SubMsg> ui)
        {
            var red = new ColorF(1, 0, 0, 1);
            var blue = new ColorF(0, 0, 1, 1);
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(50);
            using (ui.ProgressRing(Value, 20, red, blue, label: "Done")
                .Width(200).Height(200)
                .Border(20, new ColorF(0, 1, 0, 1)))
            {
                ui.Text("50 %");
            }

            ui.Box().Size(20, 20).OnClick(new SubMsg(1)).Role(Role.Button).Label("More");
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            Value = 0.75f;
        }
    }

    // A point on the arc's middle line (radius 90 round (150, 150)), degrees clockwise from 12 o'clock.
    private static (int X, int Y) At(double degrees)
    {
        double radians = degrees * Math.PI / 180;
        return ((int)Math.Round(150 + (90 * Math.Sin(radians))), (int)Math.Round(150 - (90 * Math.Cos(radians))));
    }

    [Test]
    public async Task TheRingDrawsItsArcOverItsTrackAndSpringsToANewValue()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 340, Fonts = fonts });
        host.Settle();
        SemanticNode ring = host.Find("Done", Role.ProgressBar);
        await Assert.That(ring.Bounds.Width).IsEqualTo(200f);

        var shot = host.Capture();
        (int x, int y) = At(10);
        await Assert.That((int)shot.Pixel(x, y)[0]).IsGreaterThan(200); // red at the start
        await Assert.That((int)shot.Pixel(x, y)[2]).IsLessThan(50);
        (x, y) = At(170);
        await Assert.That((int)shot.Pixel(x, y)[2]).IsGreaterThan(200); // blue near the end
        await Assert.That((int)shot.Pixel(x, y)[0]).IsLessThan(50);
        (x, y) = At(90);
        await Assert.That((int)shot.Pixel(x, y)[0]).IsGreaterThan(60); // between them halfway
        await Assert.That((int)shot.Pixel(x, y)[2]).IsGreaterThan(60);
        (x, y) = At(184);
        await Assert.That((int)shot.Pixel(x, y)[2]).IsGreaterThan(200); // the round end reaches past the value
        (x, y) = At(270);
        await Assert.That((int)shot.Pixel(x, y)[1]).IsGreaterThan(200); // the track past it
        await Assert.That((int)shot.Pixel(x, y)[0]).IsLessThan(5);
        await Assert.That((int)shot.Pixel(100, 150)[1]).IsLessThan(5); // and inside, nothing

        // 0.75: under way after a frame or two, the arc hasn't reached 260 degrees; settled, it has.
        host.Click("More", Role.Button);
        host.Advance(0.03);
        shot = host.Capture();
        (x, y) = At(260);
        await Assert.That((int)shot.Pixel(x, y)[1]).IsGreaterThan(200);
        host.Settle();
        shot = host.Capture();
        await Assert.That((int)shot.Pixel(x, y)[1]).IsLessThan(5);
        await Assert.That((int)shot.Pixel(x, y)[2]).IsGreaterThan(150);
    }
}
