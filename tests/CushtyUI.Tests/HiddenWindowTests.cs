using System.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

// A window the app hides and shows (Window.Hide, Window.Show, WindowOptions.Visible): off the screen it draws nothing
// and the app goes on, and it comes back as it was, with the windows it owns.
public partial class HiddenWindowTests
{
    private sealed partial class PageApp : App
    {
        public readonly List<WindowChanges> Heard = [];
        public int Ticks;
        public bool Ticking;
        private double _next;

        public AppWindow Own => Window;

        public override void OnWindowChanged(UiContext ui, WindowChanges changes) => Heard.Add(changes);

        public AppWindow OpenOwned(bool modal)
        {
            var options = new WindowOptions { Title = "Owned", Width = 200, Height = 100, Modal = modal };
            return OpenWindow(new PageApp(), options);
        }

        [Command]
        private void Tick()
        {
            Ticks++;
            _next = Now + 0.1;
        }

        protected override void Render()
        {
            Spinner().Size(24).Label("Loading");
            Text($"{Ticks} ticks");
            if (Ticking)
            {
                At(_next, TickCommand);
            }
        }
    }

    private static HeadlessHost Open(PageApp app, bool visible = true)
    {
        var window = new WindowOptions { Width = 320, Height = 200, Visible = visible };
        return new HeadlessHost(app, new HeadlessOptions { Window = window });
    }

    private static int FramesOver(HeadlessHost host, double seconds)
    {
        int before = host.FramesRendered;
        host.Advance(seconds);
        return host.FramesRendered - before;
    }

    [Test]
    public async Task AHiddenWindowDrawsNothingAndIsToldOnceEachWay()
    {
        var app = new PageApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);
        app.Heard.Clear();

        app.Own.Hide();
        host.Pump();
        await Assert.That(app.Own.IsVisible).IsFalse();
        await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        app.Own.Show();
        host.Pump();
        await Assert.That(app.Own.IsVisible).IsTrue();
        await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);
        await Assert.That(app.Heard.Count(change => change.HasFlag(WindowChanges.Visible))).IsEqualTo(2);
    }

    [Test]
    public async Task AHiddenWindowsTimersGoOn()
    {
        var app = new PageApp { Ticking = true };
        using HeadlessHost host = Open(app);
        host.Settle();
        app.Own.Hide();
        host.Pump();
        int before = app.Ticks;
        host.Advance(1);
        await Assert.That(app.Ticks - before).IsGreaterThanOrEqualTo(9);
    }

    [Test]
    public async Task AWindowOpenedHiddenRunsUnseenUntilShown()
    {
        var app = new PageApp { Ticking = true };
        using HeadlessHost host = Open(app, visible: false);
        host.Pump();
        await Assert.That(app.Own.IsVisible).IsFalse();
        await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        await Assert.That(app.Ticks).IsGreaterThanOrEqualTo(9);

        app.Own.Show();
        host.Pump();
        await Assert.That(app.Own.IsVisible).IsTrue();
        await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);
    }

    // The system shows a window as it's given a state, so a hidden one takes it as it's shown.
    [Test]
    public async Task AStateAskedForWhileHiddenIsTakenAsItIsShown()
    {
        var app = new PageApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        app.Own.Hide();
        host.Pump();
        app.Own.State = WindowState.Maximized;
        host.Pump();
        await Assert.That(app.Own.State).IsEqualTo(WindowState.Normal);
        await Assert.That(app.Own.IsVisible).IsFalse();

        app.Own.Show();
        host.Pump();
        await Assert.That(app.Own.State).IsEqualTo(WindowState.Maximized);
    }

    [Test]
    public async Task OwnedWindowsAreHiddenAndShownWithTheirOwner()
    {
        var app = new PageApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        AppWindow dialog = app.OpenOwned(modal: true);
        AppWindow palette = app.OpenOwned(modal: false);
        host.Pump();
        palette.Hide();
        host.Pump();

        dialog.Hide(); // a modal window isn't hidden by itself: its owner would be left waiting for one unseen
        host.Pump();
        await Assert.That(dialog.IsVisible).IsTrue();

        app.Own.Hide();
        host.Pump();
        await Assert.That(dialog.IsVisible).IsFalse();
        app.Own.Show();
        host.Pump();
        await Assert.That(dialog.IsVisible).IsTrue();
        await Assert.That(palette.IsVisible).IsFalse(); // the app hid this one itself
    }

    // On the desktop: what it presented while shown, hidden and shown again.
    private sealed partial class LiveApp : App
    {
        public readonly List<string> Log = [];
        public bool OpensHidden;
        public WindowState Takes;

        /// <summary>Set to open a dialog over it, watched with it.</summary>
        public LiveApp? Over;

        public void Start() => Post(ScriptCommand);

        [Command]
        private async void Script()
        {
            const int Settle = 1200; // a desktop animates a change of state
            if (OpensHidden)
            {
                await Note("opened");
                Window.Show();
                await Task.Delay(Settle);
            }

            if (Takes != WindowState.Normal)
            {
                Window.State = Takes;
            }

            if (Over != null)
            {
                OpenWindow(Over, new WindowOptions { Title = "Dialog", Width = 200, Height = 100 });
            }

            await Task.Delay(Settle);
            await Note("shown");
            if (Takes == WindowState.Normal)
            {
                Window.Bounds = Window.Bounds; // given its own place again, it stays there
                await Task.Delay(Settle);
            }

            for (int i = 0; i < 2; i++)
            {
                Window.Hide();
                await Task.Delay(Settle);
                await Note("hidden");
                Window.Show();
                await Task.Delay(Settle);
                await Note("shown");
            }

            Quit();
        }

        private async Task Note(string step)
        {
            Task? dialog = Over?.Note(step);
            long before = Context.PresentedFrame;
            await Task.Delay(500);
            await (dialog ?? Task.CompletedTask);
            string drawn = Context.PresentedFrame - before > 5 ? "drawing" : "still";
            string seen = Window.IsVisible ? "visible" : "unseen";
            WindowBounds bounds = Window.Bounds;
            string place = $"{bounds.X:0},{bounds.Y:0} {bounds.Width:0}x{bounds.Height:0}";
            Log.Add($"{step}: {seen}, {drawn}, {Window.State}, {place}");
        }

        protected override void Render()
        {
            Root.Pad(20);
            Spinner().Size(24).Label("Loading");
            Text("Hides and shows");
        }
    }

    private static bool Run(LiveApp app)
    {
        app.Start();
        return Run(app, visible: !app.OpensHidden, () => string.Join("; ", app.Log));
    }

    private static bool Run(App app, bool visible, Func<string> progress)
    {
        int exit = int.MinValue;
        var runner = new Thread(() =>
        {
            try
            {
                var window = new WindowOptions
                {
                    Title = "hiding test",
                    Width = 320,
                    Height = 200,
                    Visible = visible,
                };
                exit = DesktopHost.Run(app, window, new DesktopOptions { LiveStats = false });
            }
            catch (InvalidOperationException)
            {
                exit = -1;
            }
        })
        {
            IsBackground = true, // an app that never quits fails the test rather than holding the run open
        };
        runner.Start();
        if (!runner.Join(TimeSpan.FromSeconds(40)))
        {
            throw new TimeoutException("the app never quit: " + progress());
        }

        return exit == 0;
    }

    [Test]
    [NotInParallel]
    [Arguments(WindowState.Normal, false)]
    [Arguments(WindowState.Maximized, false)]
    [Arguments(WindowState.FullScreen, false)]
    [Arguments(WindowState.Normal, true)]
    public async Task OnTheDesktopItIsHiddenAndComesBackAsItWas(WindowState state, bool opensHidden)
    {
        SkipUndrawn.RequireDrawing();
        var app = new LiveApp { Takes = state, OpensHidden = opensHidden };
        if (!Run(app))
        {
            Skip.Test("no window");
            return;
        }

        string log = string.Join("\n", app.Log);
        if (opensHidden)
        {
            await Assert.That(app.Log[0]).StartsWith("opened: unseen, still");
            app.Log.RemoveAt(0);
        }

        await Assert.That(app.Log[0]).StartsWith($"shown: visible, drawing, {state}");
        await CameBackAsItWas(app.Log, log);
    }

    [Test]
    [NotInParallel]
    public async Task OnTheDesktopADialogIsHiddenAndComesBackWithItsWindow()
    {
        SkipUndrawn.RequireDrawing();
        var app = new LiveApp { Over = new LiveApp() };
        if (!Run(app))
        {
            Skip.Test("no window");
            return;
        }

        string log = string.Join("\n", app.Over.Log);
        await Assert.That(app.Over.Log[0]).StartsWith("shown: visible, drawing");
        await CameBackAsItWas(app.Over.Log, log);
    }

    // Posts a command as it is made, before there is a window to wake.
    private sealed partial class StartingApp : App
    {
        private long _rendered;

        public StartingApp() => Post(BeginCommand);

        /// <summary>Set to open a hidden window of its own once it has begun, which quits in its place.</summary>
        public StartingApp? Opens;

        /// <summary>How long after its first render the command ran, in seconds.</summary>
        public double Waited { get; private set; } = double.PositiveInfinity;

        protected override void Render()
        {
            if (_rendered == 0)
            {
                _rendered = Stopwatch.GetTimestamp();
            }

            Text("Unseen");
        }

        [Command]
        private void Begin()
        {
            Waited = Stopwatch.GetElapsedTime(_rendered).TotalSeconds;
            if (Opens == null)
            {
                Quit();
                return;
            }

            OpenWindow(Opens, new WindowOptions { Title = "Second", Width = 200, Height = 100, Visible = false });
        }
    }

    // The system may send a hidden window no event at all, so what it did as it started can't wait for one.
    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OnTheDesktopAWindowOpenedHiddenGoesOnWithNoEvent(bool second)
    {
        SkipUndrawn.RequireDrawing();
        var app = new StartingApp();
        StartingApp measured = app;
        if (second)
        {
            app.Opens = measured = new StartingApp();
        }

        if (!Run(app, visible: false, () => $"waited {app.Waited:0.0} s, then {measured.Waited:0.0} s"))
        {
            Skip.Test("no window");
            return;
        }

        await Assert.That(measured.Waited).IsLessThan(3);
    }

    private static async Task CameBackAsItWas(List<string> seen, string log)
    {
        await Assert.That(seen[1]).StartsWith("hidden: unseen, still").Because(log);
        await Assert.That(seen[2]).IsEqualTo(seen[0]).Because(log);
        await Assert.That(seen[3]).StartsWith("hidden: unseen, still").Because(log);
        await Assert.That(seen[4]).IsEqualTo(seen[0]).Because(log);
    }
}
