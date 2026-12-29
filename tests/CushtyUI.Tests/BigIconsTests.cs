using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;

namespace CushtyUI.Tests;

// More big icons on one page than the coverage atlas holds: each used to be drawn, some with another's pixels or with
// letters, as the page was cleared part way through every frame. Now they are drawn from smaller rasters, scaled up.
public class BigIconsTests
{
    private const int Icons = 30;
    private const int Side = 900; // 30 of these are more texels than the 4096 px page has

    // Each a filled square of its own size in a 400 unit box, so each needs its own raster and its middle is solid.
    private static readonly VectorPath[] Squares =
        [.. Enumerable.Range(0, Icons).Select(inset => Square(inset, 400 - inset))];

    private static VectorPath Square(int from, int to) =>
        VectorPath.Parse($"M{from} {from}H{to}V{to}H{from}Z", 400);

    [Test]
    public async Task IconsThatDoNotFitTheAtlasTogetherAreEachDrawn()
    {
        int shown = Icons;
        var app = new SceneApp(ui =>
        {
            for (int icon = 0; icon < shown; icon++)
            {
                // Laid over each other a step apart, the last on top: every one on screen shows a strip of itself.
                ui.Icon(Squares[icon]).Id(icon + 1).Role(Role.Decoration)
                    .Absolute(icon * 20, 0).Size(Side, Side)
                    .TextColor(ColorF.FromRgb((uint)(((icon * 8) + 8) << 16)));
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 1600, Height = 900 });
        host.Settle();
        RgbaImage picture = host.Capture();
        var wrong = new List<string>();
        for (int icon = 0; icon < Icons; icon++)
        {
            // Half way down, just inside the left edge of its square, left of the next one's.
            int x = (icon * 20) + (icon * Side / 400) + 10;
            int red = picture.Pixel(x, Side / 2)[0];
            if (Math.Abs(red - ((icon * 8) + 8)) > 2)
            {
                wrong.Add($"{icon}: {red}");
            }
        }

        await Assert.That(string.Join(", ", wrong)).IsEqualTo("");

        // Steady frames don't fill the page again and again.
        int resets = host.Compositor.Glyphs!.Resets;
        app.Invalidate();
        host.Settle();
        host.Capture();
        await Assert.That(host.Compositor.Glyphs.Resets).IsEqualTo(resets);
        await Assert.That(host.Compositor.Glyphs.GetPath(Squares[0].Id, Side / 400f, 400).Scale).IsGreaterThan(1f);

        // With room for all of what's left, it is drawn at its own size again.
        shown = 2;
        app.Invalidate();
        host.Settle();
        host.Capture();
        app.Invalidate();
        host.Capture();
        await Assert.That(host.Compositor.Glyphs.GetPath(Squares[0].Id, Side / 400f, 400).Scale).IsEqualTo(1f);
    }
}
