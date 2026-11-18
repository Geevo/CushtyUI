using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>
/// A real UiApp driven the way DesktopHost drives it: events, then OnEventsHandled, then the batch is
/// committed and the render thread applies it.
/// </summary>
public class DragBatchTests
{
    private const float Row = 40, ListHeight = 400;
    private const int Rows = 100_000;

    private sealed class ListApp : UiApp<Msg>
    {
        public ElementTree<Msg> T => Tree;
        protected override void Render(Ui<Msg> ui)
        {
            using var rows = ui.Column().Key(2).Height(ListHeight).Virtualize(Rows, Row).Scrollbars().Begin();
            for (int i = rows.First; i < rows.End; i++) ui.Text("Row").Key(i).HoverFill(ColorF.Black);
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
            while (Queue.TryDequeue(out CompositorCommand c)) Compositor.Apply(c);
            Compositor.Tick(Clock.Now);
            Compositor.BuildScene(Scene, Clock.Now);
            Compositor.WriteSnapshot(Snapshot, Clock.Now);
            Clock.Advance(1 / 240.0);
        }
    }

    [Test]
    public async Task ThumbMovesRenderAtMostOncePerPresentedFrameWithTheirRows()
    {
        var host = new Host();
        var app = new ListApp();
        app.OnStart(host.Ui);
        host.Frame();
        host.Frame();
        int list = app.T.FindChild(ElementTree<Msg>.RootVisualId, 2);
        RectF rect = app.T.LayoutRect(list);
        var extent = new Vector2(rect.Width, Rows * Row);
        Scrollbars.Thumb(rect, extent, 6, 1, 0, out RectF thumb);
        Scrollbars.Track(rect, extent, 6, 1, out RectF track);
        float x = thumb.X + 3, y = thumb.Y + 5;

        app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerDown, Button = PointerButton.Left, X = x, Y = y, Clicks = 1 });
        app.OnEventsHandled(host.Ui);
        host.Frame();
        await Assert.That(app.T.DraggingScrollbar).IsTrue();

        // A 1000 Hz mouse: eight moves arrive in one batch, each hundreds of pages from the last.
        int renders = app.RenderStats.RenderCount;
        float travel = track.Height - thumb.Height;
        for (int k = 1; k <= 8; k++)
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y + travel * k / 16 });
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);  // not once per move
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1); // once, for the last position
        await Assert.That(host.Queue.Count).IsLessThan(host.Queue.Capacity / 4);

        // More moves before anything new was presented: nothing is sent; the app asks for a wake-up.
        renders = app.RenderStats.RenderCount;
        int queued = host.Queue.Count;
        for (int k = 9; k <= 12; k++)
            app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = x, Y = y + travel * k / 16 });
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);
        await Assert.That(host.Queue.Count).IsEqualTo(queued);
        await Assert.That(host.Snapshot.TakeWakeRequest()).IsTrue();

        // The first frame after the batch shows the new offset with rows across the viewport.
        host.Frame();
        float offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + travel / 2);
        await Assert.That(host.Compositor.GetScrollOffset(list, host.Clock.Now).Y).IsEqualTo(offset).Within(0.5f);
        for (float dy = 5; dy < ListHeight; dy += Row)
            await Assert.That(host.Snapshot.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);

        // After the next present (the wake-up), the latest position goes out with its rows.
        app.OnEventsHandled(host.Ui);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders + 1);
        host.Frame();
        offset = (float)Scrollbars.OffsetForThumb(rect, extent, 6, 1, thumb.Y + travel * 12 / 16);
        await Assert.That(host.Compositor.GetScrollOffset(list, host.Clock.Now).Y).IsEqualTo(offset).Within(0.5f);
        for (float dy = 5; dy < ListHeight; dy += Row)
            await Assert.That(host.Snapshot.HitTest(rect.X + 20, rect.Y + dy)).IsNotEqualTo(list);

        app.OnEvent(host.Ui, new PlatformEvent { Kind = PlatformEventKind.PointerUp, Button = PointerButton.Left, X = x, Y = y + travel * 12 / 16, Clicks = 1 });
        app.OnEventsHandled(host.Ui);
        host.Frame();
        await Assert.That(app.T.DraggingScrollbar).IsFalse();
    }

    [Test]
    public async Task ADrainStopsAtTheCommitPointItStartedFrom()
    {
        using var q = new CommandQueue(64);
        for (int i = 0; i < 10; i++) q.Enqueue(CompositorCommand.Create(i + 1, 0));
        q.Commit();
        long limit = q.DrainLimit();
        int applied = 0;
        while (q.TryDequeue(limit, out _))
        {
            // The producer commits another batch mid-drain (faster than the consumer applies).
            if (applied++ == 3) { for (int i = 0; i < 10; i++) q.Enqueue(CompositorCommand.Create(100 + i, 0)); q.Commit(); }
        }
        await Assert.That(applied).IsEqualTo(10);    // not 20: the new batch waits for the next frame
        await Assert.That(q.AtCommitPoint).IsTrue();  // safe to present now
        await Assert.That(q.InsideBatch).IsTrue();    // the old rule would have held the frame back
        limit = q.DrainLimit();
        while (q.TryDequeue(limit, out _)) applied++;
        await Assert.That(applied).IsEqualTo(20);
        await Assert.That(q.AtCommitPoint).IsTrue();
    }
}
