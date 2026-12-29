using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// The segments of a control wider than they are fill it: they sat at its start, the rest of the track empty.
public class SegmentedWidthTests
{
    private static HeadlessHost Open(FontLibrary fonts, bool fills)
    {
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Width(400))
            {
                using (ui.Segmented(id: 1, label: "Range").FillWidth(fills).SelfStart())
                {
                    ui.Segment("Day", true, Msg.None, id: 2);
                    ui.Segment("All of the month", false, Msg.None, id: 3);
                }
            }
        });
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 500, Height = 200, Fonts = fonts, Render = false });
        host.Settle();
        return host;
    }

    private static (RectF Track, RectF First, RectF Last) Bounds(HeadlessHost host) => (
        host.Find("Range", Role.RadioGroup).Bounds,
        host.Find("Day", Role.RadioButton).Bounds,
        host.Find("All of the month", Role.RadioButton).Bounds);

    [Test]
    public async Task SegmentsFillAWideControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost natural = Open(fonts, fills: false);
        using HeadlessHost wide = Open(fonts, fills: true);
        (RectF track, RectF first, RectF last) = Bounds(wide);
        await Assert.That(track.Width).IsEqualTo(400);
        await Assert.That(last.X + last.Width).IsEqualTo(track.X + track.Width - 2).Within(0.5f); // its 2 px of padding
        await Assert.That(first.Width).IsGreaterThan(Bounds(natural).First.Width + 50);
    }

    [Test]
    public async Task AControlNoWiderThanItsSegmentsIsLeftAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, fills: false);
        (RectF track, _, RectF last) = Bounds(host);
        await Assert.That(track.Width).IsLessThan(250);
        await Assert.That(last.X + last.Width).IsEqualTo(track.X + track.Width - 2).Within(0.5f);
    }
}
