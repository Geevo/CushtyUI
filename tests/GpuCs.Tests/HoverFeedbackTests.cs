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

// Moving the pointer down a list: the row it enters lights quickly, the row it left goes out fast, so only the row
// under the pointer reads as hovered. On a spring from rest three or four rows were lit alike.
public class HoverFeedbackTests
{
    private sealed class ListApp(bool animated = false) : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            if (animated)
            {
                ui.Root.Animate(new GpuCs.Motion.SpringSpec(0.18)); // as a tree's rows are, to open and close
            }

            for (int row = 0; row < 3; row++)
            {
                using (ui.Row().Key(row + 1).Width(300).Height(40).HoverFill(new ColorF(1, 1, 1, 1)).Begin())
                {
                    ui.Box().Key(1).Grow();
                    using (ui.Row().Key(2).Padding(4).ShowOnHover().Begin())
                    {
                        ui.Box()
                            .Key(1)
                            .Size(24, 24)
                            .Fill(new ColorF(1, 0, 0, 1))
                            .Role(Role.Button)
                            .Label($"Action {row}");
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    // The same rows with space between them: a checkbox list, a settings page.
    private sealed class SpacedApp : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1)).Gap(20);
            for (int row = 0; row < 2; row++)
            {
                ui.Box()
                    .Key(row + 1)
                    .Width(300)
                    .Height(30)
                    .HoverFill(new ColorF(1, 1, 1, 1))
                    .Role(Role.Button)
                    .Label($"Item {row}");
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    // How lit the row is at x = 40 (0 to 255), and how red its action is.
    private static int Lit(RgbaImage shot, float y) => shot.Pixel(40, (int)y)[1];
    private static int Red(RgbaImage shot, RectF action) => shot.Pixel((int)action.Center.X, (int)action.Center.Y)[0];

    [Test]
    public async Task TheRowEnteredLightsQuicklyAndTheRowLeftGoesOutFast()
    {
        int[] plain = await Crossing(animated: false);
        // Rows in a list that animates its rows' motion hover the same way: a tree and a table side by side differed.
        int[] animated = await Crossing(animated: true);
        await Assert.That(animated.SequenceEqual(plain)).IsTrue();
    }

    private static async Task<int[]> Crossing(bool animated)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ListApp(animated),
            new HeadlessOptions { Width = 320, Height = 140, Fonts = fonts });
        host.Settle();
        RectF a0 = host.Find("Action 0", Role.Button).Bounds, a1 = host.Find("Action 1", Role.Button).Bounds;
        float y0 = a0.Center.Y, y1 = a1.Center.Y;

        host.PointerMove(40, y0);
        host.Advance(0.5);
        RgbaImage shot = host.Capture();
        await Assert.That(Lit(shot, y0)).IsGreaterThan(250);
        await Assert.That(Red(shot, a0)).IsGreaterThan(250);

        // One frame at 60 Hz after moving down a row: the new row and its action about half way on, the old row
        // about half way out (142 of 255 here: e^-0.6 of the fill; opacity moves on its own shorter curves, as it
        // blends in linear light). The old spring left the new row at 40 and the old above 210.
        host.PointerMove(40, y1);
        host.Advance(1.0 / 60);
        shot = host.Capture();
        int[] seen = [Lit(shot, y1), Red(shot, a1), Lit(shot, y0), Red(shot, a0)];
        await Assert.That(seen[0]).IsGreaterThan(100);
        await Assert.That(seen[1]).IsGreaterThan(100);
        await Assert.That(seen[2]).IsLessThan(160);
        await Assert.That(seen[3]).IsLessThan(192);

        // All the way across within 100 ms.
        host.Advance(0.1 - 1.0 / 60);
        shot = host.Capture();
        await Assert.That(Lit(shot, y0)).IsLessThan(13);
        await Assert.That(Red(shot, a0)).IsLessThan(13);
        await Assert.That(Lit(shot, y1)).IsGreaterThan(245);
        await Assert.That(Red(shot, a1)).IsGreaterThan(245);
        Console.WriteLine($"HOVER {string.Join(",", seen)}");
        return seen;
    }

    // A hover fade changes a colour and moves nothing, so the frames it takes don't place the window's visuals again:
    // on a page of 25,000 spans that walk was 0.5 to 0.7 ms a frame of a fade that changed one fill. A fade of
    // opacity, as an action shown on hover, still places every frame.
    [Test]
    public async Task AHoverFadePlacesNothingAgain()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using (var host = new HeadlessHost(
            new SpacedApp(),
            new HeadlessOptions { Width = 320, Height = 140, Fonts = fonts }))
        {
            host.Settle();
            host.PointerMove(40, host.Find("Item 0", Role.Button).Bounds.Center.Y);
            host.Advance(1.0 / 60);
            int placed = host.Compositor.FramesPlaced;
            host.Advance(0.1);
            await Assert.That(host.Compositor.FramesPlaced - placed).IsLessThanOrEqualTo(1);
        }

        using (var host = new HeadlessHost(
            new ListApp(),
            new HeadlessOptions { Width = 320, Height = 140, Fonts = fonts }))
        {
            host.Settle();
            host.PointerMove(40, host.Find("Action 0", Role.Button).Bounds.Center.Y);
            host.Advance(1.0 / 60);
            int placed = host.Compositor.FramesPlaced;
            host.Advance(0.05);
            await Assert.That(host.Compositor.FramesPlaced - placed).IsGreaterThanOrEqualTo(2);
        }
    }

    [Test]
    public async Task ItemsWithSpaceBetweenEaseOnAndOff()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SpacedApp(),
            new HeadlessOptions { Width = 320, Height = 140, Fonts = fonts });
        host.Settle();
        float y0 = host.Find("Item 0", Role.Button).Bounds.Center.Y;
        float y1 = host.Find("Item 1", Role.Button).Bounds.Center.Y;
        float gap = host.Find("Item 0", Role.Button).Bounds.Bottom + 10;

        // From nothing: on the way up after a frame, not popped on.
        host.PointerMove(40, y0);
        host.Advance(1.0 / 60);
        int lit = Lit(host.Capture(), y0);
        await Assert.That(lit > 30 && lit < 200).IsTrue();
        host.Advance(0.3);
        await Assert.That(Lit(host.Capture(), y0)).IsGreaterThan(250);

        // Into the space between: on the way down after a frame, not snapped off, and gone by 250 ms.
        host.PointerMove(40, gap);
        host.Advance(1.0 / 60);
        lit = Lit(host.Capture(), y0);
        await Assert.That(lit > 160 && lit < 250).IsTrue();
        host.Advance(0.25 - 1.0 / 60);
        await Assert.That(Lit(host.Capture(), y0)).IsLessThan(13);

        // On to the next item: eased on again.
        host.PointerMove(40, y1);
        host.Advance(1.0 / 60);
        lit = Lit(host.Capture(), y1);
        await Assert.That(lit > 30 && lit < 200).IsTrue();
    }

    [Test]
    public async Task AHoverFillFadesInAndOutWithoutDarkening()
    {
        // Moving between menu items crossfades their hover fills. Transparent is (0, 0, 0, 0): animated as
        // straight RGBA the fading items went darker than the menu behind them, which flickered.
        var host = new ControlFixtures.Host();
        var app = new MenuApp();
        app.OnStart(host.Ui);
        host.Frame();
        RectF first = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2, 3, 0));
        RectF second = app.AppTree.LayoutRect(ControlFixtures.Child(app.AppTree, 2, 3, 1));
        void MoveTo(float y)
        {
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = first.X + 30, Y = y });
            app.OnEventsHandled(host.Ui);
        }

        MoveTo(first.Y + 10);
        for (int i = 0; i < 60; i++)
        {
            host.Frame();
        }

        MoveTo(second.Y + 10);

        int partial = 0;
        float worst = 0;
        for (int i = 0; i < 60; i++)
        {
            host.Frame();
            foreach (ref readonly QuadPrimitive quad in host.Scene.Quads)
            {
                if (quad.Kind != QuadPrimitive.KindRect || quad.Background.W <= 0.01f || quad.Background.W >= 0.99f)
                {
                    continue;
                }

                if (quad.Bounds.X != first.X || (quad.Bounds.Y != first.Y && quad.Bounds.Y != second.Y))
                {
                    continue;
                }

                partial++;
                float colourError = MathF.Abs(quad.Background.X - MenuApp.Hover.R)
                    + MathF.Abs(quad.Background.Z - MenuApp.Hover.B);
                worst = MathF.Max(worst, colourError);
            }
        }

        await Assert.That(partial).IsGreaterThan(10); // both items were caught mid-fade
        await Assert.That(worst).IsLessThan(0.002f);  // in colour: only coverage changed
    }

    private sealed class MenuApp : UiApp<Msg>
    {
        public static readonly ColorF Hover = new(0.3f, 0.3f, 0.4f);
        public ElementTree<Msg> AppTree => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            ui.Root.Padding(20).Gap(8).AlignItems(Align.Start);
            using (ui.Row()
                .Key(2)
                .Width(200)
                .Height(30)
                .Padding(10, 0)
                .HoverFill(new ColorF(0.2f, 0.2f, 0.2f))
                .OnClick(Msg.Inner)
                .Tooltip("Font")
                .Begin())
            {
                ui.Text("Fira Sans").Grow();
                using (ui.Popup().Key(3).OnDismiss(Msg.Remove).Begin())
                {
                    for (int i = 0; i < 5; i++)
                    {
                        ui.Text("Item").Key(i).Padding(8, 6).Radius(5).HoverFill(Hover).OnClick(Msg.Toggle);
                    }
                }
            }

            ui.Text("Reset").Key(5).Padding(14, 7).HoverFill(new ColorF(0.5f, 0.2f, 0.2f)).OnClick(Msg.Toggle);
        }
        protected override void Update(UiContext ui, Msg message) { }
    }

    // A row of a table whose name cell takes a drag of its own: the cell is what the pointer hovers there.
    private sealed class CellApp : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(new ColorF(0, 0, 0, 1));
            for (int row = 0; row < 2; row++)
            {
                using (ui.Row().Key(row + 1).Width(300).Height(40).HoverFill(new ColorF(1, 1, 1, 1)).Begin())
                {
                    ui.Box()
                        .Key(1)
                        .Size(100, 40)
                        .HoverFill(new ColorF(0, 0, 1, 1))
                        .Role(Role.Button)
                        .Label($"Name {row}");
                    ui.Box().Key(2).Grow();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message) { }
    }

    private static int Channel(RgbaImage shot, float x, float y, int channel) => shot.Pixel((int)x, (int)y)[channel];

    // A row lost its hover while the pointer was on a cell in it that takes input of its own, as gpu-cs hovered one
    // element: it keeps it now, as CSS's :hover holds for every element the pointer is inside, and the cell shows its
    // own too.
    [Test]
    public async Task ARowKeepsItsHoverOverACellThatTakesInput()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new CellApp(),
            new HeadlessOptions { Width = 320, Height = 100, Fonts = fonts });
        host.Settle();
        RectF name = host.Find("Name 0", Role.Button).Bounds;
        float y = name.Center.Y;

        // On the row past the cell: the row lit, the cell not.
        host.PointerMove(200, y);
        host.Advance(0.5);
        RgbaImage shot = host.Capture();
        await Assert.That(Channel(shot, 200, (int)y, 1)).IsGreaterThan(250);
        await Assert.That(Channel(shot, 50, (int)y, 1)).IsGreaterThan(250);

        // On the cell: the cell blue, and the row still lit round it.
        host.PointerMove(50, y);
        host.Advance(0.5);
        shot = host.Capture();
        await Assert.That(Channel(shot, 50, (int)y, 2)).IsGreaterThan(250);
        await Assert.That(Channel(shot, 50, (int)y, 1)).IsLessThan(5);
        await Assert.That(Channel(shot, 200, (int)y, 1)).IsGreaterThan(250);
        // The other row stays dark.
        await Assert.That(Channel(shot, 200, (int)y + 40, 1)).IsLessThan(5);

        // Off both: dark.
        host.PointerMove(50, y + 40);
        host.Advance(0.5);
        shot = host.Capture();
        await Assert.That(Channel(shot, 200, (int)y, 1)).IsLessThan(5);
        await Assert.That(Channel(shot, 50, (int)y, 2)).IsLessThan(5);
    }
}
