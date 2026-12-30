using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

/// <summary>
/// A command posted on the app's thread while the loop waits for an event: a notification icon's window or a timer of
/// the app's own is called from inside that wait, and no event may come after it.
/// </summary>
[NotInParallel]
public sealed partial class PostInWaitTests
{
    private static WaitingApp? s_app;

    [Test]
    [SupportedOSPlatform("windows")]
    public async Task ItRunsAtOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("a timer of Windows' own");
        }

        var app = new WaitingApp();
        s_app = app;
        int exit = -1;
        var runner = new Thread(() => exit = DesktopHost.Run(
            app, new WindowOptions { Title = "waiting test", Width = 320, Height = 200 },
            new DesktopOptions { LiveStats = false }))
        {
            IsBackground = true,
        };
        runner.Start();
        await Assert.That(runner.Join(TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(app.Waited).IsLessThan(0.5);
    }

    private sealed partial class WaitingApp : App
    {
        private const uint FiresAfter = 1500; // ms, when the window has long been at rest
        private long _posted;

        public WaitingApp() => Post(StartCommand);

        /// <summary>How long the command waited, in seconds.</summary>
        public double Waited { get; private set; } = double.PositiveInfinity;

        public void PostFromTimer()
        {
            _posted = Stopwatch.GetTimestamp();
            Post(ArrivedCommand);
        }

        protected override void Render() => Text("At rest");

        [Command]
        private void Start()
        {
            WindowsTimer.Start(FiresAfter);
            Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Post(StopCommand), TaskScheduler.Default);
        }

        [Command]
        private void Arrived()
        {
            Waited = Stopwatch.GetElapsedTime(_posted).TotalSeconds;
            Quit();
        }

        [Command]
        private void Stop() => Quit();
    }

    // Called as the system's messages are sent on, inside the wait, on the app's thread.
    private static unsafe partial class WindowsTimer
    {
        public static void Start(uint after) => SetTimer(0, 0, after, &Fired);

        [UnmanagedCallersOnly]
        private static void Fired(nint window, uint message, nuint id, uint time)
        {
            KillTimer(0, id);
            s_app!.PostFromTimer();
        }

        [LibraryImport("user32.dll")]
        private static partial nuint SetTimer(
            nint window, nuint id, uint after, delegate* unmanaged<nint, uint, nuint, uint, void> fired);

        [LibraryImport("user32.dll")]
        private static partial int KillTimer(nint window, nuint id);
    }
}
