using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// What porting a chat app's settings (screen 7) found missing: a switch of another size and colours
/// than the theme's, a chat app's being a 30 by 18 track with a 14 px thumb.
/// </summary>
public class SwitchStyleTests
{
    public readonly record struct SwitchMsg(int Value);

    private static readonly SwitchStyle Small = new()
    {
        Width = 30,
        Height = 18,
        Knob = 14,
        On = ColorF.FromRgb(0xff0000),
        Off = ColorF.FromRgb(0x00ff00),
        KnobOn = ColorF.FromRgb(0x0000ff),
        KnobOff = ColorF.FromRgb(0x0000ff),
    };

    internal sealed class SwitchApp : UiApp<SwitchMsg>
    {
        public bool On = true;

        protected override void Render(Ui<SwitchMsg> ui)
        {
            ui.Root.Fill(ColorF.FromRgb(0xffffff));
            using (ui.Row(key: "row", padding: 20))
            {
                ui.Switch(On, new SwitchMsg(1), key: "switch", label: "Grouping", style: Small);
            }
        }

        protected override void Update(UiContext ui, SwitchMsg message) => On = !On;
    }

    [Test]
    public async Task ASwitchTakesTheSizeAndColoursOfItsStyle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SwitchApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Fonts = fonts });
        host.Settle();

        // The track is 30 wide; the switch stays 24 high round its 18 px track so it's still easy to hit.
        RectF bounds = host.Find("Grouping", Role.Switch).Bounds;
        await Assert.That(bounds.Width).IsEqualTo(30f);
        await Assert.That(bounds.Height).IsEqualTo(24f);

        // On: the track in its own red, the knob in its blue near the track's end.
        RgbaImage shot = host.Capture();
        float middle = bounds.Y + bounds.Height / 2;
        byte[] track = shot.Pixel((int)(bounds.X + 5), (int)middle).ToArray();
        byte[] knob = shot.Pixel((int)(bounds.X + 23), (int)middle).ToArray();
        await Assert.That((int)track[0]).IsGreaterThan(200);
        await Assert.That((int)track[1]).IsLessThan(60);
        await Assert.That((int)knob[2]).IsGreaterThan(200);
        await Assert.That((int)knob[0]).IsLessThan(60);

        // Off: the track green, the knob gone to the start.
        host.Click("Grouping", Role.Switch);
        host.Settle();
        shot = host.Capture();
        track = shot.Pixel((int)(bounds.X + 25), (int)middle).ToArray();
        knob = shot.Pixel((int)(bounds.X + 7), (int)middle).ToArray();
        await Assert.That((int)track[1]).IsGreaterThan(200);
        await Assert.That((int)track[0]).IsLessThan(60);
        await Assert.That((int)knob[2]).IsGreaterThan(200);
    }
}
