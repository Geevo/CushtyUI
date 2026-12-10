using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Overlay scrollbars (drawn by the compositor, dragged from the app) and scrolling keys.</summary>
public class ScrollbarTests
{
    private const float RowHeight = 40, ListHeight = 400;
    private const int Rows = 1000; // content 40,000 px: max offset 39,600

    [Test]
    public async Task ThumbGeometryFollowsTheOffsetAndInverts()
    {
        var rect = new RectF(10, 20, 100, 400);
        var extent = new Vector2(100, 4000);
        Scrollbars.Track(rect, extent, 6, 1, out RectF track);
        await Assert.That(track)
            .IsEqualTo(new RectF(110 - 6 - Scrollbars.Inset, 20 + Scrollbars.Inset, 6, 400 - 2 * Scrollbars.Inset));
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

    private static void Pass(ElementTree<Msg> tree, Ui<Msg> ui, double time)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            ui.Reset(400, 600);
            using (var list = ui.Column().Id(1).Height(ListHeight).Virtualize(Rows, RowHeight).Scrollbars())
            {
                VirtualWindow rows = list.RowsOnScreen;
                for (int i = rows.First; i < rows.End; i++)
                {
                    ui.Text("Row").Id(i).HoverFill(ColorF.Black);
                }
            }

            tree.Update(ui, time);
            if (!tree.VirtualWindowsStale)
            {
                break;
            }
        }
    }

    private static PresentationSnapshot Settle(RecordingSink sink, ref double time, SceneT? scene = null)
    {
        Compositor compositor = sink.Compositor;
        scene ??= new SceneT();
        for (int i = 0; i < 2000 && (compositor.Tick(time) || i < 2); i++)
        {
            compositor.BuildScene(scene, time);
            time += 1 / 240.0;
        }

        compositor.BuildScene(scene, time);
        var snapshot = new PresentationSnapshot();
        compositor.WriteSnapshot(snapshot, time);
        return snapshot;
    }

    private static float OffsetY(RecordingSink sink, int list, double time) =>
        sink.Compositor.GetScrollOffset(list, time).Y;

    [Test]
    public async Task TheCompositorDrawsTheThumbWhereTheOffsetIs()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        var scene = new SceneT();
        Settle(sink, ref time, scene);
        RectF rect = tree.LayoutRect(list);
        await Assert.That(FindThumb(scene, rect, 0)).IsTrue();

        sink.Send(CompositorCommand.ScrollTo(list, float.NaN, 19_800, ScrollToMode.Snap, time)); // halfway
        Settle(sink, ref time, scene);
        await Assert.That(FindThumb(scene, rect, 19_800)).IsTrue();
    }

    private static bool FindThumb(SceneT scene, RectF rect, double offset)
    {
        Scrollbars.Thumb(rect, new Vector2(rect.Width, Rows * (RowHeight + 0)), 6, 1, offset, out RectF expected);
        foreach (var quad in scene.Quads)
        {
            if (Math.Abs(quad.Bounds.X - expected.X) < 0.01f
                && Math.Abs(quad.Bounds.Y - expected.Y) < 0.01f
                && Math.Abs(quad.Bounds.W - expected.Height) < 0.01f)
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task DraggingTheThumbScrollsWithoutReRendering()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        PresentationSnapshot snap = Settle(sink, ref time);
        RectF rect = tree.LayoutRect(list);
        var extent = new Vector2(rect.Width, Rows * RowHeight);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + 10;
        int hit = snap.HitTest(x, y); // a row: the bar overlays content
        await Assert.That(hit).IsNotEqualTo(list);

        await Assert.That(tree.ScrollbarPointerDown(hit, x, y, snap, time)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsTrue();
        await Assert.That(tree.ScrollbarPointerMove(x + 30, y + 100, time)).IsTrue(); // sideways drift doesn't matter
        Settle(sink, ref time);
        double expected = Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + 100);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo((float)expected).Within(0.01f); // snapped: no lag
        await Assert.That(tree.ScrollbarPointerUp(time)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsFalse();
        await Assert.That(tree.PressedVisualId).IsEqualTo(-1); // the row under the bar was never pressed

        // The window moved far: the app re-renders its rows once.
        PresentationSnapshot after = Settle(sink, ref time);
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
        using (ui.Column().Id(1).Size(200, 200).Scroll().Scrollbars())
        {
            using (ui.Column().Id(1).Size(200, 400).Scroll().Scrollbars())
            {
                ui.Box().Id(1).Height(20).FillWidth().Fill(ColorF.White);
            }

            ui.Box().Id(2).Height(200).FillWidth().Fill(ColorF.White);
        }

        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        double time = 0;
        tree.Wheel(tree.FindChild(inner, 1), 0, 200, time); // the inner one can't scroll: the outer takes it
        PresentationSnapshot snap = Settle(sink, ref time);
        await Assert.That(OffsetY(sink, outer, time)).IsEqualTo(200f);

        RectF rect = tree.LayoutRect(outer);
        Scrollbars.Thumb(rect, new Vector2(200, 600), 6, 1, 200, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + thumb.Height / 2;
        int hit = snap.HitTest(x, y);
        await Assert.That(hit == inner || tree.FindChild(inner, 1) == hit).IsTrue(); // inside the inner scroller
        await Assert.That(tree.ScrollbarPointerDown(hit, x, y, snap, time)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsTrue();
        tree.ScrollbarPointerUp(time);
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, outer, time)).IsEqualTo(200f);
    }

    [Test]
    public async Task ClickingTheTrackPagesTowardsThePointer()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        PresentationSnapshot snap = Settle(sink, ref time);
        RectF rect = tree.LayoutRect(list);
        Scrollbars.Track(rect, new Vector2(rect.Width, Rows * RowHeight), 6, 1, out RectF track);
        float x = track.X + 3, y = track.Bottom - 5;
        await Assert.That(tree.ScrollbarPointerDown(snap.HitTest(x, y), x, y, snap, time)).IsTrue();
        await Assert.That(tree.DraggingScrollbar).IsFalse();
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time))
            .IsEqualTo(ListHeight * ElementTree<Msg>.PageFraction)
            .Within(0.06f);
    }

    [Test]
    public async Task PageHomeEndAndArrowKeysScroll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        Settle(sink, ref time);
        float max = Rows * RowHeight - ListHeight;

        await Assert.That(tree.ScrollKey(Keys.PageDown, -1, time)).IsTrue(); // no focus, no pointer: the first scroller
        tree.ScrollKey(Keys.PageDown, -1, time);                              // a second press adds to the target
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time))
            .IsEqualTo(2 * ListHeight * ElementTree<Msg>.PageFraction)
            .Within(0.06f);

        tree.ScrollKey(Keys.End, -1, time);
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo(max).Within(0.06f);
        tree.ScrollKey(Keys.PageDown, -1, time); // at the end: clamped, no overscroll
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo(max).Within(0.06f);

        tree.ScrollKey(Keys.Up, -1, time);
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo(max - ElementTree<Msg>.LineStep).Within(0.06f);

        tree.ScrollKey(Keys.Home, -1, time);
        Settle(sink, ref time);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo(0f).Within(0.06f);

        await Assert.That(tree.ScrollKey('a', -1, time)).IsFalse();
    }

    [Test]
    public async Task AFastThumbDragRendersTheNewRowsInTheSameBatchAsTheScroll()
    {
        var (tree, ui, sink) = Make();
        Pass(tree, ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        double time = 0;
        PresentationSnapshot before = Settle(sink, ref time);
        RectF rect = tree.LayoutRect(list);
        var extent = new Vector2(rect.Width, Rows * RowHeight);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        float x = thumb.X + 3, y = thumb.Y + 5;
        tree.ScrollbarPointerDown(before.HitTest(x, y), x, y, before, time);

        // One pointer move jumps the thumb halfway down: hundreds of pages in one event.
        tree.ScrollbarPointerMove(x, y + (rect.Height - thumb.Height) / 2, time);
        // The app knows the new offset before the compositor presents it: no snapshot round trip.
        await Assert.That(tree.VirtualWindowsStale).IsTrue();
        Pass(tree, ui, time); // what UiApp does in the same event, before the batch is committed
        float offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + (rect.Height - thumb.Height) / 2);
        VirtualWindow rows = tree.RealisedRows(list);
        await Assert.That(rows.First).IsLessThanOrEqualTo((int)(offset / RowHeight));
        await Assert.That(rows.End).IsGreaterThanOrEqualTo((int)MathF.Ceiling((offset + ListHeight) / RowHeight));

        // A snapshot presented before the drag must not pull the window back while the thumb is held.
        tree.SyncScrollOffsets(before);
        await Assert.That(tree.VirtualWindowsStale).IsFalse();

        // The first frame after the batch already shows rows across the viewport.
        var scene = new SceneT();
        sink.Compositor.Tick(time);
        sink.Compositor.BuildScene(scene, time);
        var frame = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(frame, time);
        await Assert.That(OffsetY(sink, list, time)).IsEqualTo(offset).Within(0.01f);
        for (float dy = 5; dy < ListHeight; dy += RowHeight)
        {
            await Assert.That(frame.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);
        }

        tree.ScrollbarPointerUp(time);
    }

    [Test]
    public async Task ThumbMovesRenderAtMostOncePerPresentedFrameWithTheirRows()
    {
        var host = new Host();
        var app = new ListApp();
        app.OnStart(host.Ui);
        host.Frame();
        host.Frame();
        int list = app.AppTree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        RectF rect = app.AppTree.LayoutRect(list);
        var extent = new Vector2(rect.Width, ManyRows * RowHeight);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        Scrollbars.Track(rect, extent, 6, 1, out RectF track);
        float x = thumb.X + 3, y = thumb.Y + 5;

        app.OnEvent(host.Ui, new PlatformEvent
        {
            Kind = PlatformEventKind.PointerDown,
            Button = PointerButton.Left,
            X = x,
            Y = y,
            Clicks = 1,
        });
        app.OnEventsHandled(host.Ui);
        host.Frame();
        await Assert.That(app.AppTree.DraggingScrollbar).IsTrue();

        // A 1000 Hz mouse: eight moves arrive in one batch, each hundreds of pages from the last.
        int renders = app.RenderStats.RenderCount;
        float travel = track.Height - thumb.Height;
        for (int move = 1; move <= 8; move++)
        {
            app.OnEvent(host.Ui, new PlatformEvent
            {
                Kind = PlatformEventKind.PointerMove,
                X = x,
                Y = y + travel * move / 16,
            });
        }

        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);  // not once per move
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1); // once, for the last position
        await Assert.That(host.Queue.Count).IsLessThan(host.Queue.Capacity / 4);

        // More moves before anything new was presented: nothing is sent; the app asks for a wake-up.
        renders = app.RenderStats.RenderCount;
        int queued = host.Queue.Count;
        for (int move = 9; move <= 12; move++)
        {
            app.OnEvent(host.Ui, new PlatformEvent
            {
                Kind = PlatformEventKind.PointerMove,
                X = x,
                Y = y + travel * move / 16,
            });
        }

        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);
        await Assert.That(host.Queue.Count).IsEqualTo(queued);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();

        // The first frame after the batch shows the new offset with rows across the viewport.
        host.Frame();
        float offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + travel / 2);
        await Assert.That(host.Compositor.GetScrollOffset(list, host.Clock.Now).Y).IsEqualTo(offset).Within(0.5f);
        for (float dy = 5; dy < ListHeight; dy += RowHeight)
        {
            await Assert.That(host.Snapshot.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);
        }

        // After the next present (the wake-up), the latest position goes out with its rows.
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        host.Frame();
        offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + travel * 12 / 16);
        await Assert.That(host.Compositor.GetScrollOffset(list, host.Clock.Now).Y).IsEqualTo(offset).Within(0.5f);
        for (float dy = 5; dy < ListHeight; dy += RowHeight)
        {
            await Assert.That(host.Snapshot.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);
        }

        app.OnEvent(host.Ui, new PlatformEvent
        {
            Kind = PlatformEventKind.PointerUp,
            Button = PointerButton.Left,
            X = x,
            Y = y + travel * 12 / 16,
            Clicks = 1,
        });
        app.OnEventsHandled(host.Ui);
        host.Frame();
        await Assert.That(app.AppTree.DraggingScrollbar).IsFalse();
    }

    private sealed class ListApp : ComponentApp<Msg>
    {
        public ElementTree<Msg> AppTree => Tree;
        protected override void Render()
        {
            using var list = Column().Id(2).Height(ListHeight).Virtualize(ManyRows, RowHeight).Scrollbars();
            VirtualWindow rows = list.RowsOnScreen;
            for (int i = rows.First; i < rows.End; i++)
            {
                Text("Row").Id(i).HoverFill(ColorF.Black);
            }
        }
        protected override void Update(UiContext ui, Msg message) { }
    }

    private sealed class Host
    {
        public readonly CommandQueue Queue = new();
        public readonly PresentationSnapshot Snapshot = new();
        public readonly ManualAnimationClock Clock = new();
        public readonly Compositor Compositor = new();
        public readonly SceneT Scene = new();
        public readonly UiContext Ui;
        public Host()
        {
            Ui = new UiContext(Queue, Snapshot, Clock) { Shaper = new FakeShaper(), Width = 400, Height = 600 };
            Compositor.Apply(CompositorCommand.Viewport(400, 600, 1, 0));
        }

        /// <summary>One render-thread frame: apply what was committed, then present.</summary>
        public void Frame()
        {
            Queue.Commit();
            while (Queue.TryDequeue(out CompositorCommand command))
            {
                Compositor.Apply(command);
            }

            Compositor.Tick(Clock.Now);
            Compositor.BuildScene(Scene, Clock.Now);
            Compositor.WriteSnapshot(Snapshot, Clock.Now);
            Clock.Advance(1 / 240.0);
        }
    }

    private const int ManyRows = 100_000;

}
