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
        var parts = new PartStore<StickyDesc>();
        int slot = 0, none = 0;
        float unset = parts[none].Top;
        parts.Of(ref slot).Top = 5;
        parts.Of(ref slot).On = true;
        StickyDesc part = parts[slot];
        await Assert.That(slot).IsNotEqualTo(0);
        await Assert.That(part.Top).IsEqualTo(5);
        await Assert.That(part.On).IsTrue();
        await Assert.That(unset).IsEqualTo(0);
        await Assert.That(parts[none].Top).IsEqualTo(0);
    }

    [Test]
    public async Task APartOfTheNextRenderHasNothingOfTheLast()
    {
        var parts = new PartStore<StickyDesc>();
        int first = 0, second = 0;
        parts.Of(ref first).Top = 5;
        parts.Finish();
        parts.Begin();
        parts.Of(ref second).On = true;
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(parts[second].Top).IsEqualTo(0);
    }

    [Test]
    public async Task PartsKeepTheirSettingsAsMoreAreMadeAndAsTheyAreTrimmed()
    {
        var parts = new PartStore<StickyDesc>();
        for (int expected = 1; expected <= 1000; expected++)
        {
            int slot = 0;
            parts.Of(ref slot).Top = expected;
            await Assert.That(slot).IsEqualTo(expected);
        }

        parts.Finish();
        await Assert.That(parts[1].Top).IsEqualTo(1);
        await Assert.That(parts[1000].Top).IsEqualTo(1000);

        parts.Begin();
        int kept = 0;
        parts.Of(ref kept).Top = 7;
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
}
