using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Motion;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

public class CompositorTests
{
    private static Compositor WithBox(out SceneT scene)
    {
        var c = new Compositor();
        scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        c.Apply(CompositorCommand.Create(1, 0));
        c.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), 0));
        c.Apply(CompositorCommand.Set(1, VisualProperty.Fill, new Vector4(1, 0, 0, 1), 0));
        return c;
    }

    [Test]
    public async Task AWindowWithAMarginDrawsItsShadowAndBackgroundThereAndClearsTransparent()
    {
        // A custom frame on Wayland: the surface is 32 px larger on each side than the window, the margin transparent
        // but for the window's shadow, and the window's background drawn by the compositor, not by the clear.
        var c = new Compositor();
        var scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(864, 664, 1, 0, inset: 32));
        c.Apply(CompositorCommand.Create(1, 0));
        c.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), 0));
        c.Apply(CompositorCommand.Set(1, VisualProperty.Fill, new Vector4(1, 0, 0, 1), 0));
        c.Tick(0);
        c.BuildScene(scene, 0);
        await Assert.That(c.ClearColor.A).IsEqualTo(0f);
        GpuCs.Scene.QuadPrimitive[] q = scene.Quads.ToArray();
        await Assert.That(q.Length).IsEqualTo(4);
        await Assert.That(q[0].Kind).IsEqualTo(GpuCs.Scene.QuadPrimitive.KindShadow);
        await Assert.That(q[1].Kind).IsEqualTo(GpuCs.Scene.QuadPrimitive.KindShadow);
        await Assert.That(q[0].Clip).IsEqualTo(new Vector4(-32, -32, 864, 664)); // the shadow may reach the whole margin
        // GTK 3's client-side frame under Breeze: 0 0 16px black at 0.5 and 0 2px 8px at 0.3, GTK's blur radius a sigma,
        // cast by a box with 5 px corners. Matched within 2 levels of a GTK window in KWin over the whole margin.
        await Assert.That((q[0].BorderWidth, q[0].Background.W, q[0].Bounds.Y)).IsEqualTo((16f, 0.5f, 0f));
        await Assert.That((q[1].BorderWidth, q[1].Background.W, q[1].Bounds.Y)).IsEqualTo((8f, 0.3f, 2f));
        await Assert.That(q[0].CornerRadii).IsEqualTo(new Vector4(5));
        await Assert.That(q[2].Bounds).IsEqualTo(new Vector4(0, 0, 800, 600)); // the window's background, at the window
        await Assert.That(q[2].Background.W).IsEqualTo(1f);
        await Assert.That(q[3].Bounds).IsEqualTo(new Vector4(0, 0, 100, 100)); // content keeps window coordinates
        // and is cut at the window's edge: a glow past it would draw over the margin (the Gallery's did, in a band round it).
        await Assert.That(q[3].Clip).IsEqualTo(new Vector4(0, 0, 800, 600));

        // Without a margin (maximized, X11, Windows) none of it: the clear is the background.
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        c.Tick(0);
        c.BuildScene(scene, 0);
        await Assert.That(c.ClearColor.A).IsEqualTo(1f);
        await Assert.That(scene.QuadCount).IsEqualTo(1);
    }

    [Test]
    public async Task RevealingARectTallerThanTheViewShowsItsStartAndStaysPut()
    {
        // A caret's rect (with its margin) taller than a 20 px scroller: the offset went to the rect's end, then
        // back to its start on the next reveal, and so on, a spring running on every keystroke.
        var c = new Compositor();
        var scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        c.Apply(CompositorCommand.Create(1, 0));
        c.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 20), 0));
        c.Apply(CompositorCommand.ScrollExtent(1, 100, 500, 0));
        double t = 0;
        for (int i = 0; i < 4; i++)
        {
            c.Apply(CompositorCommand.Reveal(1, new RectF(0, 6, 8, 27), t));
            int frames = 0;
            while (c.Tick(t) && frames++ < 1000) { c.BuildScene(scene, t); t += 1 / 120.0; }
            c.BuildScene(scene, t);
            if (i > 0) await Assert.That(frames).IsEqualTo(0); // the same reveal again: nothing moves
            t += 0.1;
        }
    }

    [Test]
    public async Task IdleCompositorRequestsNoFrames()
    {
        var c = WithBox(out var scene);
        await Assert.That(c.NeedsRedraw).IsTrue();
        c.Tick(0);
        c.BuildScene(scene, 0);
        await Assert.That(c.NeedsRedraw).IsFalse();
        await Assert.That(c.Tick(1)).IsFalse();
        await Assert.That(c.IsAnimating).IsFalse();
    }

    [Test]
    public async Task AnimationAdvancesWithoutAppInvolvementAndThenStops()
    {
        var c = WithBox(out var scene);
        c.Apply(CompositorCommand.Animate(1, VisualProperty.Bounds, new Vector4(300, 0, 100, 100), new SpringSpec(0.4), 0));
        int frames = 0;
        double t = 0;
        while (c.Tick(t))
        {
            c.BuildScene(scene, t);
            frames++;
            t += 1 / 120.0;
            if (frames > 10_000) break;
        }
        c.BuildScene(scene, t);
        await Assert.That(frames).IsGreaterThan(20).And.IsLessThan(240);
        await Assert.That(scene.Quads[0].Bounds.X).IsEqualTo(300f);
        await Assert.That(c.ActiveTrackCount).IsEqualTo(0);
    }

    [Test]
    public async Task CommandsStampedInThePastStartAtLastPresentedTime()
    {
        var c = WithBox(out var scene);
        c.Apply(CompositorCommand.Animate(1, VisualProperty.Bounds, new Vector4(300, 0, 100, 100), new SpringSpec(0.4), 0));
        c.Tick(0.1);
        c.TryGetBounds(1, 0.1, out RectF presented);
        // A retarget stamped before the last presented frame must not rewind what's on screen.
        c.Apply(CompositorCommand.Animate(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), new SpringSpec(0.4), 0.05));
        c.TryGetBounds(1, 0.1, out RectF after);
        await Assert.That(after.X).IsEqualTo(presented.X).Within(1e-3f);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task SteadyStateTickAndBuildDoNotAllocate()
    {
        var c = new Compositor();
        var scene = new SceneT();
        for (int i = 0; i < 500; i++)
        {
            c.Apply(CompositorCommand.Create(i, 0));
            c.Apply(CompositorCommand.Set(i, VisualProperty.Bounds, new Vector4(i, i, 40, 40), 0));
            c.Apply(CompositorCommand.Animate(i, VisualProperty.Bounds, new Vector4(i + 400, i, 40, 40), new SpringSpec(5, 0.3), 0));
        }
        var snapshot = new PresentationSnapshot();
        // Warm up (scene/snapshot buffers grow on first use).
        for (int f = 0; f < 3; f++) { c.Tick(f / 120.0); c.BuildScene(scene, f / 120.0); c.WriteSnapshot(snapshot, f / 120.0); }

        using var noGc = NoGc.Region();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 3; f < 600; f++)
        {
            double t = f / 120.0;
            c.Tick(t);
            c.BuildScene(scene, t);
            c.WriteSnapshot(snapshot, t);
            if (f % 10 == 0) c.Apply(CompositorCommand.Animate(f % 500, VisualProperty.Bounds, new Vector4(f, 0, 40, 40), SpringSpec.Snappy, t));
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(scene.QuadCount).IsEqualTo(500);
        await Allocations.AssertNone(allocated);
    }

    [Test]
    public async Task TextReplacedNextToRemovedVisualsKeepsItsGlyphBufferSize()
    {
        // Ten visuals of text, one replaced by a new one at a time: the buffer fills, and packing it while a removed
        // visual's hole is still open must not move the visual being written (its run went to another slot and the
        // live count crept up until the buffer doubled, every few hundred replacements).
        var c = new Compositor();
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        const int Visuals = 10, Glyphs = 20;
        int next = 1;
        void AddText(int id)
        {
            c.Apply(CompositorCommand.Create(id, 0));
            c.Apply(CompositorCommand.Text(id, Glyphs, 0, 14, 0));
            for (int g = 0; g < Glyphs; g++) c.Apply(CompositorCommand.Glyph(id, (uint)g, g * 8, 0, 0));
        }
        for (; next <= Visuals; next++) AddText(next);
        int growths = -1;
        for (int i = 0; i < 2000; i++, next++)
        {
            c.Apply(CompositorCommand.Remove(next - Visuals, 0));
            AddText(next);
            c.Apply(CompositorCommand.Text(next - 1, Glyphs, 0, 14, 0)); // an older one rewritten past the hole
            for (int g = 0; g < Glyphs; g++) c.Apply(CompositorCommand.Glyph(next - 1, (uint)g, g * 8, 0, 0));
            if (i == 100) growths = c.CapacityGrowths;
        }
        await Assert.That(c.CapacityGrowths).IsEqualTo(growths);
    }

    [Test]
    public async Task RemovingManyVisualsInABatchKeepsPaintOrderAndIds()
    {
        // Removals leave holes that are closed once before the next frame (a list window shift removes
        // hundreds of rows at a time); commands after a removal, and an id reused at once, must still land.
        var c = new Compositor();
        var scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        for (int id = 1; id <= 10; id++)
        {
            c.Apply(CompositorCommand.Create(id, 0));
            c.Apply(CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(id * 10, 0, 5, 5), 0));
            c.Apply(CompositorCommand.Set(id, VisualProperty.Fill, new Vector4(1, 1, 1, 1), 0));
        }
        for (int id = 1; id <= 10; id += 2) c.Apply(CompositorCommand.Remove(id, 0));
        c.Apply(CompositorCommand.Set(4, VisualProperty.Bounds, new Vector4(400, 0, 5, 5), 0));
        c.Apply(CompositorCommand.Create(3, 0)); // reused: paints last
        c.Apply(CompositorCommand.Set(3, VisualProperty.Bounds, new Vector4(300, 0, 5, 5), 0));
        c.Apply(CompositorCommand.Set(3, VisualProperty.Fill, new Vector4(1, 1, 1, 1), 0));
        c.Apply(CompositorCommand.Remove(7, 0)); // already gone: ignored
        await Assert.That(c.VisualCount).IsEqualTo(6);
        c.Tick(0);
        c.BuildScene(scene, 0);
        var xs = new List<float>();
        foreach (var q in scene.Quads) xs.Add(q.Bounds.X);
        await Assert.That(string.Join(",", xs)).IsEqualTo("20,400,60,80,100,300");
        await Assert.That(c.TryGetBounds(4, 0, out RectF b4)).IsTrue();
        await Assert.That(b4.X).IsEqualTo(400f);
        await Assert.That(c.TryGetBounds(5, 0, out _)).IsFalse();
    }

    [Test]
    public async Task PaintOrderIsAStableSortAndEachVisualKeepsItsOwnAnimations()
    {
        // Visuals move when they are sorted by paint order and when removals are compacted; their spring tracks live
        // apart from them, by slot, and must follow. New rows of a list arrive with orders in the middle: the sort
        // must agree with a plain stable sort, ties in the order they were in.
        var c = new Compositor();
        var scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(5000, 600, 1, 0));
        var rng = new Random(7);
        var alive = new List<int>(); // in the compositor's current order
        var order = new Dictionary<int, int>();
        var x = new Dictionary<int, float>();
        double t = 0;
        int next = 1;
        for (int round = 0; round < 6; round++)
        {
            for (int k = 0; k < 120; k++, next++)
            {
                c.Apply(CompositorCommand.Create(next, t));
                c.Apply(CompositorCommand.Set(next, VisualProperty.Bounds, new Vector4(next, 0, 1, 1), t));
                c.Apply(CompositorCommand.Set(next, VisualProperty.Fill, new Vector4(1, 1, 1, 1), t));
                x[next] = next;
                if (next % 3 == 0)
                {
                    c.Apply(CompositorCommand.Animate(next, VisualProperty.Bounds, new Vector4(next + 2000, 0, 1, 1), new SpringSpec(0.2), t));
                    x[next] = next + 2000;
                }
                alive.Add(next);
                order[next] = int.MaxValue; // created last: paints after everything ordered
            }
            foreach (int id in alive.ToArray())
                if (rng.Next(5) == 0)
                {
                    c.Apply(CompositorCommand.Remove(id, t));
                    alive.Remove(id);
                }
            foreach (int id in alive)
            {
                order[id] = rng.Next(40); // many ties
                c.Apply(CompositorCommand.Order(id, order[id], t));
            }
            var expected = new List<int>(alive);
            expected.Sort((a, b) => order[a] != order[b] ? order[a].CompareTo(order[b]) : alive.IndexOf(a).CompareTo(alive.IndexOf(b)));
            t += 2; // every spring has settled
            c.Tick(t);
            c.BuildScene(scene, t);
            var got = new List<float>();
            foreach (var q in scene.Quads) got.Add(q.Bounds.X);
            var want = new List<float>();
            foreach (int id in expected) want.Add(x[id]);
            await Assert.That(string.Join(",", got)).IsEqualTo(string.Join(",", want));
            alive = expected;
        }
    }

    [Test]
    public async Task PopupsClosedOverAndOverReuseTheirTrackSlots()
    {
        // A closing popup fades under ghost ids, then is swept away: its spring tracks' slots must come back too,
        // or every menu closed would grow the pool.
        var c = new Compositor();
        var scene = new SceneT();
        c.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        double t = 0;
        int growths = 0;
        for (int round = 0; round < 200; round++)
        {
            c.Apply(CompositorCommand.Create(1, t));
            c.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), t));
            for (int id = 2; id <= 6; id++)
            {
                c.Apply(CompositorCommand.Create(id, t));
                c.Apply(CompositorCommand.Clip(id, 1, t));
                c.Apply(CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(0, id * 10, 100, 10), t));
            }
            c.Tick(t);
            c.BuildScene(scene, t);
            c.Apply(CompositorCommand.Retire(1, t));
            for (int f = 0; f < 200 && (c.Tick(t) || c.RetiringVisualCount > 0); f++) { c.BuildScene(scene, t); t += 1 / 60.0; }
            await Assert.That(c.RetiringVisualCount).IsEqualTo(0);
            if (round == 20) growths = c.CapacityGrowths;
        }
        await Assert.That(c.VisualCount).IsEqualTo(0);
        await Assert.That(c.CapacityGrowths).IsEqualTo(growths);
    }

    [Test]
    public async Task SnapshotHitTestsTopMostVisible()
    {
        var c = WithBox(out _);
        c.Apply(CompositorCommand.Create(2, 0));
        c.Apply(CompositorCommand.Set(2, VisualProperty.Bounds, new Vector4(50, 50, 100, 100), 0));
        var snap = new PresentationSnapshot();
        c.WriteSnapshot(snap, 0);
        await Assert.That(snap.HitTest(75, 75)).IsEqualTo(2);
        await Assert.That(snap.HitTest(10, 10)).IsEqualTo(1);
        await Assert.That(snap.HitTest(500, 500)).IsEqualTo(-1);
    }

    [Test]
    public async Task RemovingVisualPreservesPaintOrder()
    {
        var c = new Compositor();
        var scene = new SceneT();
        for (int i = 1; i <= 3; i++)
        {
            c.Apply(CompositorCommand.Create(i, 0));
            c.Apply(CompositorCommand.Set(i, VisualProperty.Bounds, new Vector4(i * 10, 0, 5, 5), 0));
        }
        c.Apply(CompositorCommand.Remove(2, 0));
        c.BuildScene(scene, 0);
        await Assert.That(scene.QuadCount).IsEqualTo(2);
        await Assert.That(scene.Quads[0].Bounds.X).IsEqualTo(10f);
        await Assert.That(scene.Quads[1].Bounds.X).IsEqualTo(30f);
    }

    [Test]
    [NotInParallel] // allocation counters: under the full suite on lavapipe the writer thread, which allocates nothing, once in
    // about 50 runs counted 7,712 B with no GC, the unused rest of its first allocation block; never seen run alone
    public async Task SnapshotPublishesWithoutBlockingOrAllocatingWhileTheAppThreadReads()
    {
        // Frame k publishes k % 50 + 1 entries with ids k * 64 + i, all under the point; the top-most hit
        // must therefore satisfy id % 64 == (id / 64) % 50. A torn read (one frame's count with another
        // frame's entries) breaks that.
        var snap = new PresentationSnapshot();
        const int Frames = 200_000;
        void Publish(int k)
        {
            int n = k % 50 + 1;
            Span<PresentationSnapshot.Entry> e = snap.BeginWrite(n);
            for (int i = 0; i < n; i++)
                e[i] = new PresentationSnapshot.Entry(k * 64 + i, new RectF(0, 0, 10, 10), 1, RectF.Infinite);
            snap.EndWrite(n);
        }
        for (int k = 0; k < 64; k++) Publish(k); // reach the buffers' high-water mark

        long writerBytes = -1;
        int done = 0;
        var writer = new Thread(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int k = 64; k < Frames; k++) Publish(k);
            writerBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Volatile.Write(ref done, 1);
        });
        writer.Start();
        int reads = 0, torn = 0;
        while (Volatile.Read(ref done) == 0)
        {
            int id = snap.HitTest(5, 5);
            reads++;
            if (id < 0 || id % 64 != id / 64 % 50) torn++;
        }
        writer.Join();
        await Assert.That(torn).IsEqualTo(0);
        await Assert.That(reads).IsGreaterThan(100);
        await Allocations.AssertNone(writerBytes);
        await Assert.That(snap.HitTest(5, 5)).IsEqualTo((Frames - 1) * 64 + (Frames - 1) % 50);
    }
}
