using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Scrolling on the render side, overscroll and clipping, and keyboard focus: Tab order, the ring, and where
/// focus goes when its element does.</summary>
public class ScrollAndFocusTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        return (new ElementTree<Msg>(sink) { Shaper = new FakeShaper() }, new Ui<Msg>(), sink);
    }

    // A 200 px tall list of 100 × 20 px rows (2000 px of content).
    private static void RenderList(Ui<Msg> ui)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 100; i++)
            {
                ui.Box().Key(i).Height(20).Fill(ColorF.White).OnClick(Msg.Toggle);
            }
        }
    }

    private static int List(ElementTree<Msg> tree) => tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
    private static int Row(ElementTree<Msg> tree, int row) => tree.FindChild(List(tree), row);

    private static void Settle(Compositor compositor, ref double time)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (compositor.Tick(time) || i < 2); i++)
        {
            compositor.BuildScene(scene, time);
            time += 1 / 240.0;
        }

        compositor.BuildScene(scene, time);
    }

    [Test]
    public async Task ScrollContainerDoesNotGrowWithContentAndCullsOffscreenRows()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(List(tree)).Height).IsEqualTo(200f);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(sink.Compositor.LastCulledCount).IsEqualTo(90); // 10 rows visible
    }

    [Test]
    public async Task WheelScrollsOnTheRenderSideAndHitTestingFollows()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        sink.Reset();

        await Assert.That(tree.Wheel(Row(tree, 3), 0, 100, 0)).IsTrue();
        await Assert.That(sink.Scrolls).IsEqualTo(1);
        await Assert.That(sink.Commands).IsEqualTo(1); // nothing else: no re-render, no layout

        double time = 0;
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), time).Y).IsEqualTo(100f);
        sink.Compositor.TryGetPresented(Row(tree, 5), time, out RectF row5, out _);
        await Assert.That(row5.Y).IsEqualTo(0f); // 5 × 20 − 100

        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, time);
        await Assert.That(snapshot.HitTest(10, 5)).IsEqualTo(Row(tree, 5));
        // rows 12+ lie here but are clipped by the list
        await Assert.That(snapshot.HitTest(10, 250)).IsEqualTo(ElementTree<Msg>.RootVisualId);
    }

    [Test]
    public async Task OverscrollRubberBandsAndSpringsBack()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, -200, 0); // past the top
        double time = 0.05;
        var scene = new SceneT();
        sink.Compositor.Tick(time);
        sink.Compositor.BuildScene(scene, time);
        float during = sink.Compositor.GetScrollOffset(List(tree), time).Y;
        await Assert.That(during).IsLessThan(0f);
        await Assert.That(during).IsGreaterThan(-200f * (float)Compositor.OverscrollResistance - 0.01f);

        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), time).Y).IsEqualTo(0f);
        await Assert.That(sink.Compositor.IsAnimating).IsFalse();
    }

    // The bounce back from overscroll ends slowly, well under a pixel a frame. With the offset snapped to whole pixels
    // the page held still for frames and then jumped a pixel, a judder plain to see as it came to rest; now its text
    // moves every frame the offset does, between pixels, and rests on whole pixels, sharp.
    [Test]
    public async Task TextGlidesAsOverscrollSpringsBackAndRestsOnWholePixels()
    {
        var sink = new RecordingSink(new GlyphCache(new FakeRasterizer(), 256, 1024));
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 20; i++)
            {
                ui.Text("ab").Key(i).Height(20);
            }
        }

        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, -200, 0); // past the top

        var scene = new SceneT();
        double time = 0;
        float lastOffset = float.NaN, lastY = float.NaN;
        int slow = 0, held = 0, between = 0;
        for (int i = 0; i < 2000 && (sink.Compositor.Tick(time) || i < 2); i++, time += 1 / 240.0)
        {
            sink.Compositor.BuildScene(scene, time);
            float offset = sink.Compositor.GetScrollOffset(List(tree), time).Y, y = FirstGlyphY(scene);
            float moved = MathF.Abs(offset - lastOffset);
            if (moved is > 0.05f and < 1f)
            {
                slow++;
                if (y == lastY)
                {
                    held++;
                }

                if (y != MathF.Round(y))
                {
                    between++;
                }
            }

            (lastOffset, lastY) = (offset, y);
        }

        sink.Compositor.BuildScene(scene, time);
        await Assert.That(slow).IsGreaterThan(20);
        await Assert.That(held).IsEqualTo(0);
        await Assert.That(between).IsGreaterThan(slow / 2);

        float rest = FirstGlyphY(scene);
        await Assert.That(rest).IsEqualTo(MathF.Round(rest));
        int resampled = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                resampled++;
            }
        }

        await Assert.That(resampled).IsEqualTo(0); // sharp, not resampled
    }

    private static float FirstGlyphY(SceneT scene)
    {
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                return quad.Bounds.Y;
            }
        }

        return float.NaN;
    }

    [Test]
    public async Task ScrollExtentClampsAtTheEnd()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, 5000, 0);
        double time = 0;
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), time).Y).IsEqualTo(1800f); // 2000 − 200
    }

    [Test]
    public async Task TabMovesFocusInTreeOrderAndRevealsInsideScroll()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        await Assert.That(tree.FocusNext(backward: false, 0)).IsTrue();
        await Assert.That(tree.FocusedVisualId).IsEqualTo(Row(tree, 0));
        tree.FocusNext(backward: true, 0); // wraps to the last row
        await Assert.That(tree.FocusedVisualId).IsEqualTo(Row(tree, 99));
        await Assert.That(sink.Reveals).IsGreaterThan(0);

        double time = 0;
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), time).Y).IsEqualTo(1800f);

        await Assert.That(tree.TryActivateFocused(out Msg msg)).IsTrue();
        await Assert.That(msg).IsEqualTo(Msg.Toggle);

        tree.PointerDown(-1, 1); // pointer interaction clears the focus ring
        await Assert.That(tree.FocusedVisualId).IsEqualTo(-1);
    }

    [Test]
    public async Task FocusRingIsDrawnAsABorder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.AlignItems(Align.Start).Padding(20).Gap(8);
            for (int i = 0; i < 3; i++)
            {
                ui.Box().Key(i).Size(200, 30).Fill(ColorF.White).OnClick(Msg.Toggle)
                    .Role(Role.Button).Label(i == 0 ? "First" : "Other");
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF row = host.Find("First", Role.Button).Bounds;
        int edgeX = (int)row.X + 1;
        int middleY = (int)(row.Y + row.Height / 2);
        string before = Describe(host.Capture().Pixel(edgeX, middleY));
        host.Key(Keys.Tab);
        host.Settle();

        // The row's own edge, white before, is the ring's blue once it has the focus; its middle stays white.
        RgbaImage image = host.Capture();
        Span<byte> edge = image.Pixel(edgeX, middleY);
        Span<byte> middle = image.Pixel((int)(row.X + row.Width / 2), middleY);
        string seen = $"edge {before} then {Describe(edge)}, middle {Describe(middle)}";
        bool edgeBlue = edge[2] > edge[0] + 80;
        bool middleWhite = middle[0] > 240 && middle[2] > 240;
        await Assert.That(edgeBlue).IsTrue().Because(seen);
        await Assert.That(middleWhite).IsTrue().Because(seen);
    }

    private static string Describe(Span<byte> pixel) => $"{pixel[0]},{pixel[1]},{pixel[2]}";

    [Test]
    public async Task ClipNestsInsideAnAncestorClip()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(100, 100).Clip().Begin())
        using (ui.Column().Key(1).Size(300, 50).Clip().Begin())
        {
            ui.Box().Key(1).Size(500, 500);
        }

        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1),
            leaf = tree.FindChild(inner, 1);
        sink.Compositor.TryGetPresented(leaf, 0, out _, out RectF clip);
        await Assert.That(clip).IsEqualTo(new RectF(0, 0, 100, 50));
    }

    [Test]
    public async Task AScrollerStuckToItsEndOpensThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new LogApp(),
            new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        RectF last = host.Find("Line 39").Bounds;
        await Assert.That(last.Bottom).IsLessThanOrEqualTo(201f);
        await Assert.That(last.Y).IsGreaterThanOrEqualTo(0f);
    }

    internal sealed class LogApp : UiApp<PickMsg>
    {
        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(
                key: 1,
                label: "Log",
                height: 200,
                fillWidth: true,
                scroll: ScrollMode.Vertical,
                stickToEnd: true))
            {
                for (int i = 0; i < 40; i++)
                {
                    ui.Text($"Line {i}", key: i, height: 20);
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    // A mouse user clicks Refund, the confirm opens, Escape shuts it: focus is back on Refund, and Tab goes on from it.
    [Test]
    public async Task AClickedButtonTakesTheFocusQuietlyAndTabGoesOnFromIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        var app = new SceneApp(ui =>
        {
            using (ui.Row().Key(1).Gap(8).Begin())
            {
                ui.Button(Msg.None, "Print").Key(1);
                ui.Button(Msg.Toggle, "Refund").Key(2);
                ui.Button(Msg.None, "Archive").Key(3);
            }

            if (open)
            {
                using (ui.Dialog().Key(2).OnDismiss(Msg.Toggle).Label("Refund order").Begin())
                {
                    ui.Button(Msg.Toggle, "Cancel").Key(1);
                }
            }
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                open = !open;
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Refund", Role.Button);
        host.Settle();
        await Assert.That(open).IsTrue();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(open).IsFalse();
        await Assert.That(host.Focused?.Name).IsEqualTo("Refund");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Archive");
    }

    [Test]
    public async Task FocusOnARemovedElementMovesToTheNearestThatStays()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int step = 0;
        var name = new TextEditor();
        var app = new SceneApp(ui =>
        {
            ui.Button(Msg.None, "Help").Key(1);
            using (ui.Column().Key(2).Gap(8).Label("Wizard").Begin())
            {
                ui.Text(step == 0 ? "Step one" : "Step two").Key(1);
                if (step == 0)
                {
                    using (ui.Row().Key(2).Begin())
                    {
                        ui.Button(Msg.Toggle, "Next").Key(1);
                    }
                }
                else
                {
                    ui.TextField(name, "Name").Key(3);
                    ui.Button(Msg.Toggle, "Back").Key(4);
                }
            }
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                step = 1 - step;
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Focus("Next", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(step).IsEqualTo(1);
        // Next went with its row; the wizard stayed, so focus is on its first control, not lost and not on Help.
        await Assert.That(host.Focused?.Name).IsEqualTo("Name");
    }

    // A touchpad's scroll down over a code block in a column that scrolls down moves the column, not the block's
    // line: a box that scrolls only sideways takes the sideways part and leaves the rest to the box around it,
    // and turns a plain wheel sideways only when nothing around it scrolls down (a row of tabs on a fixed page).
    [Test]
    [Arguments(0f)]
    [Arguments(3f)]
    public async Task AScrollDownOverACodeBlockScrollsWhatHoldsIt(float sideways)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Code = "int total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        var app = new SceneApp(ui =>
        {
            using (ui.Column(key: 1, fillWidth: true, height: 200, scroll: ScrollMode.Vertical, gap: 10))
            {
                for (int i = 0; i < 8; i++)
                {
                    ui.CodeBlock(Code, "cs", key: i + 1);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        ElementInfo line = Headless.TheLine(host, Code);
        host.Wheel(150, 30, dx: sideways, dy: 200);
        host.Settle();
        ElementInfo after = Headless.TheLine(host, Code);
        await Assert.That(after.Bounds.Y).IsLessThan(line.Bounds.Y - 100);
        await Assert.That(after.Bounds.X).IsGreaterThanOrEqualTo(line.Bounds.X - sideways - 1);
    }

    [Test]
    public async Task AButtonThatGoesWhenClickedLeavesItsNeighbourFocusedWithoutARing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PanelApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Fonts = fonts });
        host.Settle();

        // Focused from the keyboard, the button has its ring.
        host.Focus("Details", Role.Button);
        host.Settle();
        await Assert.That(Ringed(host, "Details")).IsTrue();

        host.Click("Diff", Role.Button);
        host.Settle();
        await Assert.That(app.Open).IsTrue();
        await Assert.That(host.Find("Details", Role.Button).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(Ringed(host, "Details")).IsFalse();
    }

    internal sealed class PanelApp : UiApp<PanelMsg>
    {
        public bool Open;

        protected override void Render(Ui<PanelMsg> ui)
        {
            using (ui.Row(key: 1, padding: 20, gap: 20))
            {
                ui.Button(new PanelMsg(false), "Details").Key(1);
                if (!Open)
                {
                    ui.Button(new PanelMsg(true), "Diff").Key(2);
                }
            }
        }

        protected override void Update(UiContext ui, PanelMsg message) => Open = message.Open;
    }

    // Any of the focus ring's blue in a band 3 px either side of the button's left edge.
    private static bool Ringed(HeadlessHost host, string name)
    {
        RectF button = host.Find(name, Role.Button).Bounds;
        RgbaImage shot = host.Capture();
        int middle = (int)(button.Y + button.Height / 2);
        for (int x = (int)button.X - 3; x <= (int)button.X + 3; x++)
        {
            Span<byte> pixel = shot.Pixel(x, middle);
            if (pixel[2] > pixel[0] + 80)
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task ABoxThatRingsFocusDrawsTheRingOfTheFieldInsideIt()
    {
        // A search box: an icon and a field in a row. The ring goes round the row, not tight round the field's text.
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Row().Key(1).Width(240).Padding(10, 0).Border(1, ColorF.White).RingsFocus().Begin())
        {
            ui.Box().Key(1).Size(16, 16);
            ui.TextField(new TextEditor(), "Search").Key(2).Grow().Border(0, ColorF.Transparent);
        }

        tree.Update(ui, 0);
        int row = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        tree.FocusNext(false, 0);
        await Assert.That(tree.FocusedVisualId).IsEqualTo(tree.FindChild(row, 2));
        await Assert.That(sink.LastBorderWidth.VisualId).IsEqualTo(row);
        await Assert.That(sink.LastBorderWidth.Value.X).IsGreaterThanOrEqualTo(2f);
    }

    public readonly record struct PanelMsg(bool Open);
}
