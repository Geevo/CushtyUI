using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>
/// Checkboxes and switches: focus, the animation to a new state, and a switch of another size and colours than the
/// theme's, a 30 by 18 track with a 14 px thumb.
/// </summary>
public class ToggleTests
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

    [Test]
    public async Task CheckboxesAndSwitchesAreFocusableAndAnimateToTheirNewState()
    {
        var sink = new CompositorSink();
        var tree = new ElementTree<Msg>(sink);
        var ui = new Ui<Msg>();
        void Describe(bool on)
        {
            ui.Reset(400, 300);
            ui.Checkbox(on, Msg.Toggle, "Wrap").Key(1);
            ui.Switch(on, Msg.Inner, "Dark").Key(2);
        }

        Describe(false);
        tree.Update(ui, 0);
        await Assert.That(tree.FocusNext(backward: false, 0)).IsTrue();
        await Assert.That(tree.TryActivateFocused(out Msg message)).IsTrue();
        await Assert.That(message).IsEqualTo(Msg.Toggle);
        tree.FocusNext(backward: false, 0);
        tree.TryActivateFocused(out message);
        await Assert.That(message).IsEqualTo(Msg.Inner);

        int knob = tree.ChildAt(tree.ChildAt(ControlFixtures.Child(tree, 2), 0), 0);
        float off = tree.LayoutRect(knob).X;
        sink.ResetCounts();
        Describe(true);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(knob).X).IsEqualTo(off + 16);
        await Assert.That(sink.Animates).IsGreaterThan(0);
        await Assert.That(sink.Creates).IsEqualTo(0);
    }

    private sealed class WarningApp : UiApp<SwitchMsg>
    {
        protected override void Render(Ui<SwitchMsg> ui)
        {
            ui.Root.Fill(ColorF.FromRgb(0xffffff));
            ColorF warning = ColorF.FromRgb(0xff0000);
            using (ui.Column(key: "column", padding: 20, gap: 8))
            {
                ui.Checkbox(true, new SwitchMsg(1), key: "replace", label: "Replace the file", textColor: warning);
                ui.Radio(true, new SwitchMsg(2), key: "radio", label: "Replace the file", textColor: warning);
                ui.Switch(true, new SwitchMsg(3), "Replace the file", key: "switch", textColor: warning);
            }
        }

        protected override void Update(UiContext ui, SwitchMsg message)
        {
        }
    }

    // "Replace the existing file" drawn in the warning colour: the text colour given a checkbox, radio button or
    // switch is its label's, which stayed the theme's text colour.
    [Test]
    public async Task AToggleControlsTextColourIsItsLabels()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 260, Height = 160, Fonts = fonts };
        using var host = new HeadlessHost(new WarningApp(), options);
        host.Settle();
        RgbaImage shot = host.Capture();
        foreach (Role role in new[] { Role.Checkbox, Role.RadioButton, Role.Switch })
        {
            RectF bounds = host.Find("Replace the file", role).Bounds;
            int red = 0;
            for (int y = (int)bounds.Y; y < (int)bounds.Bottom; y++)
            {
                for (int x = (int)bounds.X + 44; x < (int)bounds.Right; x++)
                {
                    ReadOnlySpan<byte> pixel = shot.Pixel(x, y);
                    red += pixel[0] > 180 && pixel[1] < 90 && pixel[2] < 90 ? 1 : 0;
                }
            }

            await Assert.That(red).IsGreaterThan(20).Because($"{role}'s label");
        }
    }
}
