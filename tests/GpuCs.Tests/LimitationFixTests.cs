using GpuCs.Compositing;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Wrapping follows the arranged width (FakeShaper: 5 px per char at size 10, 10 px lines).</summary>
public class LayoutWrapTests
{
    private const string Words = "aaaa bbbb cccc dddd"; // 95 px unwrapped

    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink, FakeShaper Shaper) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        var shaper = new FakeShaper();
        return (new ElementTree<Msg>(sink) { Shaper = shaper }, new Ui<Msg>(), sink, shaper);
    }

    private static int Child(ElementTree<Msg> tree, int parent, int key) => tree.FindChild(parent, key);

    [Test]
    public async Task TextInAStretchedColumnWrapsAtTheColumnWidth()
    {
        var (tree, ui, _, _) = Make();
        void Render(float width)
        {
            ui.Reset(400, 300);
            ui.Root.AlignItems(Align.Start);
            using (ui.Column().Key(1).Width(width).Begin())
                ui.Text(Words).Key(1).FontSize(10).Wrap();
        }
        Render(60);
        tree.Update(ui, 0);
        int column = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, column, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);   // "aaaa bbbb" / "cccc dddd"
        await Assert.That(tree.LayoutRect(text).Height).IsEqualTo(20f);
        await Assert.That(tree.LayoutRect(column).Height).IsEqualTo(20f);      // the parent grew with it

        Render(200);
        tree.Update(ui, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        await Assert.That(tree.LayoutRect(column).Height).IsEqualTo(10f);
    }

    [Test]
    public async Task WindowResizeRewrapsWithoutReshaping()
    {
        var (tree, ui, _, shaper) = Make();
        void Render(float width) { ui.Reset(width, 300); ui.Text(Words).Key(1).FontSize(10).Wrap(); }
        Render(400);
        tree.Update(ui, 0);
        int text = Child(tree, ElementTree<Msg>.RootVisualId, 1);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        int shapes = shaper.ShapeCalls;

        Render(30); // 6 chars per line
        tree.Update(ui, 1, animate: false);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(4);
        await Assert.That(tree.LayoutRect(text).Height).IsEqualTo(40f);

        Render(400);
        tree.Update(ui, 2, animate: false);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(1);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(shapes); // re-broken, never re-shaped
    }

    [Test]
    public async Task WrappingTextShrinksBesideFixedSiblingsInARow()
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Row().Key(1).Width(Length.Fill()).AlignItems(Align.Start).Begin())
        {
            ui.Box().Key(1).Size(300, 10);
            ui.Text("aaaa bbbb cccc dddd eeee ffff gggg hhhh").Key(2).FontSize(10).Wrap(); // 195 px
        }
        tree.Update(ui, 0);
        int row = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, row, 2);
        await Assert.That(tree.LayoutRect(text).Width).IsEqualTo(100f);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);   // four words (20 chars) per 100 px line
        await Assert.That(tree.LayoutRect(row).Height).IsEqualTo(20f);
    }

    [Test]
    public async Task UnstretchedWrappingTextFitsItsColumn()
    {
        var (tree, ui, _, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Width(60).AlignItems(Align.Start).Begin())
            ui.Text(Words).Key(1).FontSize(10).Wrap();
        tree.Update(ui, 0);
        int column = Child(tree, ElementTree<Msg>.RootVisualId, 1), text = Child(tree, column, 1);
        await Assert.That(tree.LayoutRect(text).Width).IsEqualTo(60f);
        await Assert.That(tree.GetTextLayout(text)!.LineCount).IsEqualTo(2);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task UnchangedWrappedLabelsReRenderWithoutAllocatingSendingOrRelayingOut()
    {
        var (tree, ui, sink, shaper) = Make();
        void Render()
        {
            ui.Reset(400, 300);
            using (ui.Column().Key(1).Width(120).Begin())
                for (int i = 0; i < 20; i++) ui.Text(Words).Key(i).FontSize(10).Wrap();
        }
        Render(); tree.Update(ui, 0);
        Render(); tree.Update(ui, 1); // warm
        int passes = tree.LayoutPasses, shapes = shaper.ShapeCalls;
        sink.Reset();
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) { Render(); tree.Update(ui, 2 + i); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(sink.Commands).IsEqualTo(0);
        await Assert.That(tree.LayoutPasses).IsEqualTo(passes);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(shapes);
    }

    [Test]
    public async Task RebreakReportsOnlyRealChanges()
    {
        var layout = new TextLayout();
        var shaper = new FakeShaper();
        layout.Layout(shaper, Words, new TextStyle { Size = 10, Wrap = true }, 0);
        await Assert.That(layout.MaxContentWidth).IsEqualTo(95f);
        await Assert.That(layout.Rebreak(500)).IsFalse();  // wider than the text: still one line
        await Assert.That(layout.Rebreak(60)).IsTrue();
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.Rebreak(62)).IsFalse();   // same breaks
        await Assert.That(layout.Rebreak(95)).IsTrue();
        await Assert.That(layout.LineCount).IsEqualTo(1);
        await Assert.That(shaper.ShapeCalls).IsEqualTo(1);
    }
}

/// <summary>Nested scroll chaining and hover refresh after render-side scrolling.</summary>
public class ScrollChainAndHoverTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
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
                for (int i = 0; i < 10; i++) ui.Box().Key(i).Height(20).Fill(ColorF.White);
            for (int i = 0; i < 20; i++) ui.Box().Key(100 + i).Height(20).Fill(ColorF.White);
        }
    }

    private static void Settle(Compositor c, ref double t)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (c.Tick(t) || i < 2); i++)
        {
            c.BuildScene(scene, t);
            t += 1 / 240.0;
        }
        c.BuildScene(scene, t);
    }

    [Test]
    public async Task InnerScrollsToItsEndThenTheOuterTakesTheRest()
    {
        var (tree, ui, sink) = Make();
        RenderNested(ui);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        tree.Wheel(tree.FindChild(inner, 2), 0, 300, 0);
        double t = 0;
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, t).Y).IsEqualTo(100f);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, t).Y).IsEqualTo(200f);

        tree.Wheel(tree.FindChild(inner, 2), 0, 5000, t); // both clamp at their ends
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, t).Y).IsEqualTo(300f);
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
            for (int i = 0; i < 3; i++) ui.Box().Key(i).Height(20).FillWidth().Fill(ColorF.White);
        tree.Update(ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        tree.Wheel(tree.FindChild(list, 0), 300, 0, 0);
        double t = 0;
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(list, t).X).IsEqualTo(0f);
    }

    [Test]
    public async Task OverscrollRubberBandsTheInnermostAndLeavesTheOuterAlone()
    {
        var (tree, ui, sink) = Make();
        RenderNested(ui);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1);
        tree.Wheel(tree.FindChild(inner, 0), 0, -200, 0);
        double t = 0.05;
        sink.Compositor.Tick(t);
        sink.Compositor.BuildScene(new SceneT(), t);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, t).Y).IsLessThan(0f);
        await Assert.That(sink.Compositor.GetScrollOffset(outer, t).Y).IsEqualTo(0f);
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(inner, t).Y).IsEqualTo(0f);
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task TextStaysWithItsBoxWhileItScrolls(float scale)
    {
        // Text snaps its baseline to device pixels. A box under a scroll offset part way through its spring was drawn
        // at a fraction of a pixel, so the two drifted apart by up to a pixel, most visibly in the bounce from overscroll.
        // Snapping the offset kept them together but stepped the whole page a pixel at a time as the bounce came to
        // rest; the offset is exact now and the text carried with it, so it keeps the same place in its box throughout.
        var sink = new RecordingSink(new GlyphCache(new FakeRasterizer(), 256, 1024));
        sink.Compositor.Apply(CompositorCommand.Viewport((int)(400 * scale), (int)(300 * scale), scale, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
            for (int i = 0; i < 20; i++)
                if (i == 15) ui.Text("ab").Key(i).Height(20).Fill(ColorF.White);
                else ui.Box().Key(i).Height(20).Fill(ColorF.White);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), row = tree.FindChild(outer, 15);
        tree.Wheel(row, 0, 1000, 0); // past the end: it overscrolls, then springs back
        var scene = new SceneT();
        int moving = 0;
        float last = float.NaN, low = float.MaxValue, high = float.MinValue;
        for (double t = 0.004; t < 1.5; t += 1.0 / 240)
        {
            sink.Compositor.Tick(t);
            sink.Compositor.BuildScene(scene, t);
            sink.Compositor.TryGetPresented(row, t, out RectF r, out _);
            float glyph = float.NaN;
            foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph) { glyph = q.Bounds.Y; break; }
            if (float.IsNaN(glyph)) continue; // scrolled out of view
            float inBox = (glyph - r.Y) * scale;
            (low, high) = (MathF.Min(low, inBox), MathF.Max(high, inBox));
            if (r.Y != last) moving++;
            last = r.Y;
        }
        await Assert.That(moving).IsGreaterThan(20);
        await Assert.That(high - low).IsLessThan(0.01f); // device px
    }

    [Test]
    public async Task ABoxThatRingsFocusDrawsTheRingOfTheFieldInsideIt()
    {
        // A search box: an icon and a field in a row. The ring goes round the row, not tight round the field's text.
        var (tree, ui, sink) = Make();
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

    [Test]
    public async Task AStretchingIndicatorsFirstMoveStartsFromWhereItIs()
    {
        // A segmented control's pill placed by a page's morph had no trail yet; its first move stretched it out
        // from the corner of the window, since the trail's edges started at zero.
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        ui.Box().Key(1).Absolute(200, 150).Size(40, 20).Fill(ColorF.White);
        tree.Update(ui, 0);
        int pill = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        var to = new System.Numerics.Vector4(260, 150, 40, 20);
        var spring = new GpuCs.Motion.SpringSpec(0.3, 0);
        sink.Compositor.Apply(CompositorCommand.Animate(pill, VisualProperty.BoundsTrail, to, spring, 0.1));
        sink.Compositor.Apply(CompositorCommand.Animate(pill, VisualProperty.Bounds, to, spring, 0.1));
        var scene = new SceneT();
        for (double t = 0.1; t < 0.5; t += 1.0 / 60)
        {
            sink.Compositor.Tick(t);
            sink.Compositor.BuildScene(scene, t);
            sink.Compositor.TryGetPresented(pill, t, out RectF r, out _);
            await Assert.That(r.X).IsGreaterThanOrEqualTo(199.5f);
            await Assert.That(r.Y).IsEqualTo(150f);
            await Assert.That(r.Right).IsLessThanOrEqualTo(300.5f);
        }
    }

    [Test]
    public async Task ARoundedBoxThatSpringsPastZeroWidthDrawsWithoutThrowing()
    {
        // A slider's fill on a bouncy spring overshot below zero width; clamping its corner radius to half of
        // that threw on the render thread and closed the app.
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        using (ui.Box().Key(1).Absolute(100, 100).Size(40, 20).Radius(10).Clip().Fill(ColorF.White).Begin())
            ui.Box().Key(1).Size(10, 10).Fill(ColorF.Black);
        tree.Update(ui, 0);
        int fill = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        sink.Compositor.Apply(CompositorCommand.Animate(fill, VisualProperty.Bounds, new System.Numerics.Vector4(100, 100, 0, 20),
            new GpuCs.Motion.SpringSpec(0.3, 0.7), 0));
        var scene = new SceneT();
        float least = float.MaxValue;
        for (double t = 0; t < 0.6; t += 1.0 / 240)
        {
            sink.Compositor.Tick(t);
            sink.Compositor.BuildScene(scene, t);
            sink.Compositor.TryGetBounds(fill, t, out RectF r);
            least = MathF.Min(least, r.Width);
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
            for (int i = 0; i < 100; i++) ui.Box().Key(i).Height(20).HoverFill(ColorF.White);
        tree.Update(ui, 0);
        int list = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        Compositor c = sink.Compositor;
        var snapshot = new PresentationSnapshot();
        double t = 0;
        Settle(c, ref t);
        c.WriteSnapshot(snapshot, t);
        tree.PointerMove(snapshot.HitTest(10, 5), t);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(tree.FindChild(list, 0));
        int version = c.ScrollVersion;

        Settle(c, ref t); // idle: no scroll, no version change
        await Assert.That(c.ScrollVersion).IsEqualTo(version);

        tree.Wheel(tree.FindChild(list, 0), 0, 100, t);
        Settle(c, ref t);
        await Assert.That(c.ScrollVersion).IsGreaterThan(version);
        // What UiApp does on PresentationChanged: hit-test the last pointer position again.
        c.WriteSnapshot(snapshot, t);
        tree.PointerMove(snapshot.HitTest(10, 5), t);
        await Assert.That(tree.HoveredVisualId).IsEqualTo(tree.FindChild(list, 5));
    }
}

/// <summary>Commit gating: a render frame never shows half of a batch.</summary>
public class CommandBatchTests
{
    [Test]
    public async Task NothingIsVisibleBeforeCommit()
    {
        using var q = new CommandQueue(64);
        for (int i = 0; i < 10; i++) q.Enqueue(CompositorCommand.Create(i, 0));
        await Assert.That(q.TryDequeue(out _)).IsFalse();
        q.Commit();
        int n = 0;
        while (q.TryDequeue(out _)) n++;
        await Assert.That(n).IsEqualTo(10);
        await Assert.That(q.InsideBatch).IsFalse();
    }

#if !NO_BATCH
    [Test]
    public async Task BatchesLargerThanTheRingArePresentedWhole()
    {
        // Producer: batches of 1000 commands (ring holds 64), each followed by Commit.
        // Consumer: emulates RenderLoop — drain, and "present" only when not inside a batch.
        using var q = new CommandQueue(64);
        const int Batch = 1000, Batches = 50;
        // Dedicated threads: the runner keeps the thread pool busy, and a starved spinning task is not the queue's fault.
        var consumer = Task.Factory.StartNew(() =>
        {
            long consumed = 0;
            int frames = 0, deferred = 0;
            while (consumed < Batch * Batches)
            {
                while (q.TryDequeue(out _)) consumed++;
                if (q.InsideBatch) { deferred++; q.WaitForWork(1); continue; }
                if (consumed % Batch != 0) return (false, frames, deferred); // would have shown a partial batch
                frames++;
                q.WaitForWork(1);
            }
            return (true, frames, deferred);
        }, TaskCreationOptions.LongRunning);
        var producer = Task.Factory.StartNew(() =>
        {
            for (int b = 0; b < Batches; b++)
            {
                for (int i = 0; i < Batch; i++) q.Enqueue(CompositorCommand.Create(i, 0));
                q.Commit();
            }
        }, TaskCreationOptions.LongRunning);
        // Bounded: a slow drain under back-pressure (one slot per wake-up) fails here instead of hanging.
        await producer.WaitAsync(TimeSpan.FromSeconds(20));
        var (whole, frames, deferred) = await consumer.WaitAsync(TimeSpan.FromSeconds(20));
        await Assert.That(whole).IsTrue();
        await Assert.That(frames).IsGreaterThan(0);
        await Assert.That(deferred).IsGreaterThan(0); // backpressure did split batches across drains
    }

#endif

    [Test]
    public async Task ABatchCommittedAfterAPartialDrainStillCountsAsInside()
    {
        // Regression: the consumer drained part of an overflowing batch, then the producer committed it.
        // head (2) < committed (6) is still mid-batch; presenting there would show a partial batch.
        using var q = new CommandQueue(4);
        var producer = new Thread(() => { for (int i = 0; i < 6; i++) q.Enqueue(CompositorCommand.Create(i, 0)); });
        producer.Start();
        int taken = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (taken < 2 && DateTime.UtcNow < deadline)
            if (q.TryDequeue(out _)) taken++; // only possible once the producer blocks on the full ring
            else Thread.Yield();
        producer.Join();
        await Assert.That(taken).IsEqualTo(2);
        await Assert.That(q.InsideBatch).IsTrue();
        q.Commit(); // the producer thread has finished; commit its batch on its behalf
        await Assert.That(q.InsideBatch).IsTrue();
        while (q.TryDequeue(out _)) taken++;
        await Assert.That(taken).IsEqualTo(6);
        await Assert.That(q.InsideBatch).IsFalse();
    }

    [Test]
    public async Task CommittedOnlyDrainNeverEntersABatch()
    {
        using var q = new CommandQueue(64);
        for (int i = 0; i < 5; i++) q.Enqueue(CompositorCommand.Create(i, 0));
        q.Commit();
        for (int i = 0; i < 5; i++) q.Enqueue(CompositorCommand.Create(i, 0)); // uncommitted
        int n = 0;
        while (q.TryDequeue(out _, committedOnly: true)) n++;
        await Assert.That(n).IsEqualTo(5);
        await Assert.That(q.InsideBatch).IsFalse();
    }
}

/// <summary>Render-side storage grows only on a new high-water mark, and says so.</summary>
public class CapacityGrowthTests
{
    private static void Build(SceneT scene, int quads)
    {
        scene.Clear();
        for (int i = 0; i < quads; i++) scene.AddQuad();
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task SceneGrowsOnceForANewHighWaterMarkAndNeverAgain()
    {
        var scene = new SceneT();
        Build(scene, 2000);
        int growths = scene.Growths;
        await Assert.That(scene.Capacity).IsEqualTo(2048);

        // What a bigger window does: one frame over the old maximum (the Inbox case, 3,013 quads).
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Build(scene, 3013);
            long grown = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(scene.Growths).IsEqualTo(growths + 1);
            await Assert.That(scene.Capacity).IsEqualTo(4096);
            await Allocations.AssertExactly(grown, 4096L * QuadPrimitive.SizeInBytes + 24); // the 393,240 B seen in the app

            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++) Build(scene, 1000 + i * 60); // anything up to the new maximum
            long after = GC.GetAllocatedBytesForCurrentThread() - before;
            await Allocations.AssertNone(after);
            await Assert.That(scene.Growths).IsEqualTo(growths + 1);
        }
    }
}
