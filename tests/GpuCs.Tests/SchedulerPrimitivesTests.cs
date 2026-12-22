using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

internal sealed partial class WheelFilterApp : UiApp
{
    public int AcceptedWheelCount { get; private set; }
    public float LastScrollOffset { get; private set; }
    public float LastViewportSize { get; private set; }

    private readonly WheelState _ctrlWheel;

    public WheelFilterApp()
    {
        _ctrlWheel = new WheelState(wheel => (wheel.Modifiers & KeyModifiers.Ctrl) != 0);
    }

    [Command]
    private void ZoomWheel()
    {
        AcceptedWheelCount++;
    }

    protected override void Render()
    {
        using (Container list = Column(id: "rows")
            .FillWidth()
            .Height(200)
            .ScrollY()
            .Virtualize(50, 40))
        {
            VirtualWindow window = list.RowsOnScreen;
            LastScrollOffset = window.ScrollOffset;
            LastViewportSize = window.ViewportSize;

            for (int row = window.First; row < window.End; row++)
            {
                using (Row(id: row).FillWidth().Height(40).OnWheel(_ctrlWheel, ZoomWheelCommand))
                {
                    Text($"Row {row}");
                }
            }
        }
    }
}

internal sealed partial class AccentSegmentedApp : App
{
    private int _selected;

    public AccentSegmentedApp(Theme theme)
    {
        Theme = theme;
    }

    [Command]
    private void Pick(int index)
    {
        _selected = index;
    }

    protected override void Render()
    {
        using (Column().Pad(16).Gap(12).Fill(Colors.Background))
        {
            using (Segmented(label: "Scale").Accent())
            {
                Segment("Hours", _selected == 0, PickCommand(0));
                Segment("Days", _selected == 1, PickCommand(1));
                Segment("Weeks", _selected == 2, PickCommand(2));
            }
        }
    }
}

public class SchedulerPrimitivesTests
{
    [Test]
    public async Task WheelFilterBubblesUnhandledVerticalScrollToParentList()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WheelFilterApp();
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 400, Height = 240, Fonts = fonts, Render = false });
        host.Settle();

        await Assert.That(app.LastViewportSize).IsGreaterThanOrEqualTo(190f);
        await Assert.That(app.LastScrollOffset).IsEqualTo(0f);

        // Plain vertical wheel over a child with a Ctrl-only WheelState bubbles up and scrolls the Virtualize list.
        host.Wheel(100, 60, 0, 240);
        host.Settle();
        await Assert.That(app.AcceptedWheelCount).IsEqualTo(0);
        await Assert.That(app.LastScrollOffset).IsGreaterThan(0f);

        // Ctrl+wheel is accepted by the child's WheelState and invokes the command without scrolling further.
        host.Wheel(100, 60, 0, 120, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.AcceptedWheelCount).IsEqualTo(1);
        await Assert.That(app.LastScrollOffset).IsLessThanOrEqualTo(241f);
    }

    [Test]
    public async Task AccentSegmentedPassesLayoutAndContrastChecksInLightAndDark()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach (Theme theme in new[] { Theme.Light, Theme.Dark })
        {
            using var host = new HeadlessHost(
                new AccentSegmentedApp(theme),
                new HeadlessOptions { Width = 420, Height = 160, Fonts = fonts, Render = false });
            host.Settle();
            await Assert.That(host.Check()).IsEmpty();

            host.Click("Days", Role.RadioButton);
            host.Settle();
            await Assert.That(host.Check()).IsEmpty();
        }
    }

    // Dark text on a bright pill doesn't read on the dark track round it, which is not what it's on.
    [Test]
    public async Task ASelectedSegmentsTextIsReadOnItsPillNotTheTrack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        Theme theme = Theme.Dark with { OnAccent = ColorF.FromRgb(0x10130A) };
        theme = theme.WithAccent(ColorF.FromRgb(0xC8FF4D));
        using var host = new HeadlessHost(
            new AccentSegmentedApp(theme),
            new HeadlessOptions { Width = 420, Height = 160, Fonts = fonts, Render = false });
        host.Settle();

        await Assert.That(TextColourOf(host, "Hours")).IsEqualTo(theme.OnAccent);
        await Assert.That(host.Check()).IsEmpty();

        host.Click("Days", Role.RadioButton);
        host.Settle();
        await Assert.That(TextColourOf(host, "Days")).IsEqualTo(theme.OnAccent);
        await Assert.That(host.Check()).IsEmpty();
    }

    private static ColorF TextColourOf(HeadlessHost host, string text)
    {
        for (int id = 0; host.Elements.TryInspect(id, out ElementInfo info); id++)
        {
            if (info.Text == text)
            {
                return info.Paint.TextColor;
            }
        }

        throw new InvalidOperationException($"No text \"{text}\".");
    }
}
