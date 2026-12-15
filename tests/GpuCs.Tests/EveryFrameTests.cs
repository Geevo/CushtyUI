using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.UI;

namespace GpuCs.Tests;

// A page that asks for the next frame (RenderNextFrame) renders once a frame on the desktop. The render thread takes a
// frame's commands as it starts and again once it has its image, and the page was woken at the start: its next render,
// made while the image was waited for, was taken into the same frame and the one before it never shown, 310 renders a
// second for 235 frames of 2,000 changing numbers. And a page whose render changed nothing was answered at once, the
// render thread having nothing to draw, so it rendered again as soon as it had, 46,000 times a second.
[NotInParallel("windows")]
public class EveryFrameTests
{
    private sealed class EveryFrameApp(bool changing) : ComponentApp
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
                Text($"{Renders}");
            }
            else
            {
                Text("Still");
            }

            RenderNextFrame();
        }
    }

    // Runs the page in a real window until it quits, or skips the test where there is no window to be had.
    private static bool Run(EveryFrameApp app)
    {
        int exit = int.MinValue;
        var runner = new Thread(() =>
        {
            try
            {
                var options = new DesktopOptions
                {
                    Title = "pacing test",
                    Width = 320,
                    Height = 200,
                    LiveStats = false,
                };
                exit = DesktopHost.Run(app, options);
            }
            catch (InvalidOperationException)
            {
                exit = -1;
            }
        });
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
