using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Actions that show on a row only while the pointer is over it, or the focus is inside it: a chat message's react and
// reply buttons, a mail row's archive. And an overlay pinned to the bottom middle of its parent.
public class ShowOnHoverTests
{
    private sealed class RowsApp : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            for (int row = 0; row < 2; row++)
            {
                using (ui.Row().Key(row + 1).Width(300).Height(40).HoverFill(new ColorF(0.1f, 0.1f, 0.1f, 1)).Begin())
                {
                    ui.Box().Key(1).Grow();
                    // The actions: a group, so the box itself has no hover fill of its own; the button inside does.
                    using (ui.Row().Key(2).Padding(4).ShowOnHover().Begin())
                    {
                        ui.Box().Key(1).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).HoverFill(new ColorF(0, 0, 1, 1))
                            .OnClick(new SubMsg(row + 1)).Role(Role.Button).Label(row == 0 ? "First" : "Second");
                    }
                }
            }
            // Pinned to the bottom middle of a 300 by 200 box, 10 up.
            using (ui.Box().Key(9).Absolute(0, 100).Size(300, 200).Begin())
            {
                ui.Box().Key(1).Size(40, 20).Pin(Align.Center, Align.End, 0, -10).Role(Role.Button).Label("Pinned");
            }
        }

        public int Clicked;
        protected override void Update(UiContext ui, SubMsg message) => Clicked = message.Act;
    }

    private static bool Red(HeadlessHost host, RectF bounds)
    {
        Span<byte> pixel = host.Capture().Pixel((int)bounds.Center.X, (int)bounds.Center.Y);
        return pixel[0] > 128 && pixel[2] < 64;
    }

    [Test]
    public async Task ActionsShowOnTheirRowOnlyWhileItIsHoveredOrFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RowsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 320, Fonts = fonts });
        host.Settle();
        RectF first = host.Find("First", Role.Button).Bounds, second = host.Find("Second", Role.Button).Bounds;
        await Assert.That(Red(host, first)).IsFalse();
        await Assert.That(Red(host, second)).IsFalse();

        // Over the first row, away from its actions: the first row's show, the second's don't.
        host.PointerMove(40, first.Center.Y);
        host.Advance(0.5);
        await Assert.That(Red(host, first)).IsTrue();
        await Assert.That(Red(host, second)).IsFalse();

        // Onto the action itself: still showing (it has its own hover).
        host.PointerMove(first.Center.X, first.Center.Y);
        host.Advance(0.5);
        Span<byte> pixel = host.Capture().Pixel((int)first.Center.X, (int)first.Center.Y);
        await Assert.That(pixel[2] > 128).IsTrue();
        host.Click(first.Center.X, first.Center.Y);
        await Assert.That(app.Clicked).IsEqualTo(1);

        // Off both rows: hidden again.
        host.PointerMove(300, 310);
        host.Advance(0.5);
        await Assert.That(Red(host, first)).IsFalse();

        // Tabbing into the second row's action shows it.
        host.Key(Keys.Tab); // on from First, which the click focused
        host.Advance(0.5);
        bool secondShows = Red(host, second)
            || host.Capture().Pixel((int)second.Center.X, (int)second.Center.Y)[2] > 128;
        await Assert.That(secondShows).IsTrue();
        await Assert.That(Red(host, first)).IsFalse();

        // Pinned: centred across the box, its bottom 10 above the box's bottom.
        RectF pinned = host.Find("Pinned", Role.Button).Bounds;
        await Assert.That(pinned.X).IsEqualTo(130f).Within(0.5f);
        await Assert.That(pinned.Bottom).IsEqualTo(290f).Within(0.5f);
    }

    // ColorF.Over is what the GPU draws for one colour over another: a hover look picked in code matches a
    // translucent hover layer drawn over the fill.
    [Test]
    public async Task OverMatchesOneColourDrawnOverAnother()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF under = new(0.30f, 0.55f, 1f), top = new(1, 1, 1, 0.12f);
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(10).Gap(10);
            using (ui.Box().Key(1).Size(40, 40).Fill(under).Begin())
            {
                ui.Box().Key(1).Size(40, 40).Fill(top);
            }

            ui.Box().Key(2).Size(40, 40).Fill(ColorF.Over(under, top));
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 120, Height = 120, Fonts = fonts });
        host.Settle();
        RgbaImage image = host.Capture();
        // The first box spans y 10 to 50, the second y 60 to 100.
        byte[] firstPixel = image.Pixel(30, 30).ToArray(), secondPixel = image.Pixel(30, 80).ToArray();
        for (int channel = 0; channel < 4; channel++)
        {
            await Assert.That(Math.Abs(firstPixel[channel] - secondPixel[channel])).IsLessThanOrEqualTo(1);
        }
        // And it isn't the colour underneath.
        await Assert.That(Math.Abs(firstPixel[0] - (int)MathF.Round(under.R * 255))).IsGreaterThan(5);
    }

    [Test]
    public async Task ARowsTimeHidesWhileTheRowIsHovered()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StatusApp(),
            new HeadlessOptions { Width = 320, Height = 80, Fonts = fonts });
        host.Settle();
        RectF age = host.Find("Age", Role.Image).Bounds;
        await Assert.That(Red(host, age)).IsTrue();

        host.PointerMove(40, age.Center.Y);
        host.Advance(0.5);
        await Assert.That(Red(host, age)).IsFalse();

        host.PointerMove(310, 70);
        host.Advance(0.5);
        await Assert.That(Red(host, age)).IsTrue();
    }

    internal sealed class StatusApp : UiApp<PickMsg>
    {
        protected override void Render(Ui<PickMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            using (ui.Row(key: 1, width: 300, height: 40, hoverFill: new ColorF(0.1f, 0.1f, 0.1f, 1)))
            {
                ui.Box().Key(1).Grow();
                ui.Box().Key(2).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).HideOnHover().Role(Role.Image).Label("Age");
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }
    // A panel that closes on a timer asks first whether the pointer or the focus is in it: each message records what
    // the page read, a posted one standing in for the timer.
    private sealed class PanelApp : UiApp<SubMsg>
    {
        public bool PointerInside, FocusInside;

        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background).Padding(20).Gap(20);
            using (ui.Column(key: "panel", width: 200, padding: 12, fill: ui.Theme.Surface))
            {
                ui.Text("Operations", key: 1);
                ui.Button(new SubMsg(1), "Show in folder", key: 2);
            }

            ui.Button(new SubMsg(2), "Elsewhere", key: "elsewhere");
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            PointerInside = PointerIsIn("panel");
            FocusInside = FocusIsIn("panel");
        }
    }

    [Test]
    public async Task APageReadsWhetherThePointerOrTheFocusIsInsideAnElement()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PanelApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();

        // Over the panel's text, which takes no input, and nothing focused.
        RectF title = host.Find("Operations", Role.Text).Bounds;
        host.PointerMove(title.Center.X, title.Center.Y);
        app.Post(new SubMsg(0));
        host.Settle();
        await Assert.That((app.PointerInside, app.FocusInside)).IsEqualTo((true, false));

        host.Click("Show in folder", Role.Button);
        host.Settle();
        await Assert.That((app.PointerInside, app.FocusInside)).IsEqualTo((true, true));

        host.Click("Elsewhere", Role.Button);
        host.Settle();
        await Assert.That((app.PointerInside, app.FocusInside)).IsEqualTo((false, false));
    }
}
