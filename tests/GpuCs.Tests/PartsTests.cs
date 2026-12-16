using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using GpuCs.Hosting;
using GpuCs.UI;

namespace GpuCs.Tests;

// An element's record has what every element has, and each feature's settings are a part, kept apart and only for the
// elements that use it. The record is cleared for every element on every render, so its size is every page's cost.
public class PartsTests
{
    // Identity, tree, layout, paint, text, state and a slot a feature: a feature's own settings go in its part.
    private const int MostRecordBytes = 640;

    [Test]
    public async Task AnElementsRecordHoldsNoFeaturesSettings()
    {
        await Assert.That(Unsafe.SizeOf<ElementDesc<Command>>()).IsLessThanOrEqualTo(MostRecordBytes);
    }

    [Test]
    public async Task APartIsMadeByItsFirstSettingAndReadsDefaultsWithout()
    {
        var parts = new PartStore<StickyDesc>(Features.Sticky);
        Features given = Features.None;
        int slot = 0, none = 0;
        float unset = parts[none].Top;
        parts.Of(ref slot, ref given).Top = 5;
        parts.Of(ref slot, ref given).On = true;
        StickyDesc part = parts[slot];
        await Assert.That(slot).IsNotEqualTo(0);
        await Assert.That(given).IsEqualTo(Features.Sticky);
        await Assert.That(part.Top).IsEqualTo(5);
        await Assert.That(part.On).IsTrue();
        await Assert.That(unset).IsEqualTo(0);
        await Assert.That(parts[none].Top).IsEqualTo(0);
    }

    [Test]
    public async Task APartOfTheNextRenderHasNothingOfTheLast()
    {
        var parts = new PartStore<StickyDesc>(Features.Sticky);
        Features given = Features.None;
        int first = 0, second = 0;
        parts.Of(ref first, ref given).Top = 5;
        parts.Finish();
        parts.Begin();
        parts.Of(ref second, ref given).On = true;
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(parts[second].Top).IsEqualTo(0);
    }

    [Test]
    public async Task PartsKeepTheirSettingsAsMoreAreMadeAndAsTheyAreTrimmed()
    {
        var parts = new PartStore<StickyDesc>(Features.Sticky);
        Features given = Features.None;
        for (int expected = 1; expected <= 1000; expected++)
        {
            int slot = 0;
            parts.Of(ref slot, ref given).Top = expected;
            await Assert.That(slot).IsEqualTo(expected);
        }

        parts.Finish();
        await Assert.That(parts[1].Top).IsEqualTo(1);
        await Assert.That(parts[1000].Top).IsEqualTo(1000);

        parts.Begin();
        int kept = 0;
        parts.Of(ref kept, ref given).Top = 7;
        parts.Finish();
        parts.Trim();
        await Assert.That(parts[kept].Top).IsEqualTo(7);
    }

    // One left out is never begun again: it grows every render, and holds all it was ever given.
    [Test]
    public async Task EveryPartIsBegunFinishedAndTrimmed()
    {
        if (Allocations.Measured)
        {
            Skip.Test("reads the stores by reflection, which NativeAOT trims");
        }

        var ui = new Ui<Command>();
        const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = typeof(Ui<Command>);
        PartStore[] all = (PartStore[])type.GetProperty("AllParts", Members)!.GetValue(ui)!;
        PartStore[] stores =
        [
            .. type.GetFields(Members)
                .Where(field => field.FieldType.IsSubclassOf(typeof(PartStore)))
                .Select(field => (PartStore)field.GetValue(ui)!),
        ];
        await Assert.That(stores.Length).IsGreaterThan(0);
        await Assert.That(stores.Except(all).Count()).IsEqualTo(0);

        // Two marked alike, or one with no mark, and the tree would pass over what an element was given.
        Features marked = Features.None;
        foreach (PartStore store in stores)
        {
            await Assert.That(BitOperations.IsPow2((uint)store.Feature)).IsTrue();
            await Assert.That(store.Feature & marked).IsEqualTo(Features.None);
            marked |= store.Feature;
        }

        await Assert.That(marked).IsEqualTo(Features.All);
    }

    private sealed class TaggedApp : ComponentApp
    {
        public object? Held;

        protected override void Render()
        {
            var box = Box(id: 1, role: Role.Button, label: "Box").Width(100).Height(40);
            if (Held != null)
            {
                box.Tag(Held);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Hold(TaggedApp app)
    {
        app.Held = new object();
        return new WeakReference(app.Held);
    }

    [Test]
    public async Task APartTakenAwayLetsGoOfWhatItHeld()
    {
        var app = new TaggedApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        await Assert.That(held.IsAlive).IsTrue();

        app.Held = null;
        app.Invalidate();
        host.Settle();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Assert.That(held.IsAlive).IsFalse();
    }

    private sealed class ReusedApp : ComponentApp
    {
        public object? Held;
        public bool Plain;

        protected override void Render()
        {
            if (Held is { } held)
            {
                Box(id: 1).Width(100).Height(40).OnClick(Command.Of(held, static target => _ = target.ToString()));
            }

            if (Plain)
            {
                Box(id: 2).Width(100).Height(40);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Hold(ReusedApp app)
    {
        app.Held = new object();
        return new WeakReference(app.Held);
    }

    [Test]
    public async Task ARemovedElementLetsGoOfItsHandlersThoughNothingTakesItsPlace()
    {
        var app = new ReusedApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        await Assert.That(held.IsAlive).IsTrue();

        app.Held = null;
        app.Invalidate();
        host.Settle();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Assert.That(held.IsAlive).IsFalse();
    }

    // A new element takes the place in the tree's arrays of one that went. With no handler to store, it
    // must still be rid of the one it finds there.
    [Test]
    public async Task AnElementInARemovedOnesPlaceHasNothingOfIt()
    {
        var app = new ReusedApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        await Assert.That(held.IsAlive).IsTrue();

        app.Held = null;
        app.Invalidate();
        host.Settle();
        app.Plain = true;
        app.Invalidate();
        host.Settle();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Assert.That(held.IsAlive).IsFalse();
    }
}
