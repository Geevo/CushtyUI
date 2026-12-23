using GpuCs.Hosting;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// Sends something that takes as long as the test likes, and counts by a timer that never stops.
internal sealed partial class SendingApp : App
{
    public readonly TaskCompletionSource Reply = new();
    public bool Sending;
    public int Ticks;
    private double _next;

    protected override void Render()
    {
        using (Content("Sending").Pad(12).Gap(8))
        {
            Button("Send", SendCommand);
            if (Sending)
            {
                Text("Waiting for the reply");
            }

            At(_next, TickCommand);
        }
    }

    [Command]
    private async void Send()
    {
        Sending = true;
        await Reply.Task;
        Sending = false;
    }

    [Command]
    private void Tick()
    {
        Ticks++;
        _next = Now + 0.05;
    }
}

/// <summary>Waiting for real time, or for something to be so, while the app's own work and timers go on.</summary>
[NotInParallel]
public class WaitTests
{
    private static HeadlessHost Open(App app, FontLibrary fonts, string? language = null) => new(
        app,
        new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts, Render = false, Language = language });

    [Test]
    public async Task AScriptsWaitShowsThePageWhileItsWorkRuns()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SendingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Pump();
        var output = new StringWriter();
        int code = HeadlessScript.Execute(
            host,
            new StringReader("click \"Send\" nosettle\nwait 0.3\nexpect \"Waiting for the reply\" present\n"),
            output,
            interactive: false);
        await Assert.That(code).IsEqualTo(0).Because(output.ToString());
        await Assert.That(app.Sending).IsTrue();
        await Assert.That(app.Ticks).IsGreaterThan(1).Because("the app's clock goes with the time waited");
        app.Reply.SetResult();
    }

    [Test]
    public async Task WaitForStopsAsSoonAsItIsSo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SendingApp();
        using HeadlessHost host = Open(app, fonts);
        host.Pump();
        host.WaitFor(() => app.Ticks >= 2);
        await Assert.That(app.Ticks).IsEqualTo(2);
        TimeoutException? late = await Assert.That(() => host.WaitFor(() => app.Sending, maxSeconds: 0.05))
            .Throws<TimeoutException>();
        await Assert.That(late!.Message).Contains("app.Sending");
    }

    [Test]
    public async Task AHostsLanguageIsPutBackWhenItGoes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        AppLanguage.Set("en");
        string during;
        using (HeadlessHost host = Open(new MirroredApp(), fonts, "pseudo-rtl"))
        {
            host.Settle();
            during = AppLanguage.Current;
            float first = host.Find("First", Role.Button).Bounds.X;
            await Assert.That(first).IsGreaterThan(host.Find("Second", Role.Button).Bounds.X);
        }

        await Assert.That(during).IsEqualTo("pseudo-rtl");
        await Assert.That(AppLanguage.Current).IsEqualTo("en");
    }
}
