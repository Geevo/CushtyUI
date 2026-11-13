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
        await Assert.That(allocated).IsEqualTo(0L);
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
        await Assert.That(writerBytes).IsEqualTo(0L);
        await Assert.That(snap.HitTest(5, 5)).IsEqualTo((Frames - 1) * 64 + (Frames - 1) % 50);
    }
}
