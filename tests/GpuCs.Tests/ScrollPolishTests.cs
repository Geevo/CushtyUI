using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>overlay scrollbars (drawn by the compositor, dragged from the app) and scrolling keys.</summary>
public class ScrollPolishTests
{
    private const float Row = 40, ListHeight = 400;
    private const int Rows = 1000; // content 40,000 px: max offset 39,600

    [Test]
    public async Task ThumbGeometryFollowsTheOffsetAndInverts()
    {
        var rect = new RectF(10, 20, 100, 400);
        var extent = new Vector2(100, 4000);
        Scrollbars.Track(rect, extent, 6, 1, out RectF track);
        await Assert.That(track).IsEqualTo(new RectF(110 - 6 - Scrollbars.Inset, 20 + Scrollbars.Inset, 6, 400 - 2 * Scrollbars.Inset));
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF top);
        Scrollbars.Thumb(rect, extent, 6, 1, 3600, out RectF bottom);
        await Assert.That(top.Y).IsEqualTo(track.Y);
        await Assert.That(top.Height).IsEqualTo(track.Height * 0.1f).Within(0.001f); // view / content
        await Assert.That(bottom.Bottom).IsEqualTo(track.Bottom).Within(0.001f);
        Scrollbars.Thumb(rect, extent, 6, 1, 1234, out RectF mid);
        await Assert.That(Scrollbars.OffsetForThumb(rect, extent, 6, 1, mid.Y)).IsEqualTo(1234).Within(0.01);
        // No horizontal overflow: no horizontal bar.
        await Assert.That(Scrollbars.Track(rect, extent, 6, 0, out _)).IsFalse();
        // Huge content: the thumb keeps a grabbable minimum.
        Scrollbars.Thumb(rect, new Vector2(100, 4_000_000), 6, 1, 0, out RectF tiny);
        await Assert.That(tiny.Height).IsEqualTo(Scrollbars.MinThumb);
    }

    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        tree.Attach(ui);
        return (tree, ui, sink);
    }

    private static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, double t)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            ui.Reset(400, 600);
            using (var rows = ui.Column().Key(1).Height(ListHeight).Virtualize(Rows, Row).Scrollbars().Begin())
                for (int i = rows.First; i < rows.End; i++)
                    ui.Text("Row").Key(i).HoverFill(ColorF.Black);
            tree.Update(ui, t);
            if (!tree.VirtualWindowsStale) break;
        }
    }

    private static PresentationSnapshot Settle(RecordingSink sink, ref double t, SceneT? scene = null)
    {
        Compositor c = sink.Compositor;
        scene ??= new SceneT();
        for (int i = 0; i < 2000 && (c.Tick(t) || i < 2); i++)
        {
            c.BuildScene(scene, t);
            t += 1 / 240.0;
        }
        c.BuildScene(scene, t);
        var snapshot = new PresentationSnapshot();
        c.WriteSnapshot(snapshot, t);
        return snapshot;
    }

    private static float OffsetY(RecordingSink sink, int list, double t) => sink.Compositor.GetScrollOffset(list, t).Y;

    [Test]
    public async Task TheCompositorDrawsTheThumbWhereTheOffsetIs()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        var scene = new SceneT();
        Settle(sink, ref t, scene);
        RectF rect = tree.LayoutRect(list);
        await Assert.That(FindThumb(scene, rect, 0)).IsTrue();

        sink.Send(CompositorCommand.ScrollTo(list, float.NaN, 19_800, ScrollToMode.Snap, t)); // halfway
        Settle(sink, ref t, scene);
        await Assert.That(FindThumb(scene, rect, 19_800)).IsTrue();
    }

    private static bool FindThumb(SceneT scene, RectF rect, double offset)
    {
        Scrollbars.Thumb(rect, new Vector2(rect.Width, Rows * (Row + 0) ), 6, 1, offset, out RectF expected);
        foreach (var q in scene.Quads)
            if (Math.Abs(q.Bounds.X - expected.X) < 0.01f && Math.Abs(q.Bounds.Y - expected.Y) < 0.01f && Math.Abs(q.Bounds.W - expected.Height) < 0.01f)
                return true;
        return false;
    }

    [Test]
    public async Task DraggingTheThumbScrollsWithoutReRendering()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        PresentationSnapshot snap = Settle(sink, ref t);
        RectF rect = tree.LayoutRect(list);
        var extent = new Vector2(rect.Width, Rows * Row);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + 10;
        int hit = snap.HitTest(x, y); // a row: the bar overlays content
        await Assert.That(hit).IsNotEqualTo(list);

        await Assert.That(tree.ScrollbarPointerDown(hit, x, y, snap, t)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsTrue();
        await Assert.That(tree.ScrollbarPointerMove(x + 30, y + 100, t)).IsTrue(); // sideways drift doesn't matter
        Settle(sink, ref t);
        double expected = Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + 100);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo((float)expected).Within(0.01f); // snapped: no lag
        await Assert.That(tree.ScrollbarPointerUp(t)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsFalse();
        await Assert.That(tree.PressedVisualId).IsEqualTo(-1); // the row under the bar was never pressed

        // The window moved far: the app re-renders its rows once.
        PresentationSnapshot after = Settle(sink, ref t);
        tree.SyncScrollOffsets(after);
        await Assert.That(tree.VirtualWindowsStale).IsTrue();
    }

    // The press is on the outer list's thumb but inside an inner scroller that has nothing to scroll and shows no bar.
    // The inner one took the press as the innermost scroller and did nothing with it.
    [Test]
    public async Task TheThumbOfAScrolledListTakesAPressOverAnInnerScroller()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 600);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Scrollbars().Begin())
        {
            using (ui.Column().Key(1).Size(200, 400).Scroll().Scrollbars().Begin())
                ui.Box().Key(1).Height(20).FillWidth().Fill(ColorF.White);
            ui.Box().Key(2).Height(200).FillWidth().Fill(ColorF.White);
        }
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        double t = 0;
        tree.Wheel(tree.FindChild(inner, 1), 0, 200, t); // the inner one can't scroll: the outer takes it
        PresentationSnapshot snap = Settle(sink, ref t);
        await Assert.That(OffsetY(sink, outer, t)).IsEqualTo(200f);

        RectF rect = tree.LayoutRect(outer);
        Scrollbars.Thumb(rect, new Vector2(200, 600), 6, 1, 200, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + thumb.Height / 2;
        int hit = snap.HitTest(x, y);
        await Assert.That(hit == inner || tree.FindChild(inner, 1) == hit).IsTrue(); // inside the inner scroller
        await Assert.That(tree.ScrollbarPointerDown(hit, x, y, snap, t)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsTrue();
        tree.ScrollbarPointerUp(t);
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, outer, t)).IsEqualTo(200f);
    }

    [Test]
    public async Task ClickingTheTrackPagesTowardsThePointer()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        PresentationSnapshot snap = Settle(sink, ref t);
        RectF rect = tree.LayoutRect(list);
        Scrollbars.Track(rect, new Vector2(rect.Width, Rows * Row), 6, 1, out RectF track);
        float x = track.X + 3, y = track.Bottom - 5;
        await Assert.That(tree.ScrollbarPointerDown(snap.HitTest(x, y), x, y, snap, t)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsFalse();
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(ListHeight * ElementTree<Msg>.PageFraction).Within(0.06f);
    }

    [Test]
    public async Task PageHomeEndAndArrowKeysScroll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        Settle(sink, ref t);
        float max = Rows * Row - ListHeight;

        await Assert.That(tree.ScrollKey(Keys.PageDown, -1, t)).IsTrue(); // no focus, no pointer: the first scroller
        tree.ScrollKey(Keys.PageDown, -1, t);                              // a second press adds to the target
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(2 * ListHeight * ElementTree<Msg>.PageFraction).Within(0.06f);

        tree.ScrollKey(Keys.End, -1, t);
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(max).Within(0.06f);
        tree.ScrollKey(Keys.PageDown, -1, t); // at the end: clamped, no overscroll
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(max).Within(0.06f);

        tree.ScrollKey(Keys.Up, -1, t);
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(max - ElementTree<Msg>.LineStep).Within(0.06f);

        tree.ScrollKey(Keys.Home, -1, t);
        Settle(sink, ref t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(0f).Within(0.06f);

        await Assert.That(tree.ScrollKey('a', -1, t)).IsFalse();
    }

    [Test]
    public async Task AFastThumbDragRendersTheNewRowsInTheSameBatchAsTheScroll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        PresentationSnapshot before = Settle(sink, ref t);
        RectF rect = tree.LayoutRect(list);
        var extent = new Vector2(rect.Width, Rows * Row);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + 5;
        tree.ScrollbarPointerDown(before.HitTest(x, y), x, y, before, t);

        // One pointer move jumps the thumb halfway down: hundreds of pages in one event.
        tree.ScrollbarPointerMove(x, y + (rect.Height - thumb.Height) / 2, t);
        // The app knows the new offset before the compositor presents it: no snapshot round trip.
        await Assert.That(tree.VirtualWindowsStale).IsTrue();
        Pass(tree, ui, t); // what UiApp does in the same event, before the batch is committed
        float offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + (rect.Height - thumb.Height) / 2);
        VirtualWindow rows = tree.RealisedRows(list);
        await Assert.That(rows.First).IsLessThanOrEqualTo((int)(offset / Row));
        await Assert.That(rows.End).IsGreaterThanOrEqualTo((int)MathF.Ceiling((offset + ListHeight) / Row));

        // A snapshot presented before the drag must not pull the window back while the thumb is held.
        tree.SyncScrollOffsets(before);
        await Assert.That(tree.VirtualWindowsStale).IsFalse();

        // The first frame after the batch already shows rows across the viewport.
        var scene = new SceneT();
        sink.Compositor.Tick(t);
        sink.Compositor.BuildScene(scene, t);
        var frame = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(frame, t);
        await Assert.That(OffsetY(sink, list, t)).IsEqualTo(offset).Within(0.01f);
        for (float dy = 5; dy < ListHeight; dy += Row)
            await Assert.That(frame.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);
        tree.ScrollbarPointerUp(t);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task DraggingAllocatesNothing()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double t = 0;
        PresentationSnapshot snap = Settle(sink, ref t);
        Scrollbars.Thumb(tree.LayoutRect(list), new Vector2(400, Rows * Row), 6, 1, 0, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + 5;
        var scene = new SceneT();
        // Warm-up drag.
        tree.ScrollbarPointerDown(snap.HitTest(x, y), x, y, snap, t);
        for (int i = 0; i < 10; i++) { tree.ScrollbarPointerMove(x, y + i, t); sink.Compositor.Tick(t); sink.Compositor.BuildScene(scene, t); t += 0.004; }
        tree.ScrollbarPointerUp(t);
        snap = Settle(sink, ref t, scene);
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            tree.ScrollbarPointerDown(snap.HitTest(x, y), x, y, snap, t);
            for (int i = 0; i < 50; i++)
            {
                tree.ScrollbarPointerMove(x, y + i * 0.5f, t);
                sink.Compositor.Tick(t);
                sink.Compositor.BuildScene(scene, t);
                t += 0.004;
            }
            tree.ScrollbarPointerUp(t);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        await Allocations.AssertNone(allocated);
    }
}
