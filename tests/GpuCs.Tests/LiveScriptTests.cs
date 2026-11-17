using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The live script drives a real window at a real pace; here it drives a headless one on its clock, so what each
// command posts can be checked.
public class LiveScriptTests
{
    private readonly record struct LMsg(int Id);

    private sealed class ListApp : UiApp<LMsg>
    {
        public readonly TextEditor Field = new(64);
        protected override void Render(Ui<LMsg> ui)
        {
            ui.Root.Padding(10).Gap(10);
            ui.TextField(Field, "Field").Key(1).Width(300);
            using var rows = ui.Column().Key(2).Height(300).Virtualize(1000, 30).Scrollbars().Role(Role.List).Label("Rows").Begin();
            for (int i = rows.First; i < rows.End; i++) ui.Text($"Row {i}").Key(i).Height(30);
        }
        protected override void Update(UiContext ui, LMsg msg) { }
    }

    private sealed class FarApp : UiApp<LMsg>
    {
        public int Clicks;
        protected override void Render(Ui<LMsg> ui)
        {
            using (ui.Column().Key(1).Height(300).Scroll().Begin())
            {
                ui.Box().Key(1).Height(1500).Role(Role.Decoration);
                ui.Button(new LMsg(1), "Far").Key(2);
            }
        }
        protected override void Update(UiContext ui, LMsg msg) => Clicks++;
    }

    // Steps the script and the host on the script's own times, as DesktopHost's loop does, for at most a minute.
    private static int Run(HeadlessHost host, DesktopApp app, LiveScript script)
    {
        int resets = 0;
        double end = host.Now + 60;
        script.Bind(app.SemanticTree, () => 0, () => resets++, app is IInspected i ? i.Reveal : null);
        while (host.Now < end && !host.QuitRequested)
        {
            script.Step(host.Ui);
            host.Pump();
            if (double.IsPositiveInfinity(script.Due)) break;
            host.Clock.Set(Math.Max(host.Now + 0.001, Math.Min(script.Due, host.Now + 1 / 60.0)));
        }
        return resets;
    }

    private static bool Shows(HeadlessHost host, string name) => host.Semantics().Any(n => n.Name == name);

    [Test]
    public async Task ClicksTypesAndWheelsAtItsOwnPace()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ListApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(Shows(host, "Row 0")).IsTrue();

        // Three keystrokes in 0.09 s at 30 a second: a, b and Backspace. Then a second of wheel ticks at 60 Hz.
        var script = LiveScript.Parse("""click "Field"; type "ab\b" 0.09; measure; wheel "Rows" 1 dy=40 flip=10; wait 1; quit""");
        int resets = Run(host, app, script);

        await Assert.That(app.Field.Text.ToString()).IsEqualTo("a");
        await Assert.That(Shows(host, "Row 0")).IsFalse(); // 60 ticks of 40 px: far down the list
        await Assert.That(resets).IsEqualTo(1);
        await Assert.That(host.QuitRequested).IsTrue();
        await Assert.That(script.Failed).IsFalse();
    }

    // The headless host's click does what the live script's does: an element scrolled out of sight is brought into
    // view and clicked, rather than refused, so a script can press a button far down a page.
    [Test]
    public async Task HeadlessClicksScrollWhatTheyClickIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FarApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Far", Role.Button).Is(SemanticState.Visible)).IsFalse();
        host.Click("Far", Role.Button);
        host.Settle();
        await Assert.That(app.Clicks).IsEqualTo(1);
    }

    private sealed class TwiceApp : UiApp<LMsg>
    {
        public int Clicks, Doubles;
        protected override void Render(Ui<LMsg> ui)
        {
            using (ui.Column().Key(1).Height(300).Scroll().Begin())
            {
                ui.Box().Key(1).Height(1500).Role(Role.Decoration);
                ui.Box().Key(2).Size(80, 40).OnClick(new LMsg(1)).OnDoubleClick(new LMsg(2)).Role(Role.Button).Label("Tile");
            }
        }
        protected override void Update(UiContext ui, LMsg msg) { if (msg.Id == 1) Clicks++; else Doubles++; }
    }

    // A script double-clicks with click ... double, scrolled into view as a single click is: one click, then the
    // second of a double click, as a person's would arrive. Without it a script had no way to reach OnDoubleClick.
    [Test]
    public async Task TheScriptDoubleClicks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TwiceApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("""click "Tile" button double"""), output, false);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(app.Doubles).IsEqualTo(1);
        await Assert.That(app.Clicks).IsEqualTo(2); // each press clicks, as the DOM's click, click, dblclick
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
                if (i % 4 == 0) host.Pump();
                host.Ui.HitTest(list.Bounds.X + 30, list.Bounds.Y + 20);
            }
        }
        Sweep();
        Sweep();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++) Sweep();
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
