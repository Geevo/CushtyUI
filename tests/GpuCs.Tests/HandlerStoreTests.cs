using System.Runtime.CompilerServices;
using GpuCs.Desktop;
using GpuCs.UI;

namespace GpuCs.Tests;

// The tree stores an element's handlers only where it has one or had one to clear, as storing each kind's empty
// command for every element on every update was a large part of reconciling a page of many labels. A handler taken
// away must still be cleared: the command it kept held its target, alive as long as the element.
public class HandlerStoreTests
{
    private sealed class Target
    {
        public int Clicks;
    }

    private sealed class ToggleApp : ComponentApp
    {
        public Target? Held;
        public bool Clickable = true;

        protected override void Render()
        {
            var box = Box(id: 1, role: Role.Button, label: "Box").Width(100).Height(40);
            if (Clickable && Held != null)
            {
                box.OnClick(Command.Of(Held, target => target.Clicks++));
            }
        }
    }

    // Read in a method of its own, so no slot of the test's keeps the target.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Clicks(WeakReference held) => ((Target)held.Target!).Clicks;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Hold(ToggleApp app)
    {
        var target = new Target();
        app.Held = target;
        return new WeakReference(target);
    }

    [Test]
    public async Task AHandlerTakenAwayNoLongerHoldsItsTarget()
    {
        var app = new ToggleApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        await Assert.That(held.IsAlive).IsTrue();

        app.Held = null;
        app.Clickable = false;
        app.Invalidate();
        host.Settle();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Assert.That(held.IsAlive).IsFalse();
    }

    // The live script's report names the slowest command and the last before the slowest render, and kept the
    // commands to do so, holding what they were made on long after the element was gone.
    [Test]
    public async Task AClickedCommandIsNotKeptByTheReport()
    {
        var app = new ToggleApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        host.Click("Box", Role.Button);
        host.Settle();
        await Assert.That(Clicks(held)).IsEqualTo(1);

        app.Held = null;
        app.Clickable = false;
        app.Invalidate();
        host.Settle();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        await Assert.That(held.IsAlive).IsFalse();
    }
}
