using System.Runtime.CompilerServices;
using GpuCs.Hosting;
using GpuCs.UI;

namespace GpuCs.Tests;

// The tree stores an element's handlers only where it has one or had one to clear, as storing each kind's empty
// command for every element on every update was a large part of reconciling a page of many labels. A handler taken
// away must still be cleared: the command it kept held its target, alive as long as the element.
public partial class HandlerStoreTests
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

    // An element given one message of every kind, then none.
    private sealed class EveryKindApp : ComponentApp
    {
        public Target? Held;

        protected override void Render()
        {
            var box = Box(id: 1, role: Role.Button, label: "Box").Width(100).Height(40);
            if (Held != null)
            {
                Command command = Command.Of(Held, target => target.Clicks++);
                box.OnClick(command).OnContextMenu(command).OnMiddleClick(command).OnScroll(command);
                box.OnDrop(command).OnFileDrop(command).OnResize(command).OnDismiss(command);
                box.OnSelectAll(command).OnCopy(command);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Hold(EveryKindApp app)
    {
        var target = new Target();
        app.Held = target;
        return new WeakReference(target);
    }

    [Test]
    public async Task EveryKindOfHandlerTakenAwayLetsGoOfItsTarget()
    {
        var app = new EveryKindApp();
        WeakReference held = Hold(app);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 100, Render = false });
        host.Settle();
        app.Held = null;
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

    // A number field for the row selected, its command carrying the row.
    private sealed partial class RowsApp : ComponentApp
    {
        public readonly NumberState Quantity = new(value: 5);
        public readonly ListRows Rows = new(estimate: 20);
        public int Selected = 1;
        public int Changed;
        public int AtEdge;

        public RowsApp() => Rows.Reset(100);

        [Command]
        private void Set(int row) => Changed = row;

        [Command]
        private void Edge(int row) => AtEdge = row;

        protected override void Render()
        {
            using (Column())
            {
                NumberField(Quantity, SetCommand(Selected), id: 1, label: "Quantity").Width(120);
                using (var list = Column(id: 2, label: "Rows").Height(100).Virtualize(Rows, EdgeCommand(Selected)))
                {
                    foreach (int row in list.RowsOnScreen)
                    {
                        Box(id: row).Height(20);
                    }
                }
            }
        }
    }

    // A control's message comes with no flag that it's clickable, and was then stored only as the element was made: a
    // command carrying the row selected ran for the row that was selected first.
    [Test]
    public async Task AControlsCommandIsTheLastRendersNotItsFirst()
    {
        var app = new RowsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        host.Settle();
        host.Click("Quantity");
        host.Key(Keys.Up);
        await Assert.That(app.Changed).IsEqualTo(1);

        app.Selected = 2;
        app.Invalidate();
        host.Settle();
        host.Key(Keys.Up);
        await Assert.That(app.Changed).IsEqualTo(2);
    }

    [Test]
    public async Task AListsEdgeCommandIsTheLastRendersNotItsFirst()
    {
        var app = new RowsApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        host.Settle();
        app.Selected = 2;
        app.Invalidate();
        host.Settle();
        app.AtEdge = 0;
        app.Rows.ShowAtTop(90);
        app.Invalidate();
        host.Settle();
        await Assert.That(app.AtEdge).IsEqualTo(2);
    }
}
