using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The live script drives a real window at a real pace; here it drives a headless one on its clock, so what each
// command posts can be checked.
public class LiveScriptTests
{
    internal readonly record struct LMsg(int Id);

    private sealed class ListApp : UiApp<LMsg>
    {
        public readonly TextEditor Field = new(64);
        protected override void Render(Ui<LMsg> ui)
        {
            ui.Root.Pad(10).Gap(10);
            ui.TextField(Field, "Field").Id(1).Width(300);
            using var list = ui.Column().Id(2).Role(Role.List).Label("Rows")
                .Height(300).Virtualize(1000, 30).Scrollbars();
            VirtualWindow rows = list.RowsOnScreen;
            for (int i = rows.First; i < rows.End; i++)
            {
                ui.Text($"Row {i}").Id(i).Height(30);
            }
        }
        protected override void Update(UiContext ui, LMsg msg) { }
    }

    internal sealed class FarApp : UiApp<LMsg>
    {
        public int Clicks;
        protected override void Render(Ui<LMsg> ui)
        {
            using (ui.Column().Id(1).Height(300).Scroll())
            {
                ui.Box().Id(1).Height(1500).Role(Role.Decoration);
                ui.Button("Far", new LMsg(1)).Id(2);
            }
        }
        protected override void Update(UiContext ui, LMsg msg) => Clicks++;
    }

    // Steps the script and the host on the script's own times, as DesktopHost's loop does, for at most a minute.
    private static int Run(HeadlessHost host, AppBase app, LiveScript script)
    {
        int resets = 0;
        double end = host.Now + 60;
        IInspected? inspected = app as IInspected;
        script.Bind(app.SemanticTree, () => 0, () => resets++, inspected != null ? inspected.Reveal : null, inspected);
        while (host.Now < end && !host.QuitRequested)
        {
            script.Step(host.Ui);
            host.Pump();
            if (double.IsPositiveInfinity(script.Due))
            {
                break;
            }

            host.Clock.Set(Math.Max(host.Now + 0.001, Math.Min(script.Due, host.Now + 1 / 60.0)));
        }

        return resets;
    }

    private static bool Shows(HeadlessHost host, string name) => host.Semantics().Any(node => node.Name == name);

    [Test]
    public async Task ClicksTypesAndWheelsAtItsOwnPace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(Shows(host, "Row 0")).IsTrue();

        // Three keystrokes in 0.09 s at 30 a second: a, b and Backspace. Then a second of wheel ticks at 60 Hz.
        var script = LiveScript.Parse(
            """click "Field"; type "ab\b" 0.09; measure; wheel "Rows" 1 dy=40 flip=10; wait 1; quit""");
        int resets = Run(host, app, script);

        await Assert.That(app.Field.Text.ToString()).IsEqualTo("a");
        await Assert.That(Shows(host, "Row 0")).IsFalse(); // 60 ticks of 40 px: far down the list
        await Assert.That(resets).IsEqualTo(1);
        await Assert.That(host.QuitRequested).IsTrue();
        await Assert.That(script.Failed).IsFalse();
    }

    // The report names the slowest command by its [Command] method, and the slowest Render with the command before it.
    [Test]
    public async Task TheReportNamesTheSlowestCommandAndRender()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SlowWorkPage();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        var script = LiveScript.Parse("""measure; click "Quick"; click "Slow"; click "Quick"; wait 0.1; quit""");
        using var report = new StringWriter();
        script.Output = report;
        Run(host, app, script);

        string text = report.ToString();
        await Assert.That(script.Failed).IsFalse();
        await Assert.That(text).Contains("[live] slowest command: SlowWorkPage.Slow, ");
        await Assert.That(text).Contains(" ms, after SlowWorkPage.Slow");
        await Assert.That(app.Quick).IsEqualTo(2);
    }

    // Dragging a long list's scrollbar thumb up and down, the pointer moving a thousand times a second as a real
    // mouse's does, allocates nothing once warm: no frame, no move and no hit test of the script's own.
    [Test]
    [NotInParallel] // allocation counters
    public async Task DraggingTheThumbAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode list = host.Find("Rows", Role.List);
        float x = list.Bounds.Right - 5, y = list.Bounds.Y + 10, travel = list.Bounds.Height - 40;
        host.PointerMove(x, y);
        host.PointerDown(x, y);
        void Sweep()
        {
            for (int i = 0; i <= 100; i++)
            {
                host.PointerMove(x, y + travel * (0.5f - 0.5f * MathF.Cos(i * MathF.PI / 50)));
                if (i % 4 == 0)
                {
                    host.Pump();
                }

                host.Ui.HitTest(list.Bounds.X + 30, list.Bounds.Y + 20);
            }
        }

        Sweep();
        Sweep();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++)
        {
            Sweep();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        host.PointerUp(x, y);
        await Assert.That(Shows(host, "Row 0")).IsTrue(); // back where it began
        await Allocations.AssertNone(bytes);
    }

    [Test]
    public async Task WaitsForAnElementThenFails()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        double start = host.Now;
        var script = LiveScript.Parse("""click "Nowhere"; quit""");
        Run(host, app, script);
        await Assert.That(script.Failed).IsTrue();
        await Assert.That(host.QuitRequested).IsTrue();
        await Assert.That(host.Now - start).IsGreaterThanOrEqualTo(2.0); // looked again for two seconds first

        var unknown = LiveScript.Parse("hop 3");
        var app2 = new ListApp();
        using var host2 = new HeadlessHost(app2, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        Run(host2, app2, unknown);
        await Assert.That(unknown.Failed).IsTrue();
    }

    [Test]
    public async Task ScrollsWhatItClicksIntoViewFirst()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FarApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        var script = LiveScript.Parse("""click "Far" button; wait 0.5; quit""");
        Run(host, app, script);
        await Assert.That(script.Failed).IsFalse();
        await Assert.That(app.Clicks).IsEqualTo(1);
    }
}

// A quick command and a slow one, whose render after is slow too.
internal sealed partial class SlowWorkPage : UiApp
{
    public int Quick;
    private bool _heavy;

    [Command]
    private void QuickOne()
    {
        Quick++;
        _heavy = false;
    }

    [Command]
    private void Slow()
    {
        Thread.Sleep(40);
        _heavy = true;
    }

    protected override void Render(Ui<Command> ui)
    {
        ui.Root.Pad(10).Gap(10);
        if (_heavy)
        {
            Thread.Sleep(30);
        }

        ui.Button("Quick", QuickOneCommand, id: 1);
        ui.Button("Slow", SlowCommand, id: 2);
    }
}
