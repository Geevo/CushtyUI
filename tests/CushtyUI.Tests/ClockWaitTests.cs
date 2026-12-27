using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>Counts down from a command, waiting on the window's clock, and ticks for ever from another.</summary>
internal sealed partial class CountdownApp : App
{
    public List<(int Left, double At)> Seen { get; } = [];
    public int Ticks { get; private set; }
    private int _left = 3;

    [Command]
    private async void Start()
    {
        while (_left > 0)
        {
            await WaitAsync(1);
            _left--;
        }
    }

    [Command]
    private async void Tick()
    {
        using var second = new PeriodicTimer(TimeSpan.FromSeconds(1), Context.Clock);
        while (await second.WaitForNextTickAsync())
        {
            Ticks++;
        }
    }

    // As code that knows nothing of the app's thread waits.
    private async Task WaitAsync(double seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds / 2), Context.Clock).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(seconds / 2), Context.Clock).ConfigureAwait(false);
    }

    protected override void Render()
    {
        if (Seen.Count == 0 || Seen[^1].Left != _left)
        {
            Seen.Add((_left, Now));
        }

        Text($"{_left} left");
        Button("Start", StartCommand);
        Button("Tick", TickCommand);
    }
}

/// <summary>
/// What waits on the window's clock (<c>Task.Delay(span, Context.Clock)</c>) follows a test's and a recording's, not
/// real time.
/// </summary>
public class ClockWaitTests
{
    private static HeadlessHost Open(FontLibrary fonts, CountdownApp app, bool render = false)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 200, Height = 160, Fonts = fonts, Render = render });
        host.Settle();
        return host;
    }

    [Test]
    public async Task ACommandWaitingOnTheClockIsWaitedForByMovingIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CountdownApp();
        using HeadlessHost host = Open(fonts, app);
        double from = host.Now;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        host.Click("Start");
        host.Settle();
        double real = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;

        await Assert.That(string.Join(" ", app.Seen.Select(seen => seen.Left))).IsEqualTo("3 2 1 0");
        await Assert.That(app.Seen[1].At - from).IsBetween(0.9999, 1.0001);
        await Assert.That(app.Seen[3].At - from).IsBetween(2.9999, 3.0001);
        await Assert.That(real).IsLessThan(2.5); // three seconds of the app's time, not of ours
    }

    [Test]
    public async Task AFilmShowsTheWaitAtItsOwnTimeAndIsNotHeldUpByIt()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new CountdownApp();
        using HeadlessHost host = Open(fonts, app, render: true);
        string folder = Path.Combine(Path.GetTempPath(), $"cushtyui-countdown-{Guid.NewGuid():N}");
        try
        {
            using Recording film = host.Record(folder, fps: 20);
            film.Click("Start");
            host.Settle();
            await Assert.That(app.Seen[^1].Left).IsEqualTo(3); // half a second at most, then the script goes on
            double from = film.Seconds;
            film.Wait(3);
            await Assert.That(app.Seen[^1].Left).IsEqualTo(0);
            await Assert.That(app.Seen[3].At - app.Seen[1].At).IsBetween(1.9999, 2.0001);
            await Assert.That(film.Seconds - from).IsBetween(2.95, 3.05);

            film.Click("Tick"); // which never ends
            film.Wait(3.5);
            await Assert.That(app.Ticks).IsEqualTo(3);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task TimersRunInOrderOnceTheirTimeHasCome()
    {
        var clock = new ManualAnimationClock(start: 5);
        var ran = new List<string>();
        using ITimer later = clock.CreateTimer(_ => ran.Add("later"), null, Seconds(2), Timeout.InfiniteTimeSpan);
        using ITimer often = clock.CreateTimer(_ => ran.Add("often"), null, Seconds(1), Seconds(0.8));
        using ITimer never = clock.CreateTimer(_ => ran.Add("never"), null, Seconds(1), Timeout.InfiniteTimeSpan);
        never.Dispose();
        long began = clock.GetTimestamp();
        DateTimeOffset date = clock.GetUtcNow();

        clock.Advance(0.9);
        await Assert.That(ran.Count).IsEqualTo(0);
        clock.Advance(1.2);
        await Assert.That(string.Join(" ", ran)).IsEqualTo("often often later");
        await Assert.That(clock.GetElapsedTime(began).TotalSeconds).IsBetween(2.0999, 2.1001);
        await Assert.That((clock.GetUtcNow() - date).TotalSeconds).IsBetween(2.0999, 2.1001);
        await Assert.That(never.Change(Seconds(1), Seconds(1))).IsFalse();
    }

    // A time limit is given to something else that is waited for: moving the clock would only bring the limit on.
    [Test]
    public async Task ATimeLimitIsNotAWait()
    {
        var clock = new ManualAnimationClock();
        using var limit = new CancellationTokenSource(Seconds(1), clock);
        await Assert.That(clock.IsAwaited).IsFalse();
        Task wait = Task.Delay(Seconds(2), clock);
        await Assert.That(clock.IsAwaited).IsTrue();
        clock.Advance(1);
        await Assert.That(limit.IsCancellationRequested).IsTrue();
        clock.Advance(1);
        await wait;
        await Assert.That(clock.IsAwaited).IsFalse();
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);
}
