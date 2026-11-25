using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A plot draws its series' line on the GPU in the text colour, with the area under it fading to its bottom edge,
// and draws again when a value changes in place. A NaN value leaves a gap.
public class PlotTests
{
    private sealed class PlotApp : UiApp<SubMsg>
    {
        public readonly PlotSeries Series = new(5);

        public PlotApp()
        {
            // A rising line from the bottom-left corner to the top-right: 0, 1, 2, 3, 4 over 400 × 200.
            Series.Set([0, 1, 2, 3, 4]);
        }

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Padding(50);
            ui.Plot(Series, 4, 0.5f).Size(400, 200).TextColor(new ColorF(1, 1, 1, 1)).Label("Prices");
            ui.Box().Size(20, 20).OnClick(new SubMsg(1)).Role(Role.Button).Label("Next");
        }

        public float NextValue;

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Series[2] = NextValue;
            }
        }
    }

    [Test]
    public async Task ThePlotDrawsItsLineAndTheAreaUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PlotApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        RectF plot = host.Find("Prices", Role.Image).Bounds;
        await Assert.That(plot.Width).IsEqualTo(400f);

        // The line passes through the middle: (250, 150) in the window.
        var shot = host.Capture();
        await Assert.That((int)shot.Pixel(250, 150)[0]).IsGreaterThan(240);
        // Above it, nothing; under it, the area: brighter near the line than near the bottom.
        await Assert.That((int)shot.Pixel(250, 110)[0]).IsLessThan(5);
        int near = shot.Pixel(250, 160)[0], low = shot.Pixel(250, 240)[0];
        await Assert.That(near).IsGreaterThan(40);
        await Assert.That(low).IsLessThan(near);
        await Assert.That(low).IsGreaterThan(0);

        // A value changed in place: the middle point drops to the bottom and the line goes with it.
        app.NextValue = 0;
        host.Click("Next", Role.Button);
        host.Settle();
        shot = host.Capture();
        await Assert.That((int)shot.Pixel(250, 248)[0]).IsGreaterThan(240);
        await Assert.That((int)shot.Pixel(250, 150)[0]).IsLessThan(5);

        // NaN: no line either side of it, and no area.
        app.NextValue = float.NaN;
        host.Click("Next", Role.Button);
        host.Settle();
        shot = host.Capture();
        await Assert.That((int)shot.Pixel(220, 240)[0]).IsLessThan(5);
        await Assert.That((int)shot.Pixel(100, 225)[0]).IsGreaterThan(240); // the first segment is still there
    }
}
