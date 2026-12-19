using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The live script drives a real window at a real pace; here it drives a headless one on its clock, so what each
// command posts can be checked.
public class LiveScriptTests
{
    internal readonly record struct LMsg(int Id);

    private sealed class ListApp : App<LMsg>
    {
        public readonly TextEditor Editor = new(64);
        protected override void Render()
        {
            Root.Pad(10).Gap(10);
            TextField(Editor, "Field").Id(1).Width(300);
            using var list = Column().Id(2).Role(Role.List).Label("Rows")
                .Height(300).Virtualize(1000, 30).Scrollbars();
            foreach (int row in list.RowsOnScreen)
            {
                Text($"Row {row}").Id(row).Height(30);
            }
        }
        protected override void Update(UiContext ui, LMsg msg) { }
    }

    internal sealed class FarApp : App<LMsg>
    {
        public int Clicks;
        protected override void Render()
        {
            using (Column().Id(1).Height(300).Scroll())
            {
                Box().Id(1).Height(1500).Role(Role.Decoration);
                Button("Far", new LMsg(1)).Id(2);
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

        await Assert.That(app.Editor.Text.ToString()).IsEqualTo("a");
        await Assert.That(Shows(host, "Row 0")).IsFalse(); // 60 ticks of 40 px: far down the list
        await Assert.That(resets).IsEqualTo(1);
        await Assert.That(host.QuitRequested).IsTrue();
        await Assert.That(script.Failed).IsFalse();
    }

    // With no seconds the text is typed once, an address with its slashes and colons whole, however fast; with them,
    // the seconds are not typed.
    [Test]
    public async Task TypesTheTextOnceOrForTheSecondsGiven()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        // Faster than the frames come: every character is typed all the same.
        var script = LiveScript.Parse(
            """click "Field"; type "http://127.0.0.1:8765/?a b" cps=1000; wait 0.5; quit""");
        Run(host, app, script);

        await Assert.That(script.Failed).IsFalse();
        await Assert.That(app.Editor.Text.ToString()).IsEqualTo("http://127.0.0.1:8765/?a b");

        var again = new ListApp();
        using var host2 = new HeadlessHost(again, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host2.Settle();
        Run(host2, again, LiveScript.Parse("""click "Field"; type "xy" 0.35 cps=10; wait 0.5; quit"""));

        await Assert.That(again.Editor.Text.ToString()).IsEqualTo("xyxy");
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
internal sealed partial class SlowWorkPage : App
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

    protected override void Render()
    {
        Root.Pad(10).Gap(10);
        if (_heavy)
        {
            Thread.Sleep(30);
        }

        Button("Quick", QuickOneCommand, id: 1);
        Button("Slow", SlowCommand, id: 2);
    }
}
