using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Scene;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

/// <summary>What only some of a window's visuals have, kept apart from the visuals.</summary>
public class CompositorSidesTests
{
    [Test]
    public async Task AnItemIsBlankWhenTakenAndWhenThereIsNone()
    {
        var table = new SideTable<int>(7);
        await Assert.That(table[0]).IsEqualTo(7);

        int first = table.Take();
        await Assert.That(first).IsEqualTo(1);
        await Assert.That(table[first]).IsEqualTo(7);
        table[first] = 42;
        table.Free(first);
        await Assert.That(table.Count).IsEqualTo(0);

        await Assert.That(table.Take()).IsEqualTo(first);
        await Assert.That(table[first]).IsEqualTo(7);
        table.Free(0); // none to give back
        await Assert.That(table.Take()).IsEqualTo(2);
    }

    [Test]
    public async Task ATableGrownForABusierMomentKeepsOnlyWhatIsStillUsed()
    {
        var table = new SideTable<int>(7);
        int[] items = [.. Enumerable.Range(0, 1000).Select(_ => table.Take())];
        foreach (int item in items)
        {
            table[item] = item;
        }

        int grown = table.Capacity;
        await Assert.That(table.HoldsTooMany).IsFalse();
        foreach (int item in items.Skip(3))
        {
            table.Free(item);
        }

        await Assert.That(table.HoldsTooMany).IsTrue();
        int[] had = table.StartOver();
        int[] kept = [table.Keep(had[items[2]]), table.Keep(had[items[0]]), table.Keep(had[items[1]])];

        await Assert.That(table.Capacity).IsLessThan(grown);
        await Assert.That(table.Count).IsEqualTo(3);
        await Assert.That(table[0]).IsEqualTo(7);
        await Assert.That(kept.Select(item => table[item]).SequenceEqual([items[2], items[0], items[1]])).IsTrue();
    }

    [Test]
    public async Task APlainVisualHasNothingApart()
    {
        var compositor = new Compositor();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        AddBox(compositor, 1);
        compositor.Apply(CompositorCommand.Rects(1, 0, 0));
        compositor.BuildScene(new SceneT(), 0);

        (int details, int extras, int transforms, _) = compositor.Sides;
        await Assert.That((details, extras, transforms)).IsEqualTo((0, 0, 0));
    }

    [Test]
    public async Task ARemovedVisualGivesBackWhatItHad()
    {
        var compositor = new Compositor();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        AddBox(compositor, 1);
        AddLooks(compositor, 1);
        (int details, int extras, int transforms, _) = compositor.Sides;
        await Assert.That((details, extras, transforms)).IsEqualTo((1, 1, 1));

        compositor.Apply(CompositorCommand.Remove(1, 0));
        (details, extras, transforms, _) = compositor.Sides;
        await Assert.That((details, extras, transforms)).IsEqualTo((0, 0, 0));
    }

    // Shadows, gradients and turns are renumbered as the tables close up: each stays with its own visual.
    [Test]
    public async Task ATrimKeepsEachVisualsLooks()
    {
        const int Boxes = 400;
        var compositor = new Compositor();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        for (int id = 1; id <= Boxes; id++)
        {
            AddBox(compositor, id);
            AddLooks(compositor, id);
        }

        for (int id = 1; id <= Boxes; id++)
        {
            if (id % 100 != 0)
            {
                compositor.Apply(CompositorCommand.Remove(id, 0));
            }
        }

        var before = new SceneT();
        compositor.BuildScene(before, 0);
        int room = compositor.Sides.ExtraRoom;
        compositor.Trim();
        var after = new SceneT();
        compositor.BuildScene(after, 0);

        await Assert.That(compositor.Sides).IsEqualTo((4, 4, 4, compositor.Sides.ExtraRoom));
        await Assert.That(compositor.Sides.ExtraRoom).IsLessThan(room);
        await Assert.That(before.QuadCount).IsGreaterThan(4);
        await Assert.That(Bytes(after.Quads).SequenceEqual(Bytes(before.Quads))).IsTrue();
        await Assert.That(Bytes(after.Transforms).SequenceEqual(Bytes(before.Transforms))).IsTrue();
    }

    // A row millions of px down: an offset kept as a float while still would be off by up to half a px.
    [Test]
    public async Task AStillScrollOffsetIsExactFarDown()
    {
        const double Offset = 12_345_678.25;
        var channels = new VisualChannels(new double[VisualChannels.Count]);
        int slot = channels.Take();
        for (int channel = VisualChannels.FirstExact; channel < VisualChannels.Count; channel++)
        {
            channels[slot][channel].Snap(Offset);
            await Assert.That(channels[slot][channel].Value(0)).IsEqualTo(Offset);
        }

        await Assert.That(channels.Moving).IsEqualTo(0);
    }

    private static byte[] Bytes<T>(ReadOnlySpan<T> items)
        where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.AsBytes(items).ToArray();

    private static void AddBox(Compositor compositor, int id)
    {
        compositor.Apply(CompositorCommand.Create(id, 0));
        compositor.Apply(CompositorCommand.Set(id, VisualProperty.Bounds, new Vector4(id, 10, 100, 100), 0));
        compositor.Apply(CompositorCommand.Set(id, VisualProperty.Fill, new Vector4(1, 0, 0, 1), 0));
    }

    private static void AddLooks(Compositor compositor, int id)
    {
        compositor.Apply(CompositorCommand.Set(id, VisualProperty.Shadow, new Vector4(0, 2, id % 32, 1), 0));
        compositor.Apply(CompositorCommand.Set(id, VisualProperty.ShadowColor, new Vector4(0, 0, 0, 0.5f), 0));
        compositor.Apply(CompositorCommand.Set(id, VisualProperty.Rotation, new Vector4(id / 10f, 0.5f, 0.5f, 0), 0));
        compositor.Apply(CompositorCommand.ScrollExtent(id, 100, 1000 + id, 6));
    }
}
