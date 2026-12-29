using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Motion;
using CushtyUI.Scene;
using CushtyUI.Text;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

public class CompositorTests
{
    private static Compositor WithBox(out SceneT scene)
    {
        var compositor = new Compositor();
        scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Apply(CompositorCommand.Create(1, 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Fill, new Vector4(1, 0, 0, 1), 0));
        return compositor;
    }

    private static Compositor WithText(GlyphCache cache)
    {
        var compositor = new Compositor(cache);
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Apply(CompositorCommand.Create(1, 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.TextColor, Vector4.One, 0));
        return compositor;
    }

    [Test]
    public async Task RepeatedLettersReuseTheirGeometryButKeepTheirPositionAndInk()
    {
        var cache = new GlyphCache(new FakeRasterizer());
        Compositor compositor = WithText(cache);
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Text(1, 4, 0, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 0, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 10, 12, 0, ink: 0xFF0000));
        compositor.Apply(CompositorCommand.Glyph(1, ' ', 20, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 30.25f, 12, 0));
        compositor.BuildScene(scene, 0);
        compositor.BuildScene(scene, 1);

        await Assert.That(cache.GlyphPreparations).IsEqualTo(3); // two bins of A and the space
        await Assert.That(scene.QuadCount).IsEqualTo(3);
        await Assert.That(scene.Quads[1].Bounds.X).IsEqualTo(10f);
        await Assert.That(scene.Quads[1].Background).IsEqualTo(new Vector4(1, 0, 0, 1));
        await Assert.That(scene.Quads[0].CornerRadii).IsEqualTo(scene.Quads[1].CornerRadii);
        await Assert.That(scene.Quads[0].CornerRadii).IsNotEqualTo(scene.Quads[2].CornerRadii);
    }

    [Test]
    public async Task TheSameGlyphNumberInAFallbackFontHasItsOwnAtlasCoordinates()
    {
        var cache = new GlyphCache(new FakeRasterizer());
        Compositor compositor = WithText(cache);
        var scene = new SceneT();
        uint fallback = GlyphIds.Pack('A', FontId.Bold, FontId.Regular);
        compositor.Apply(CompositorCommand.Text(1, 3, 0, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 0, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, fallback, 10, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 20, 12, 0));
        compositor.BuildScene(scene, 0);
        await Assert.That(cache.GlyphCount).IsEqualTo(2);
        await Assert.That(scene.Quads[0].CornerRadii).IsNotEqualTo(scene.Quads[1].CornerRadii);
        await Assert.That(scene.Quads[0].CornerRadii).IsEqualTo(scene.Quads[2].CornerRadii);
    }

    [Test]
    public async Task ARepackedAtlasReplacesTheCoordinatesOfAWarmGlyph()
    {
        var cache = new GlyphCache(new FakeRasterizer(), initialSize: 16, maxSize: 16);
        Compositor compositor = WithText(cache);
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Text(1, 1, 0, 12, 0));
        compositor.Apply(CompositorCommand.Glyph(1, 'A', 0, 12, 0));
        compositor.BuildScene(scene, 0);
        await Assert.That(scene.Quads[0].CornerRadii.X).IsEqualTo(0f);

        // Three 4 x 8 letters fit. The fourth takes the first one's place on a fresh page.
        cache.Get(FontId.Regular, 'B', 12, 0);
        cache.Get(FontId.Regular, 'C', 12, 0);
        cache.Get(FontId.Regular, 'D', 12, 0);
        await Assert.That(cache.Resets).IsEqualTo(1);
        compositor.BuildScene(scene, 1);
        await Assert.That(scene.Quads[0].CornerRadii.X).IsEqualTo(5f);
    }

    [Test]
    public async Task RoundedLeavesNeedNoRoomForChildClipsUntilSomethingUsesThem()
    {
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        for (int id = 1; id <= 32; id++)
        {
            compositor.Apply(CompositorCommand.Create(id, 0));
            compositor.Apply(CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(0, 0, 80, 80), 0));
            compositor.Apply(CompositorCommand.Set(id, VisualProperty.Fill, Vector4.One, 0));
        }

        compositor.BuildScene(scene, 0);
        int growths = compositor.CapacityGrowths;
        for (int id = 1; id <= 32; id++)
        {
            compositor.Apply(CompositorCommand.Set(id, VisualProperty.CornerRadius, new Vector4(id), 1));
        }

        compositor.BuildScene(scene, 1);
        await Assert.That(compositor.CapacityGrowths).IsEqualTo(growths);

        // A leaf can become a clip parent without changing its own shape.
        compositor.Apply(CompositorCommand.Clip(32, 12, 2));
        compositor.BuildScene(scene, 2);
        await Assert.That(scene.Quads[^1].ClipRadii).IsEqualTo(new Vector4(12));

        compositor.Apply(CompositorCommand.Clip(32, 3, 3));
        compositor.BuildScene(scene, 3);
        await Assert.That(scene.Quads[^1].ClipRadii).IsEqualTo(new Vector4(3));
    }

    [Test]
    public async Task ACaretOrHighlightAloneStillUsesTheRoundedBoxAsItsClip()
    {
        Compositor compositor = WithBox(out SceneT scene);
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.CornerRadius, new Vector4(8), 0));
        compositor.BuildScene(scene, 0);

        compositor.Apply(CompositorCommand.Caret(1, 3, 2, 16, 1));
        compositor.BuildScene(scene, 1);
        await Assert.That(scene.QuadCount).IsEqualTo(2);
        await Assert.That(scene.Quads[^1].Clip).IsEqualTo(new Vector4(0, 0, 100, 100));
        await Assert.That(scene.Quads[^1].ClipRadii).IsEqualTo(new Vector4(8));

        compositor.Apply(CompositorCommand.Caret(1, 0, 0, 0, 2));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.CornerRadius, new Vector4(5), 2));
        compositor.Apply(CompositorCommand.Decoration(1, CommandKind.Highlight, new RectF(0, 0, 60, 20), 2));
        compositor.BuildScene(scene, 2);
        await Assert.That(scene.QuadCount).IsEqualTo(2);
        await Assert.That(scene.Quads[^1].ClipRadii).IsEqualTo(new Vector4(5));
    }

    [Test]
    public async Task RevealingARectTallerThanTheViewShowsItsStartAndStaysPut()
    {
        // A caret's rect (with its margin) taller than a 20 px scroller: the offset went to the rect's end, then
        // back to its start on the next reveal, and so on, a spring running on every keystroke.
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Apply(CompositorCommand.Create(1, 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 20), 0));
        compositor.Apply(CompositorCommand.ScrollExtent(1, 100, 500, 0));
        double time = 0;
        for (int i = 0; i < 4; i++)
        {
            compositor.Apply(CompositorCommand.Reveal(1, new RectF(0, 6, 8, 27), time));
            int frames = 0;
            while (compositor.Tick(time) && frames++ < 1000)
            {
                compositor.BuildScene(scene, time);
                time += 1 / 120.0;
            }

            compositor.BuildScene(scene, time);
            if (i > 0)
            {
                await Assert.That(frames).IsEqualTo(0); // the same reveal again: nothing moves
            }

            time += 0.1;
        }
    }

    // The frame that takes a notch of the wheel is drawn for the moment the notch came, so a scroll starting from
    // nothing then showed first a refresh late. It starts without a jump all the same: the first step is no longer
    // than the ones after it, and a notch while it moves takes it on from where it is.
    [Test]
    [Arguments(60)]
    [Arguments(120)]
    [Arguments(240)]
    public async Task AWheelNotchMovesTheFirstFrameWithoutAJump(int rate)
    {
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.Apply(CompositorCommand.Create(1, 0));
        compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 200), 0));
        compositor.Apply(CompositorCommand.ScrollExtent(1, 100, 2000, 0));
        compositor.Tick(1);
        compositor.BuildScene(scene, 1);

        compositor.Apply(CompositorCommand.Scroll(1, 0, 100, 1));
        var steps = new List<float>();
        float shown = 0;
        for (int frame = 0; frame < 4; frame++)
        {
            double time = 1 + (frame / (double)rate);
            compositor.Tick(time);
            float now = compositor.GetScrollOffset(1, time).Y;
            steps.Add(now - shown);
            shown = now;
        }

        await Assert.That(steps[0]).IsGreaterThan(2);
        await Assert.That(steps[0]).IsLessThan(steps[2]);

        double again = 1 + (3 / (double)rate);
        compositor.Apply(CompositorCommand.Scroll(1, 0, 100, again));
        await Assert.That(compositor.GetScrollOffset(1, again).Y).IsEqualTo(shown).Within(0.01f);

        compositor.Tick(3);
        await Assert.That(compositor.GetScrollOffset(1, 3).Y).IsEqualTo(200).Within(0.01f);
    }

    [Test]
    public async Task IdleCompositorRequestsNoFrames()
    {
        var compositor = WithBox(out var scene);
        await Assert.That(compositor.NeedsRedraw).IsTrue();
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        await Assert.That(compositor.NeedsRedraw).IsFalse();
        await Assert.That(compositor.Tick(1)).IsFalse();
        await Assert.That(compositor.IsAnimating).IsFalse();
    }

    [Test]
    public async Task AnimationAdvancesWithoutAppInvolvementAndThenStops()
    {
        var compositor = WithBox(out var scene);
        compositor.Apply(CompositorCommand.Animate(
            1,
            VisualProperty.Bounds,
            new Vector4(300, 0, 100, 100),
            new SpringSpec(0.4),
            0));
        int frames = 0;
        double time = 0;
        while (compositor.Tick(time))
        {
            compositor.BuildScene(scene, time);
            frames++;
            time += 1 / 120.0;
            if (frames > 10_000)
            {
                break;
            }
        }

        compositor.BuildScene(scene, time);
        await Assert.That(frames).IsGreaterThan(20).And.IsLessThan(240);
        await Assert.That(scene.Quads[0].Bounds.X).IsEqualTo(300f);
        await Assert.That(compositor.ActiveTrackCount).IsEqualTo(0);
    }

    [Test]
    public async Task CommandsStampedInThePastStartAtLastPresentedTime()
    {
        var compositor = WithBox(out var scene);
        compositor.Apply(CompositorCommand.Animate(
            1,
            VisualProperty.Bounds,
            new Vector4(300, 0, 100, 100),
            new SpringSpec(0.4),
            0));
        compositor.Tick(0.1);
        compositor.TryGetBounds(1, 0.1, out RectF presented);
        // A retarget stamped before the last presented frame must not rewind what's on screen.
        compositor.Apply(CompositorCommand.Animate(
            1,
            VisualProperty.Bounds,
            new Vector4(0, 0, 100, 100),
            new SpringSpec(0.4),
            0.05));
        compositor.TryGetBounds(1, 0.1, out RectF after);
        await Assert.That(after.X).IsEqualTo(presented.X).Within(1e-3f);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task SteadyStateTickAndBuildDoNotAllocate()
    {
        var compositor = new Compositor();
        var scene = new SceneT();
        for (int i = 0; i < 500; i++)
        {
            compositor.Apply(CompositorCommand.Create(i, 0));
            compositor.Apply(CompositorCommand.Set(i, VisualProperty.Bounds, new Vector4(i, i, 40, 40), 0));
            compositor.Apply(CompositorCommand.Animate(
                i,
                VisualProperty.Bounds,
                new Vector4(i + 400, i, 40, 40),
                new SpringSpec(5, 0.3),
                0));
            compositor.Apply(CompositorCommand.Set(i, VisualProperty.Fill, Vector4.One, 0));
        }

        var snapshot = new PresentationSnapshot();
        // Warm up (scene/snapshot buffers grow on first use).
        for (int frame = 0; frame < 3; frame++)
        {
            compositor.Tick(frame / 120.0);
            compositor.BuildScene(scene, frame / 120.0);
            compositor.WriteSnapshot(snapshot, frame / 120.0);
        }

        using var noGc = NoGc.Region();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 3; frame < 600; frame++)
        {
            double time = frame / 120.0;
            compositor.Tick(time);
            compositor.BuildScene(scene, time);
            compositor.WriteSnapshot(snapshot, time);
            if (frame % 10 == 0)
            {
                compositor.Apply(CompositorCommand.Animate(
                    frame % 500,
                    VisualProperty.Bounds,
                    new Vector4(frame, 0, 40, 40),
                    SpringSpec.Snappy,
                    time));
            }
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
        var compositor = new Compositor();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        const int Visuals = 10, Glyphs = 20;
        int next = 1;
        void AddText(int id)
        {
            compositor.Apply(CompositorCommand.Create(id, 0));
            compositor.Apply(CompositorCommand.Text(id, Glyphs, 0, 14, 0));
            for (int glyph = 0; glyph < Glyphs; glyph++)
            {
                compositor.Apply(CompositorCommand.Glyph(id, (uint)glyph, glyph * 8, 0, 0));
            }
        }

        for (; next <= Visuals; next++)
        {
            AddText(next);
        }

        int growths = -1;
        for (int i = 0; i < 2000; i++, next++)
        {
            compositor.Apply(CompositorCommand.Remove(next - Visuals, 0));
            AddText(next);
            // An older one rewritten past the hole.
            compositor.Apply(CompositorCommand.Text(next - 1, Glyphs, 0, 14, 0));
            for (int glyph = 0; glyph < Glyphs; glyph++)
            {
                compositor.Apply(CompositorCommand.Glyph(next - 1, (uint)glyph, glyph * 8, 0, 0));
            }

            if (i == 100)
            {
                growths = compositor.CapacityGrowths;
            }
        }

        await Assert.That(compositor.CapacityGrowths).IsEqualTo(growths);
    }

    [Test]
    public async Task RemovingManyVisualsInABatchKeepsPaintOrderAndIds()
    {
        // Removals leave holes that are closed once before the next frame (a list window shift removes
        // hundreds of rows at a time); commands after a removal, and an id reused at once, must still land.
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        for (int id = 1; id <= 10; id++)
        {
            compositor.Apply(CompositorCommand.Create(id, 0));
            compositor.Apply(CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(id * 10, 0, 5, 5), 0));
            compositor.Apply(CompositorCommand.Set(id, VisualProperty.Fill, new Vector4(1, 1, 1, 1), 0));
        }

        for (int id = 1; id <= 10; id += 2)
        {
            compositor.Apply(CompositorCommand.Remove(id, 0));
        }

        compositor.Apply(CompositorCommand.Set(4, VisualProperty.Bounds, new Vector4(400, 0, 5, 5), 0));
        compositor.Apply(CompositorCommand.Create(3, 0)); // reused: paints last
        compositor.Apply(CompositorCommand.Set(3, VisualProperty.Bounds, new Vector4(300, 0, 5, 5), 0));
        compositor.Apply(CompositorCommand.Set(3, VisualProperty.Fill, new Vector4(1, 1, 1, 1), 0));
        compositor.Apply(CompositorCommand.Remove(7, 0)); // already gone: ignored
        await Assert.That(compositor.VisualCount).IsEqualTo(6);
        compositor.Tick(0);
        compositor.BuildScene(scene, 0);
        var xs = new List<float>();
        foreach (var quad in scene.Quads)
        {
            xs.Add(quad.Bounds.X);
        }

        await Assert.That(string.Join(",", xs)).IsEqualTo("20,400,60,80,100,300");
        await Assert.That(compositor.TryGetBounds(4, 0, out RectF b4)).IsTrue();
        await Assert.That(b4.X).IsEqualTo(400f);
        await Assert.That(compositor.TryGetBounds(5, 0, out _)).IsFalse();
    }

    [Test]
    public async Task PaintOrderIsAStableSortAndEachVisualKeepsItsOwnAnimations()
    {
        // Visuals move when they are sorted by paint order and when removals are compacted; their spring tracks live
        // apart from them, by slot, and must follow. New rows of a list arrive with orders in the middle: the sort
        // must agree with a plain stable sort, ties in the order they were in.
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(5000, 600, 1, 0));
        var rng = new Random(7);
        var alive = new List<int>(); // in the compositor's current order
        var order = new Dictionary<int, int>();
        var x = new Dictionary<int, float>();
        double time = 0;
        int next = 1;
        for (int round = 0; round < 6; round++)
        {
            for (int created = 0; created < 120; created++, next++)
            {
                compositor.Apply(CompositorCommand.Create(next, time));
                compositor.Apply(CompositorCommand.Set(next, VisualProperty.Bounds, new Vector4(next, 0, 1, 1), time));
                compositor.Apply(CompositorCommand.Set(next, VisualProperty.Fill, new Vector4(1, 1, 1, 1), time));
                x[next] = next;
                if (next % 3 == 0)
                {
                    compositor.Apply(CompositorCommand.Animate(
                        next,
                        VisualProperty.Bounds,
                        new Vector4(next + 2000, 0, 1, 1),
                        new SpringSpec(0.2),
                        time));
                    x[next] = next + 2000;
                }

                alive.Add(next);
                order[next] = int.MaxValue; // created last: paints after everything ordered
            }

            foreach (int id in alive.ToArray())
            {
                if (rng.Next(5) == 0)
                {
                    compositor.Apply(CompositorCommand.Remove(id, time));
                    alive.Remove(id);
                }
            }

            foreach (int id in alive)
            {
                order[id] = rng.Next(40); // many ties
                compositor.Apply(CompositorCommand.Order(id, order[id], time));
            }

            var expected = new List<int>(alive);
            expected.Sort((first, second) => order[first] != order[second]
                ? order[first].CompareTo(order[second])
                : alive.IndexOf(first).CompareTo(alive.IndexOf(second)));
            time += 2; // every spring has settled
            compositor.Tick(time);
            compositor.BuildScene(scene, time);
            var got = new List<float>();
            foreach (var quad in scene.Quads)
            {
                got.Add(quad.Bounds.X);
            }

            var want = new List<float>();
            foreach (int id in expected)
            {
                want.Add(x[id]);
            }

            await Assert.That(string.Join(",", got)).IsEqualTo(string.Join(",", want));
            alive = expected;
        }
    }

    [Test]
    public async Task PopupsClosedOverAndOverReuseTheirTrackSlots()
    {
        // A closing popup fades under ghost ids, then is swept away: its spring tracks' slots must come back too,
        // or every menu closed would grow the pool.
        var compositor = new Compositor();
        var scene = new SceneT();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        double time = 0;
        int growths = 0;
        for (int round = 0; round < 200; round++)
        {
            compositor.Apply(CompositorCommand.Create(1, time));
            compositor.Apply(CompositorCommand.Set(1, VisualProperty.Bounds, new Vector4(0, 0, 100, 100), time));
            for (int id = 2; id <= 6; id++)
            {
                compositor.Apply(CompositorCommand.Create(id, time));
                compositor.Apply(CompositorCommand.Clip(id, 1, time));
                compositor.Apply(
                    CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(0, id * 10, 100, 10), time));
            }

            compositor.Tick(time);
            compositor.BuildScene(scene, time);
            compositor.Apply(CompositorCommand.Retire(1, time));
            for (int frame = 0; frame < 200 && (compositor.Tick(time) || compositor.RetiringVisualCount > 0); frame++)
            {
                compositor.BuildScene(scene, time);
                time += 1 / 60.0;
            }

            await Assert.That(compositor.RetiringVisualCount).IsEqualTo(0);
            if (round == 20)
            {
                growths = compositor.CapacityGrowths;
            }
        }

        await Assert.That(compositor.VisualCount).IsEqualTo(0);
        await Assert.That(compositor.CapacityGrowths).IsEqualTo(growths);
    }

    [Test]
    public async Task SnapshotHitTestsTopMostVisible()
    {
        var compositor = WithBox(out _);
        compositor.Apply(CompositorCommand.Create(2, 0));
        compositor.Apply(CompositorCommand.Set(2, VisualProperty.Bounds, new Vector4(50, 50, 100, 100), 0));
        var snap = new PresentationSnapshot();
        compositor.WriteSnapshot(snap, 0);
        await Assert.That(snap.HitTest(75, 75)).IsEqualTo(2);
        await Assert.That(snap.HitTest(10, 10)).IsEqualTo(1);
        await Assert.That(snap.HitTest(500, 500)).IsEqualTo(-1);
    }

    [Test]
    [NotInParallel] // allocation counters: under the full suite on lavapipe the writer thread, which allocates nothing,
    // once in about 50 runs counted 7,712 B with no GC, the unused rest of its first allocation block; never seen run
    // alone
    public async Task SnapshotPublishesWithoutBlockingOrAllocatingWhileTheAppThreadReads()
    {
        // Frame k publishes k % 50 + 1 entries with ids k * 64 + i, all under the point; the top-most hit
        // must therefore satisfy id % 64 == (id / 64) % 50. A torn read (one frame's count with another
        // frame's entries) breaks that.
        var snap = new PresentationSnapshot();
        const int Frames = 200_000;
        void Publish(int frame)
        {
            int count = frame % 50 + 1;
            Span<PresentationSnapshot.Entry> entries = snap.BeginWrite(count);
            for (int i = 0; i < count; i++)
            {
                entries[i] = new PresentationSnapshot.Entry(frame * 64 + i, new RectF(0, 0, 10, 10), 1, RectF.Infinite);
            }

            snap.EndWrite(count);
        }

        for (int frame = 0; frame < 64; frame++)
        {
            Publish(frame); // reach the buffers' high-water mark
        }

        long writerBytes = -1;
        int done = 0;
        var writer = new Thread(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 64; frame < Frames; frame++)
            {
                Publish(frame);
            }

            writerBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Volatile.Write(ref done, 1);
        });
        writer.Start();
        int reads = 0, torn = 0;
        while (Volatile.Read(ref done) == 0)
        {
            int id = snap.HitTest(5, 5);
            reads++;
            if (id < 0 || id % 64 != id / 64 % 50)
            {
                torn++;
            }
        }

        writer.Join();
        await Assert.That(torn).IsEqualTo(0);
        await Assert.That(reads).IsGreaterThan(100);
        await Allocations.AssertNone(writerBytes);
        await Assert.That(snap.HitTest(5, 5)).IsEqualTo((Frames - 1) * 64 + (Frames - 1) % 50);
    }

    [Test]
    public async Task AStretchingIndicatorsFirstMoveStartsFromWhereItIs()
    {
        // A segmented control's pill placed by a page's morph had no trail yet; its first move stretched it out
        // from the corner of the window, since the trail's edges started at zero.
        var (tree, ui, sink) = ScrollChainAndHoverTests.Make();
        ui.Reset(400, 300);
        ui.Box().Id(1).Absolute(200, 150).Size(40, 20).Fill(ColorF.White);
        tree.Update(ui, 0);
        int pill = tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        var to = new System.Numerics.Vector4(260, 150, 40, 20);
        var spring = new CushtyUI.Motion.SpringSpec(0.3, 0);
        sink.Compositor.Apply(CompositorCommand.Animate(pill, VisualProperty.BoundsTrail, to, spring, 0.1));
        sink.Compositor.Apply(CompositorCommand.Animate(pill, VisualProperty.Bounds, to, spring, 0.1));
        var scene = new SceneT();
        for (double time = 0.1; time < 0.5; time += 1.0 / 60)
        {
            sink.Compositor.Tick(time);
            sink.Compositor.BuildScene(scene, time);
            sink.Compositor.TryGetPresented(pill, time, out RectF presented, out _);
            await Assert.That(presented.X).IsGreaterThanOrEqualTo(199.5f);
            await Assert.That(presented.Y).IsEqualTo(150f);
            await Assert.That(presented.Right).IsLessThanOrEqualTo(300.5f);
        }
    }
}
