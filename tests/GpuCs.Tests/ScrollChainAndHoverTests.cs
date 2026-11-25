using GpuCs.Compositing;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Nested scroll chaining and hover refresh after render-side scrolling.</summary>
public class ScrollChainAndHoverTests
{
    internal static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        return (new ElementTree<Msg>(sink) { Shaper = new FakeShaper() }, new Ui<Msg>(), sink);
    }

    // Outer: 200 px tall, content 100 (inner) + 20 × 20 = 500 → max 300.
    // Inner: 100 px tall, content 10 × 20 = 200 → max 100.
    private static void RenderNested(Ui<Msg> ui)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            using (ui.Column().Key(1).Size(200, 100).Scroll().Begin())
            {
                for (int i = 0; i < 10; i++)
                {
                    ui.Box().Key(i).Height(20).Fill(ColorF.White);
                }
            }

            for (int i = 0; i < 20; i++)
            {
                ui.Box().Key(100 + i).Height(20).Fill(ColorF.White);
            }
        }
    }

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
    public async Task InnerScrollsToItsEndThenTheOuterTakesTheRest()
    {
        var (tree, ui, sink) = Make();
        RenderNested(ui);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        tree.Wheel(tree.FindChild(inner, 2), 0, 300, 0);
        double time = 0;
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, time).Y).IsEqualTo(100f);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, time).Y).IsEqualTo(200f);

        tree.Wheel(tree.FindChild(inner, 2), 0, 5000, time); // both clamp at their ends
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, time).Y).IsEqualTo(300f);
    }

    // A list at half a pixel whose rows just fit: its box snaps edge by edge, and so must what it holds, or the
    // whole-size rounding makes the content a pixel wider than the box and a bar appears that scrolls one pixel.
    [Test]
    [Arguments(0.5f, 100.5f)]
    [Arguments(1.5f, 100.5f)]
    [Arguments(0.25f, 100.5f)]
    [Arguments(0.5f, 99.5f)]
    public async Task ContentThatFitsAListAtHalfAPixelDoesNotScrollSideways(float left, float width)
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start).Padding(new Edges(left, 0, 0, 0));
        using (ui.Column().Key(1).Width(width).Height(100).Padding(4).Scroll(ScrollMode.Both).Begin())
        {
            for (int i = 0; i < 3; i++)
            {
                ui.Box().Key(i).Height(20).FillWidth().Fill(ColorF.White);
            }
        }

        tree.Update(ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        tree.Wheel(tree.FindChild(list, 0), 300, 0, 0);
        double time = 0;
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(list, time).X).IsEqualTo(0f);
    }

    [Test]
    public async Task OverscrollRubberBandsTheInnermostAndLeavesTheOuterAlone()
    {
        var (tree, ui, sink) = Make();
        RenderNested(ui);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        tree.Wheel(tree.FindChild(inner, 0), 0, -200, 0);
        double time = 0.05;
        sink.Compositor.Tick(time);
        sink.Compositor.BuildScene(new SceneT(), time);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, time).Y).IsLessThan(0f);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, time).Y).IsEqualTo(0f);
        Settle(sink.Compositor, ref time);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, time).Y).IsEqualTo(0f);
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task TextStaysWithItsBoxWhileItScrolls(float scale)
    {
        // Text snaps its baseline to device pixels. A box under a scroll offset part way through its spring was drawn
        // at a fraction of a pixel, so the two drifted apart by up to a pixel, most visibly in the bounce from
        // overscroll. Snapping the offset kept them together but stepped the whole page a pixel at a time as the bounce
        // came to rest; the offset is exact now and the text carried with it, so it keeps the same place in its box
        // throughout.
        var sink = new RecordingSink(new GlyphCache(new FakeRasterizer(), 256, 1024));
        sink.Compositor.Apply(CompositorCommand.Viewport((int)(400 * scale), (int)(300 * scale), scale, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 20; i++)
            {
                if (i == 15)
                {
                    ui.Text("ab").Key(i).Height(20).Fill(ColorF.White);
                }
                else
                {
                    ui.Box().Key(i).Height(20).Fill(ColorF.White);
                }
            }
        }

        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), row = tree.FindChild(outer, 15);
        tree.Wheel(row, 0, 1000, 0); // past the end: it overscrolls, then springs back
        var scene = new SceneT();
        int moving = 0;
        float last = float.NaN, low = float.MaxValue, high = float.MinValue;
        for (double time = 0.004; time < 1.5; time += 1.0 / 240)
        {
            sink.Compositor.Tick(time);
            sink.Compositor.BuildScene(scene, time);
            sink.Compositor.TryGetPresented(row, time, out RectF rowBounds, out _);
            float glyph = float.NaN;
            foreach (ref readonly QuadPrimitive quad in scene.Quads)
            {
                if (quad.Kind == QuadPrimitive.KindGlyph)
                {
                    glyph = quad.Bounds.Y;
                    break;
                }
            }

            if (float.IsNaN(glyph))
            {
                continue; // scrolled out of view
            }

            float inBox = (glyph - rowBounds.Y) * scale;
            (low, high) = (MathF.Min(low, inBox), MathF.Max(high, inBox));
            if (rowBounds.Y != last)
            {
                moving++;
            }

            last = rowBounds.Y;
        }

        await Assert.That(moving).IsGreaterThan(20);
        await Assert.That(high - low).IsLessThan(0.01f); // device px
    }

    [Test]
    public async Task ARoundedBoxThatSpringsPastZeroWidthDrawsWithoutThrowing()
    {
        // A slider's fill on a bouncy spring overshot below zero width; clamping its corner radius to half of
        // that threw on the render thread and closed the app.
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        using (ui.Box().Key(1).Absolute(100, 100).Size(40, 20).Radius(10).Clip().Fill(ColorF.White).Begin())
        {
            ui.Box().Key(1).Size(10, 10).Fill(ColorF.Black);
        }

        tree.Update(ui, 0);
        int fill = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        sink.Compositor.Apply(CompositorCommand.Animate(fill, VisualProperty.Bounds,
            new System.Numerics.Vector4(100, 100, 0, 20), new GpuCs.Motion.SpringSpec(0.3, 0.7), 0));
        var scene = new SceneT();
        float least = float.MaxValue;
        for (double time = 0; time < 0.6; time += 1.0 / 240)
        {
            sink.Compositor.Tick(time);
            sink.Compositor.BuildScene(scene, time);
            sink.Compositor.TryGetBounds(fill, time, out RectF bounds);
            least = MathF.Min(least, bounds.Width);
        }

        await Assert.That(least).IsLessThan(0f);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task FirstHoverAndPressAllocateNothing()
    {
        // Regression: hover/press lookups used a static lambda whose delegate is created on first use.
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        ui.Box().Key(1).Size(100, 100).HoverFill(ColorF.White).OnClick(Msg.Toggle);
        tree.Update(ui, 0);
        int box = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        tree.PointerMove(box, 1);
        tree.PointerDown(box, 1);
        tree.PointerUp(box, 1, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(box);
    }

    [Test]
    public async Task ScrollingBumpsScrollVersionAndHoverFollowsTheRowUnderThePointer()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
        {
            for (int i = 0; i < 100; i++)
            {
                ui.Box().Key(i).Height(20).HoverFill(ColorF.White);
            }
        }

        tree.Update(ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        Compositor compositor = sink.Compositor;
        var snapshot = new PresentationSnapshot();
        double time = 0;
        Settle(compositor, ref time);
        compositor.WriteSnapshot(snapshot, time);
        tree.PointerMove(snapshot.HitTest(10, 5), time);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(tree.FindChild(list, 0));
        int version = compositor.ScrollVersion;

        Settle(compositor, ref time); // idle: no scroll, no version change
        await Assert.That(compositor.ScrollVersion).IsEqualTo(version);

        tree.Wheel(tree.FindChild(list, 0), 0, 100, time);
        Settle(compositor, ref time);
        await Assert.That(compositor.ScrollVersion).IsGreaterThan(version);
        // What UiApp does on PresentationChanged: hit-test the last pointer position again.
        compositor.WriteSnapshot(snapshot, time);
        tree.PointerMove(snapshot.HitTest(10, 5), time);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(tree.FindChild(list, 5));
    }
}
