using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// Actions that show on a row only while the pointer is over it, or the focus is inside it: a chat message's react and
// reply buttons, a mail row's archive. And an overlay pinned to the bottom middle of its parent.
public class ShowOnHoverTests
{
    private sealed class RowsApp : App<SubMsg>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1));
            for (int row = 0; row < 2; row++)
            {
                using (Row().Id(row + 1).Width(300).Height(40).HoverFill(new ColorF(0.1f, 0.1f, 0.1f, 1)))
                {
                    Box().Id(1).Grow();
                    // The actions: a group, so the box itself has no hover fill of its own; the button inside does.
                    using (Row().Id(2).Pad(4).ShowOnHover())
                    {
                        Box().Id(1).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).HoverFill(new ColorF(0, 0, 1, 1))
                            .OnClick(new SubMsg(row + 1)).Role(Role.Button).Label(row == 0 ? "First" : "Second");
                    }
                }
            }
            // Pinned to the bottom middle of a 300 by 200 box, 10 up.
            using (Column().Id(9).Absolute(0, 100).Size(300, 200))
            {
                Box().Id(1).Size(40, 20).Pin(Align.Center, Align.End, 0, -10).Role(Role.Button).Label("Pinned");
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

    // A row's hover-only actions, one of which has a hover-only mark of its own, as a window's Close button does: over
    // that button, or with the focus on it, the pointer and the focus are still in the row.
    private sealed class NestedApp : App<SubMsg>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1));
            using (Row().Id(1).Width(300).Height(40).HoverFill(new ColorF(0.1f, 0.1f, 0.1f, 1)))
            using (Row().Id(1).Grow().ShowOnHover())
            {
                Box().Id(1).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).Label("Outer");
                using (Row().Id(2).Size(48, 24).OnClick(new SubMsg(1)).Role(Role.Button).Label("Close"))
                {
                    Box().Id(1).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).ShowOnHover().Label("Inner");
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ARowStaysShownOverAButtonWithAHoverOnlyMarkOfItsOwn(bool byKeyboard)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new NestedApp(),
            new HeadlessOptions { Width = 320, Height = 120, Fonts = fonts });
        host.Settle();
        RectF close = host.Find("Close", Role.Button).Bounds;
        var outer = new RectF(close.X - 24, close.Y, 24, 24);
        var inner = new RectF(close.X, close.Y, 24, 24);
        await Assert.That(Red(host, outer)).IsFalse();

        if (byKeyboard)
        {
            host.Key(Keys.Tab);
        }
        else
        {
            host.PointerMove(outer.Center.X, outer.Center.Y);
            host.Advance(0.5);
            await Assert.That(Red(host, outer)).IsTrue();
            await Assert.That(Red(host, inner)).IsFalse();
            host.PointerMove(close.Right - 4, close.Center.Y);
        }

        host.Advance(0.5);
        await Assert.That(Red(host, outer)).IsTrue();
        await Assert.That(Red(host, inner)).IsTrue();

        if (!byKeyboard)
        {
            // Straight out of the button and the row: both go.
            host.PointerMove(310, 110);
            host.Advance(0.5);
            await Assert.That(Red(host, outer)).IsFalse();
            await Assert.That(Red(host, inner)).IsFalse();
        }
    }

    // A row that isn't always hovered: disabled, or with no look of its own under the pointer, for a while. Its first
    // mark is red and shows on hover; its second is red while the row is hovered.
    private sealed class ChangingRowApp : App<SubMsg>
    {
        public bool IsDisabled, IsPlain;

        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1));
            ColorF? hover = IsPlain ? null : new ColorF(0.1f, 0.1f, 0.1f, 1);
            using (Row().Id(1).Width(300).Height(40).HoverFill(hover).Disabled(IsDisabled))
            {
                Box().Id(1).Grow();
                using (Row().Id(2))
                {
                    Box().Id(1).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).ShowOnHover().Label("Shown");
                    Box().Id(2).Size(24, 24).HoverFill(new ColorF(1, 0, 0, 1)).SharesHover().Label("Lit");
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }

        public void Change(bool disabled, bool plain)
        {
            (IsDisabled, IsPlain) = (disabled, plain);
            Invalidate();
        }
    }

    private static (bool Shown, bool Lit) Marks(HeadlessHost host)
    {
        host.Advance(0.5);
        return (Red(host, new RectF(252, 0, 24, 24)), Red(host, new RectF(276, 0, 24, 24)));
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task ARowHoveredOnlyLaterShowsItsActionsThen(bool disabled, bool plain)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChangingRowApp { IsDisabled = disabled, IsPlain = plain };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 80, Fonts = fonts });
        host.Settle();
        app.Change(disabled: false, plain: false);
        host.Settle();
        await Assert.That(Marks(host)).IsEqualTo((false, false));

        host.PointerMove(40, 20);
        await Assert.That(Marks(host)).IsEqualTo((true, true));

        host.PointerMove(310, 70);
        await Assert.That(Marks(host)).IsEqualTo((false, false));
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task ARowNoLongerHoveredHidesItsActionsUnderAPointerAtRest(bool disabled, bool plain)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ChangingRowApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 80, Fonts = fonts });
        host.Settle();
        host.PointerMove(40, 20);
        await Assert.That(Marks(host)).IsEqualTo((true, true));

        app.Change(disabled, plain);
        host.Settle();
        await Assert.That(Marks(host)).IsEqualTo((false, false));

        app.Change(disabled: false, plain: false);
        host.Settle();
        await Assert.That(Marks(host)).IsEqualTo((true, true));
    }

    private sealed class WaitingApp : App<SubMsg>
    {
        public bool IsWaiting = true;

        protected override void Render() =>
            Box().Id(1).Size(40, 40).Fill(new ColorF(0, 0, 0, 1)).HoverFill(new ColorF(1, 0, 0, 1))
                .OnClick(new SubMsg(1)).Role(Role.Button).Label("Save").Disabled(IsWaiting);

        protected override void Update(UiContext ui, SubMsg message)
        {
        }

        public void Ready()
        {
            IsWaiting = false;
            Invalidate();
        }
    }

    [Test]
    public async Task AButtonEnabledUnderAPointerAtRestIsHovered()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WaitingApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 80, Height = 80, Fonts = fonts });
        host.Settle();
        host.PointerMove(20, 20);
        host.Advance(0.5);
        await Assert.That(Red(host, new RectF(0, 0, 40, 40))).IsFalse();

        app.Ready();
        host.Settle();
        host.Advance(0.5);
        await Assert.That(Red(host, new RectF(0, 0, 40, 40))).IsTrue();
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
            ui.Root.Pad(10).Gap(10);
            using (ui.Column().Id(1).Size(40, 40).Fill(under))
            {
                ui.Box().Id(1).Size(40, 40).Fill(top);
            }

            ui.Box().Id(2).Size(40, 40).Fill(ColorF.Over(under, top));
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

    internal sealed class StatusApp : App<PickMsg>
    {
        protected override void Render()
        {
            Root.Fill(new ColorF(0, 0, 0, 1));
            using (Row(id: 1).Width(300).Height(40).HoverFill(new ColorF(0.1f, 0.1f, 0.1f, 1)))
            {
                Box().Id(1).Grow();
                Box().Id(2).Size(24, 24).Fill(new ColorF(1, 0, 0, 1)).HideOnHover().Role(Role.Image).Label("Age");
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }
    // A panel that closes on a timer asks first whether the pointer or the focus is in it: each message records what
    // the page read, a posted one standing in for the timer.
    private sealed class PanelApp : App<SubMsg>
    {
        public bool PointerInside, FocusInside;

        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(20);
            using (Column(id: "panel").Width(200).Pad(12).Fill(Colors.Surface))
            {
                Text("Operations", id: 1);
                Button("Show in folder", new SubMsg(1), id: 2);
            }

            Button("Elsewhere", new SubMsg(2), id: "elsewhere");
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
