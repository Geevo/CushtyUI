using GpuCs.Hosting;
using System.Globalization;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page asks for its timers in Render, as it describes its elements: At runs a command at a time, RenderAt renders at
// one, RenderNextFrame renders at the next frame. Before, an app overrode NextTick and OnTick, each handed a UiContext,
// and the Gallery gathered its pages' timers into one by hand.
public class TimerTests
{
    [Test]
    public async Task ACommandRunsWhenTheClockReachesItsTime()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UploadApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        double start = host.Now;
        await Assert.That(app.Steps).IsEqualTo(0);

        host.Advance(0.45);
        await Assert.That(app.Steps).IsEqualTo(2); // at 0.2 s and 0.4 s

        host.Advance(1);
        await Assert.That(app.Steps).IsEqualTo(UploadApp.AllSteps); // done: the page asks for no more
        await Assert.That(app.Shown).IsEqualTo("Uploaded");
        await Assert.That(app.LastStepAt - start).IsEqualTo(UploadApp.AllSteps * UploadApp.Step).Within(0.02);
    }

    [Test]
    public async Task ACommandThatLeavesItsTimeAsItWasRunsOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new StuckApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Advance(1);
        await Assert.That(app.Runs).IsEqualTo(1);
    }

    [Test]
    public async Task APageNotShownHasNoTimer()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new UploadApp { Hidden = true };
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        host.Advance(1);
        await Assert.That(app.Steps).IsEqualTo(0);
    }

    [Test]
    public async Task APageRendersAtTheTimeItAsks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ClockApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        int before = app.Renders;
        host.Advance(3.05, frameInterval: 0.05);
        await Assert.That(app.Renders - before).IsEqualTo(3); // once a second, not each frame
    }

    [Test]
    public async Task APageRendersEachFrameWhileItAsks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LiveApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        int before = app.Renders;
        host.Advance(10 / 60.0);
        await Assert.That(app.Renders - before).IsEqualTo(11); // ten frames, and the pump Advance starts with

        app.Live = false;
        host.Advance(1 / 60.0); // the render that sees it asks for no more
        before = app.Renders;
        host.Advance(10 / 60.0);
        await Assert.That(app.Renders - before).IsEqualTo(0);
    }

    // RenderNextFrame was a timer due at once: on the desktop the app's thread rendered again as soon as it had
    // rendered, 375 times a second for a 240 Hz display, a whole core spent on frames no one saw. The next render now
    // waits for the frame the last one made to be under way, the clock asking for nothing meanwhile.
    [Test]
    public async Task ARenderForTheNextFrameWaitsForTheFrameNotTheClock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LiveApp();
        using HeadlessHost host = CommandTests.Open(app, fonts);
        host.Settle();
        await Assert.That(app.NextTimer(host.Ui)).IsEqualTo(double.PositiveInfinity);
        await Assert.That(app.AwaitsNextFrame).IsTrue();

        int before = app.Renders;
        host.Pump(); // the frame the render made is under way
        await Assert.That(app.Renders - before).IsEqualTo(1);
    }
}

/// <summary>An upload taking a step each 0.2 s until done, the page asking for the next as it renders.</summary>
internal sealed partial class UploadApp : ComponentApp
{
    public const int AllSteps = 5;
    public const double Step = 0.2;
    public int Steps;
    public double LastStepAt;
    public string Shown = "";
    public bool Hidden;
    private double _next = double.NaN;

    [Command]
    private void TakeStep()
    {
        Steps++;
        LastStepAt = Now;
        _next = Steps < AllSteps ? Now + Step : double.PositiveInfinity;
    }

    protected override void Render()
    {
        if (double.IsNaN(_next))
        {
            _next = Now + Step;
        }

        Shown = Steps == AllSteps ? "Uploaded" : "Uploading";
        Text(Shown);
        if (!Hidden)
        {
            At(_next, TakeStepCommand);
        }
    }
}

/// <summary>A timer whose command changes nothing the time is worked out from.</summary>
internal sealed partial class StuckApp : ComponentApp
{
    public int Runs;

    [Command]
    private void Run() => Runs++;

    protected override void Render()
    {
        Text("Stuck");
        At(0, RunCommand);
    }
}

/// <summary>A clock: a render each second.</summary>
internal sealed class ClockApp : ComponentApp
{
    public int Renders;

    protected override void Render()
    {
        Renders++;
        Text(CultureInfo.InvariantCulture, $"{Math.Floor(Now)} s");
        RenderAt(Math.Floor(Now) + 1);
    }
}

/// <summary>Something that changes every frame while it's live.</summary>
internal sealed class LiveApp : ComponentApp
{
    public int Renders;
    public bool Live = true;

    protected override void Render()
    {
        Renders++;
        Text("Live");
        if (Live)
        {
            RenderNextFrame();
        }
    }
}
