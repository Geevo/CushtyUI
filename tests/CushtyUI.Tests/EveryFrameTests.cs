using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

// A page that asks for the next frame (RenderNextFrame) renders once a frame on the desktop. The render thread takes a
// frame's commands as it starts and again once it has its image, and the page was woken at the start: its next render,
// made while the image was waited for, was taken into the same frame and the one before it never shown, 310 renders a
// second for 235 frames of 2,000 changing numbers. And a page whose render changed nothing was answered at once, the
// render thread having nothing to draw, so it rendered again as soon as it had, 46,000 times a second.
// Its windows are on the desktop's accessibility bus, where AtSpiCheck.py finds an app by its process: run beside
// one of those tests, the script read this page instead.
// DesktopHost.Run asks for the person's language, which the whole process shares: every window open renders again.
[NotInParallel]
public partial class EveryFrameTests
{
    private sealed class EveryFrameApp(bool changing) : App
    {
        public int Renders;
        public long FirstFrame = -1;
        public long LastFrame;
        public double From = -1;
        public double To;

        protected override void Render()
        {
            Renders++;
            if (From < 0 && Renders == 30)
            {
                // after the window has shown and settled
                FirstFrame = Context.PresentedFrame;
                From = Now;
                Renders = 0;
            }

            if (From >= 0 && Now - From >= 1)
            {
                LastFrame = Context.PresentedFrame;
                To = Now;
                Context.Quit();
            }

            if (changing)
            {
                // About 2 ms a render, as a page of a few thousand changing numbers takes: the render thread waits
                // for the next and goes idle between frames.
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                while (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < 2)
                {
                    Thread.SpinWait(100);
                }

                Text($"{Renders}");
            }
            else
            {
                Text("Still");
            }

            RenderNextFrame();
        }
    }

    // Renders every frame and changes in one of three, as a slow move rounded to whole pixels does.
    private sealed class SlowMoveApp : App
    {
        public readonly List<long> Times = new(2000);
        private int _renders;

        protected override void Render()
        {
            _renders++;
            if (_renders > 60)
            {
                // after the window has shown and settled
                Times.Add(System.Diagnostics.Stopwatch.GetTimestamp());
            }

            if (_renders == 360)
            {
                Context.Quit();
            }

            Text($"{_renders / 3}");
            RenderNextFrame();
        }
    }

    // Minimises itself once shown, then counts its renders for a second.
    private sealed partial class MinimisedApp : App
    {
        public int Renders;
        public int RendersMinimised = -1;
        private double _quitAt = -1;

        [Command]
        private void Done(UiContext ui)
        {
            RendersMinimised = Renders;
            ui.Quit();
        }

        protected override void Render()
        {
            Renders++;
            if (_quitAt < 0 && Renders == 30)
            {
                Renders = 0;
                _quitAt = Now + 1;
                Window.Minimize();
            }

            if (_quitAt >= 0)
            {
                At(_quitAt, DoneCommand);
            }

            Text($"{Renders}");
            RenderNextFrame();
        }
    }

    // Runs the page in a real window until it quits, or skips the test where there is no window to be had.
    private static bool Run(App app)
    {
        int exit = int.MinValue;
        var runner = new Thread(() =>
        {
            try
            {
                var window = new WindowOptions { Title = "pacing test", Width = 320, Height = 200 };
                exit = DesktopHost.Run(app, window, new DesktopOptions { LiveStats = false });
            }
            catch (InvalidOperationException)
            {
                exit = -1;
            }
        })
        {
            IsBackground = true, // a page that never quits fails the test rather than holding the run open
        };
        runner.Start();
        if (!runner.Join(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("the page never quit");
        }

        return exit == 0;
    }

    [Test]
    public async Task APageChangingEveryFrameRendersOnceAFrame()
    {
        var app = new EveryFrameApp(changing: true);
        if (!Run(app))
        {
            Skip.Test("no window");
            return;
        }

        long frames = app.LastFrame - app.FirstFrame;
        await Assert.That(frames).IsGreaterThan(20);
        await Assert.That((double)app.Renders / frames).IsLessThan(1.1);

        // Its frames are one run, though the render thread waits between them for the next render: the report's
        // present intervals are theirs (it had one or none in a run of hundreds).
        FrameStats stats = DesktopHost.LastSessionStats!;
        await Assert.That(stats.IntervalMs.Count).IsGreaterThan((int)(stats.FramesRendered / 2));

        // And they are paced as an animation's are: taken for frames after a rest, one ready just past a refresh was
        // made at once and the next nearly two refreshes later (at 60 Hz, 3 ms and then 30).
        await Assert.That(stats.ContinuingFrames).IsGreaterThan(stats.FramesRendered / 2);
    }

    [Test]
    public async Task APageThatChangesNothingRendersNoFasterThanTheDisplay()
    {
        var app = new EveryFrameApp(changing: false);
        if (!Run(app))
        {
            Skip.Test("no window");
            return;
        }

        // A refresh apart at most, as if each render had made a frame: under 500 a second on any display.
        double perSecond = app.Renders / (app.To - app.From);
        await Assert.That(perSecond).IsLessThan(500);
        await Assert.That(perSecond).IsGreaterThan(20);
    }

    // A render that changes nothing doesn't end the run: the next that does was made at once, two renders together, and
    // the one after nearly two refreshes later.
    [Test]
    public async Task APageThatChangesNowAndThenRendersEvenly()
    {
        // Windows' pacer alone: on Wayland a frame with none before it starts at once by design.
        var app = new SlowMoveApp();
        if (!OperatingSystem.IsWindows() || !Run(app))
        {
            Skip.Test("not Windows, or no window");
            return;
        }

        int together = app.Times
            .Zip(app.Times.Skip(1), System.Diagnostics.Stopwatch.GetElapsedTime)
            .Count(apart => apart.TotalMilliseconds < 1);
        await Assert.That(app.Times.Count).IsGreaterThan(290);
        await Assert.That(together).IsLessThan(app.Times.Count / 20);
    }

    // Minimised, nothing it draws is seen: it renders no more until shown, as a browser's requestAnimationFrame waits.
    [Test]
    public async Task AMinimisedPageWaitsToBeShown()
    {
        var app = new MinimisedApp();
        if (!Run(app))
        {
            Skip.Test("no window");
            return;
        }

        // the render that minimised it, and one more already asked for
        await Assert.That(app.RendersMinimised).IsLessThan(5);
    }

    [Test]
    public async Task AFrameWakeIsAnsweredOnceItsCommandsAreTaken()
    {
        var snapshot = new PresentationSnapshot();
        snapshot.RequestFrameWake(sent: 100);
        await Assert.That(snapshot.TakeFrameWake(taken: 60)).IsFalse();
        await Assert.That(snapshot.TakeWakeRequest()).IsFalse();
        await Assert.That(snapshot.TakeFrameWake(taken: 100)).IsTrue();
        await Assert.That(snapshot.TakeFrameWake(taken: 200)).IsFalse(); // once per request
    }
}
