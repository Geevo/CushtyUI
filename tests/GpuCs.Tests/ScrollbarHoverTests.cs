using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A thin overlay scrollbar is hard to grab with a mouse. A theme can have it widen towards the content and light up
/// with the pointer over it (<see cref="Theme.ScrollbarHoverThickness"/>, <see cref="Theme.ScrollbarHover"/>), and
/// the wider bar takes a press as far in as it's drawn; by default a bar stays as <c>Scrollbars()</c> made it.
/// </summary>
public class ScrollbarHoverTests
{
    private static readonly ColorF Black = new(0, 0, 0, 1);

    private static readonly Theme Widening = Theme.Dark with
    {
        ScrollbarHoverThickness = 14,
        ScrollbarHover = new ColorF(1, 1, 1, 0.9f),
    };

    internal sealed class ListApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: 1, role: Role.List, label: "Files")
                .Size(200, 300)
                .Scroll(ScrollMode.Vertical)
                .Fill(Black)
                .Scrollbars())
            {
                for (int i = 0; i < 60; i++)
                {
                    ui.Text($"Row {i}", key: i).Height(30);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    private static HeadlessHost Open(FontLibrary fonts, Theme theme) =>
        new(new ListApp { Theme = theme }, new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });

    // How wide the thumb is drawn on the line at y, counted in from the list's right edge, and its brightest red.
    private static (int Width, int Brightest) Thumb(RgbaImage image, RectF list, int y)
    {
        int width = 0;
        int brightest = 0;
        for (int x = (int)list.Right - 1; x > (int)list.Right - 30; x--)
        {
            int red = image.Pixel(x, y)[0];
            if (red > 30)
            {
                width++;
                brightest = Math.Max(brightest, red);
            }
        }

        return (width, brightest);
    }

    [Test]
    public async Task ABarWidensAndLightsWithThePointerOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Widening);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        int lineY = (int)list.Y + 20;
        (int restWidth, int restBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(restWidth).IsBetween(5, 7);

        host.PointerMove(list.Right - 5, lineY);
        host.Settle();
        (int hoverWidth, int hoverBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(hoverWidth).IsBetween(13, 15);
        await Assert.That(hoverBright).IsGreaterThan(restBright + 100);

        host.PointerMove(list.Center.X, list.Center.Y);
        host.Settle();
        (int backWidth, int backBright) = Thumb(host.Capture(), list, lineY);
        await Assert.That(backWidth).IsEqualTo(restWidth);
        await Assert.That(backBright).IsEqualTo(restBright);
    }

    [Test]
    public async Task AWidenedBarTakesAPressAsFarInAsItsDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Widening);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        float firstY = host.Find("Row 0").Bounds.Y;
        // 13 px in from the edge: inside the widened thumb, outside a 6 px bar's reach.
        float x = list.Right - 13;
        host.PointerMove(x, list.Y + 20);
        host.Settle();
        host.DragTo(x, list.Y + 20, x, list.Y + 120);
        host.Settle();
        await Assert.That(host.Find("Row 0").Bounds.Y).IsLessThan(firstY - 100);
    }

    internal sealed class GutterApp(bool gutter) : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: 1, role: Role.List, label: "Code")
                .Size(200, 300)
                .Padding(8)
                .Scroll(ScrollMode.Vertical)
                .Scrollbars(gutter: gutter))
            {
                for (int i = 0; i < 40; i++)
                {
                    string? label = i == 0 ? "Line" : null;
                    ui.Box(key: i, role: Role.Group, label: label).Height(20).FillWidth().Fill(Black);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task AGutterKeepsTheContentOutFromUnderTheBar()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        foreach ((Theme theme, float bar) in new[] { (Theme.Dark, 6f), (Widening, 14f) })
        {
            using var host = new HeadlessHost(
                new GutterApp(gutter: true) { Theme = theme },
                new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });
            host.Settle();
            RectF list = host.Find("Code").Bounds;
            RectF line = host.Find("Line").Bounds;
            // The bar and the gap either side of it, then the list's own padding.
            float gutter = bar + (2 * Compositing.Scrollbars.Inset);
            await Assert.That(line.Right).IsEqualTo(list.Right - 8 - gutter).Within(0.5f);
            await Assert.That(line.X).IsEqualTo(list.X + 8).Within(0.5f);
        }

        using var plain = new HeadlessHost(
            new GutterApp(gutter: false),
            new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });
        plain.Settle();
        float plainRight = plain.Find("Code").Bounds.Right - 8;
        await Assert.That(plain.Find("Line").Bounds.Right).IsEqualTo(plainRight).Within(0.5f);
    }

    internal sealed class WideApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: 1, role: Role.List, label: "Code")
                .Size(200, 300)
                .Scroll(ScrollMode.Both)
                .Fill(Black)
                .Scrollbars(gutter: true))
            {
                for (int i = 0; i < 40; i++)
                {
                    ui.Box(key: i).Size(1000, 20).Fill(new ColorF(1, 0, 0, 1));
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task ALongLineStopsShortOfTheGutter()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new WideApp(),
            new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("Code").Bounds;
        RgbaImage image = host.Capture();
        // Down the middle of the right gutter, below the thumb, and along the bottom one left of it: no red.
        int gutterX = (int)list.Right - 3;
        int gutterY = (int)list.Bottom - 3;
        await Assert.That((int)image.Pixel(gutterX, (int)list.Y + 200)[0]).IsLessThan(100);
        await Assert.That((int)image.Pixel((int)list.Center.X, gutterY)[0]).IsLessThan(100);
        // Short of it, the content shows.
        await Assert.That((int)image.Pixel((int)list.Right - 20, (int)list.Y + 200)[0]).IsGreaterThan(200);
    }

    // The gutter given up for padding of the same size, which a page that keeps its own room for the bars does.
    internal sealed class GutterGivenUpApp : UiApp<int>
    {
        public bool Gutter = true;

        protected override void Render(Ui<int> ui)
        {
            float room = 6 + (2 * Compositing.Scrollbars.Inset);
            Edges padding = Gutter ? default : new Edges(0, 0, room, room);
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: 1, role: Role.List, label: "Code")
                .Size(200, 300)
                .Padding(padding)
                .Scroll(ScrollMode.Both)
                .Fill(Black)
                .Scrollbars(gutter: Gutter))
            {
                for (int i = 0; i < 40; i++)
                {
                    ui.Box(key: i).Size(1000, 20).Fill(new ColorF(1, 0, 0, 1));
                }
            }
        }

        protected override void Update(UiContext ui, int message) => Gutter = false;
    }

    [Test]
    public async Task AGutterGivenUpForPaddingOfItsSizeNoLongerClips()
    {
        // The strip was cleared only when the padding changed, so the same padding given by hand kept the clip.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new GutterGivenUpApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("Code").Bounds;
        int gutterX = (int)list.Right - 3;
        await Assert.That((int)host.Capture().Pixel(gutterX, (int)list.Y + 200)[0]).IsLessThan(100);
        app.Post(1);
        host.Settle();
        await Assert.That(app.Gutter).IsFalse();
        await Assert.That((int)host.Capture().Pixel(gutterX, (int)list.Y + 200)[0]).IsGreaterThan(200);
    }

    // A pane the compositor scrolls, with a gutter, that becomes one the page scrolls itself (and leaves at the top).
    internal sealed class ScrollsItselfLaterApp(string layout) : UiApp<int>
    {
        public bool Itself;

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            Element<int> pane = layout switch
            {
                "grid" => ui.Grid(key: 1, role: Role.List, label: "Pane").Columns(1),
                "wrap" => ui.Row(key: 1, role: Role.List, label: "Pane").WrapItems(),
                _ => ui.Column(key: 1, role: Role.List, label: "Pane"),
            };
            pane.Size(200, 200).Fill(Black);
            if (Itself)
            {
                pane.ScrollsItself();
            }
            else
            {
                pane.Scroll(ScrollMode.Vertical).Scrollbars(gutter: true);
            }

            using (pane)
            {
                for (int i = 0; i < 20; i++)
                {
                    string? label = i == 0 ? "First" : null;
                    ColorF fill = i == 0 ? new ColorF(0, 1, 0, 1) : new ColorF(1, 0, 0, 1);
                    ui.Box(key: i, role: Role.Group, label: label).Size(200, 30).Fill(fill);
                }
            }
        }

        protected override void Update(UiContext ui, int message) => Itself = true;
    }

    [Test]
    [Arguments("column")]
    [Arguments("grid")]
    [Arguments("wrap")]
    public async Task APaneThatComesToScrollItselfLosesTheOffsetAndGutter(string layout)
    {
        // The tree took the gutter away but said so only while laying out a scroller, and the compositor kept the
        // offset: the content stayed 100 px up and clipped short of the strip.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ScrollsItselfLaterApp(layout);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        RectF pane = host.Find("Pane").Bounds;
        host.Wheel(pane.Center.X, pane.Center.Y, 0, 100);
        host.Settle();
        await Assert.That(host.Find("First").Bounds.Y).IsEqualTo(pane.Y - 100).Within(0.5f);

        app.Post(1);
        host.Settle();
        await Assert.That(app.Itself).IsTrue();
        await Assert.That(host.Find("First").Bounds.Y).IsEqualTo(pane.Y).Within(0.5f);
        RgbaImage shot = host.Capture();
        await Assert.That((int)shot.Pixel((int)pane.Right - 3, (int)pane.Y + 100)[0]).IsGreaterThan(200);

        // Drawn there too: the compositor placed the content by the offset it last presented, 100 px up.
        await Assert.That((int)shot.Pixel((int)pane.X + 10, (int)pane.Y + 10)[1]).IsGreaterThan(200);
    }

    // A list that scrolls down only, with a row far wider than it.
    internal sealed class DownOnlyApp : UiApp<int>
    {
        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            using (ui.Column(key: "down", role: Role.List, label: "Down")
                .Size(200, 200)
                .Scroll(ScrollMode.Vertical)
                .Fill(Black)
                .Scrollbars())
            {
                for (int i = 0; i < 20; i++)
                {
                    ui.Box(key: i).Size(600, 30).Fill(new ColorF(1, 0, 0, 1));
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    [Test]
    public async Task AListThatScrollsDownHasNoBarAcross()
    {
        // The bars were worked out from the content on both axes, so a vertical list drew a bar along its bottom and
        // a press on its track paged it sideways.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DownOnlyApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("Down").Bounds;
        float x = list.X + 150;
        float y = list.Bottom - 3;
        host.PointerMove(x, y);
        host.PointerDown(x, y);
        host.PointerUp(x, y);
        host.Settle();
        await Assert.That(app.ScrollOffsetOf("down").X).IsEqualTo(0f);
    }

    // A list that scrolls down only, widening from 200 to 380 px on the theme's spring, its rows wider still.
    internal sealed class WideningApp : UiApp<int>
    {
        public bool Wide;
        public int Clicks;

        protected override void Render(Ui<int> ui)
        {
            ui.Root.Fill(Black).Padding(20);
            float width = Wide ? 380 : 200;
            using (ui.Column(key: "down", role: Role.List, label: "Down")
                .Size(width, 200)
                .Scroll(ScrollMode.Vertical)
                .Fill(Black)
                .Scrollbars())
            {
                for (int i = 0; i < 20; i++)
                {
                    ui.Box(key: i).Size(600, 30).Fill(new ColorF(1, 0, 0, 1)).OnClick(2);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
            if (message == 1)
            {
                Wide = true;
            }
            else
            {
                Clicks++;
            }
        }
    }

    [Test]
    public async Task AListThatScrollsDownTakesNoPressAcrossWhileItWidens()
    {
        // The axis it doesn't scroll sent the box's new width as its extent, which the narrower box still on screen
        // overflowed: a press along its bottom was taken by a bar that wasn't drawn for it.
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new WideningApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        RectF list = host.Find("Down").Bounds;
        float x = list.X + 100;
        float y = list.Bottom - 6;
        app.Post(1);
        host.Advance(1.0 / 60);
        await Assert.That(host.Find("Down").Bounds.Width).IsLessThan(370f);
        host.PointerMove(x, y);
        host.PointerDown(x, y);
        host.PointerUp(x, y);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    [Test]
    public async Task ByDefaultABarStaysAsItIs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(fonts, Theme.Dark);
        host.Settle();
        RectF list = host.Find("Files").Bounds;
        int lineY = (int)list.Y + 20;
        (int Width, int Brightest) rest = Thumb(host.Capture(), list, lineY);
        host.PointerMove(list.Right - 5, lineY);
        host.Settle();
        await Assert.That(Thumb(host.Capture(), list, lineY)).IsEqualTo(rest);

        float x = list.Right - 13;
        float firstY = host.Find("Row 0").Bounds.Y;
        host.DragTo(x, list.Y + 20, x, list.Y + 120);
        host.Settle();
        await Assert.That(host.Find("Row 0").Bounds.Y).IsEqualTo(firstY);
    }

    // A pane the app takes away while its thumb is held, and then another in the same place.
    private sealed class SwappedPaneApp : UiApp<int>
    {
        public int Pane;

        public bool Dragging => Tree.DraggingScrollbar;

        protected override void Render(Ui<int> ui)
        {
            ui.Root.AlignItems(Align.Start).Fill(ui.Theme.Background);
            if (Pane < 0)
            {
                return;
            }

            string name = Pane == 0 ? "First" : "Second";
            using (ui.Column(key: 10 + Pane, label: name)
                .Width(200).Height(300)
                .Scroll(ScrollMode.Vertical)
                .Scrollbars())
            {
                for (int row = 0; row < 100; row++)
                {
                    ui.Text("Row").Key(row).Height(30);
                }
            }
        }

        protected override void Update(UiContext ui, int message)
        {
        }
    }

    // The held thumb was kept by the pane's slot, and a pane made in it after the held one went was moved by the
    // drag as though it were the one held.
    [Test]
    public async Task AThumbHeldOnAPaneThatGoesDoesntMoveThePaneMadeInItsPlace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SwappedPaneApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        int first = host.Find("First").VisualId;
        host.PointerMove(196, 10);
        host.PointerDown(196, 10);
        host.PointerMove(196, 60);
        host.Settle();
        await Assert.That(host.Snapshot.TryGetScrollOffset(first, out Vector2 held)).IsTrue();
        await Assert.That(held.Y).IsGreaterThan(100f);

        // Gone for a render, then a new one, made in the slot the held one left.
        app.Pane = -1;
        app.Invalidate();
        host.Settle();
        app.Pane = 1;
        app.Invalidate();
        host.Settle();
        int second = host.Find("Second").VisualId;
        host.PointerMove(196, 200);
        host.PointerUp(196, 200);
        host.Settle();
        host.Snapshot.TryGetScrollOffset(second, out Vector2 moved);
        await Assert.That(moved.Y).IsEqualTo(0f);
        await Assert.That(app.Dragging).IsFalse();
    }
}
