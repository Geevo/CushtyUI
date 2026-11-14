using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class ProgressTests
{
    private sealed class State
    {
        public float Value = 0.2f;
        public bool Spinner = true, Bar, Faded;
    }

    // A determinate bar at the top; below it a scroll view whose first row is the spinner (or an indeterminate
    // bar), with 20 rows after it to scroll it away.
    private static (HeadlessHost Host, SceneApp App) Open(State s, FontLibrary fonts)
    {
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(12).Gap(8);
            ui.Progress(s.Value).Key(1).Width(200).Label("Upload");
            using (ui.Column().Key(2).Height(120).Scroll().Gap(4).Begin())
            {
                using (ui.Row().Key(1).Height(30).Opacity(s.Faded ? 0 : 1).Begin())
                {
                    if (s.Spinner) ui.Spinner().Key(1).Label("Loading");
                    if (s.Bar) ui.Progress().Key(2).Width(160).Label("Working");
                }
                for (int i = 0; i < 20; i++) ui.Text($"Row {i}").Key(10 + i).Height(24);
            }
        });
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 220, Fonts = fonts });
        return (host, app);
    }

    private static int FramesOver(HeadlessHost host, double seconds)
    {
        int before = host.FramesRendered;
        host.Advance(seconds);
        return host.FramesRendered - before;
    }

    // Accent-coloured pixels in a row of the window, from x0 to x1.
    private static int AccentRun(RgbaImage image, int y, int x0, int x1)
    {
        ColorF a = Theme.Dark.Accent;
        int count = 0;
        for (int x = x0; x < x1; x++)
        {
            Span<byte> p = image.Pixel(x, y);
            if (Math.Abs(p[0] - a.R * 255) < 30 && Math.Abs(p[1] - a.G * 255) < 30 && Math.Abs(p[2] - a.B * 255) < 30) count++;
        }
        return count;
    }

    [Test]
    public async Task AProgressBarSpringsToEachValue()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var s = new State { Spinner = false };
        (HeadlessHost host, SceneApp app) = Open(s, fonts);
        using (host)
        {
            host.Settle();
            SemanticNode bar = host.Find("Upload", Role.ProgressBar);
            await Assert.That(bar.Value).IsEqualTo("0.2");
            await Assert.That(bar.Max).IsEqualTo(1f);
            int y = (int)bar.Bounds.Center.Y;
            await Assert.That(AccentRun(host.Capture(), y, 0, 320)).IsEqualTo(40); // 0.2 of 200 px

            s.Value = 0.8f;
            app.Rerender();
            int frames = host.FramesRendered;
            host.Advance(1.0 / 30);
            int midway = AccentRun(host.Capture(), y, 0, 320);
            await Assert.That(midway).IsGreaterThan(40);
            await Assert.That(midway).IsLessThan(160);
            host.Settle();
            await Assert.That(AccentRun(host.Capture(), y, 0, 320)).IsEqualTo(160);
            await Assert.That(host.FramesRendered - frames).IsGreaterThan(3);
            await Assert.That(host.Find("Upload", Role.ProgressBar).Value).IsEqualTo("0.8");

            // Out of range is clamped; idle afterwards is zero frames.
            s.Value = 1.5f;
            app.Rerender();
            host.Settle();
            await Assert.That(host.Find("Upload", Role.ProgressBar).Value).IsEqualTo("1");
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task ASpinnerTurnsOnlyWhileItIsOnScreen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var s = new State();
        (HeadlessHost host, SceneApp app) = Open(s, fonts);
        using (host)
        {
            host.Settle();
            SemanticNode spinner = host.Find("Loading", Role.ProgressBar);
            await Assert.That(spinner.Is(SemanticState.Busy)).IsTrue();
            await Assert.That(spinner.Value).IsNull();

            // On screen: a frame per refresh, and it turns.
            RgbaImage a = host.Capture();
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(60);
            host.Advance(0.2);
            await Assert.That(ImageDiff.Compare(a, host.Capture(), 0).Within).IsFalse();

            // Hidden window: no frames; shown again: frames.
            host.Post(new PlatformEvent { Kind = PlatformEventKind.Hidden });
            host.Pump();
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
            host.Post(new PlatformEvent { Kind = PlatformEventKind.Shown });
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

            // At opacity 0: none.
            s.Faded = true;
            app.Rerender();
            host.Advance(0.5); // the fade
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
            s.Faded = false;
            app.Rerender();
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

            // Scrolled out of its view: none; back: frames.
            SemanticNode row = host.Find("Row 0");
            host.Wheel(row.Bounds.X + 5, row.Bounds.Y + 5, 0, 200);
            host.Advance(1);
            await Assert.That(host.Find("Loading", Role.ProgressBar).Is(SemanticState.Visible)).IsFalse();
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
            host.Wheel(row.Bounds.X + 5, row.Bounds.Y + 5, 0, -400);
            host.Advance(1);
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

            // Removed: none.
            s.Spinner = false;
            app.Rerender();
            host.Pump();
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task AnIndeterminateBarSlidesAcrossItsTrack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var s = new State { Spinner = false, Bar = true };
        (HeadlessHost host, SceneApp app) = Open(s, fonts);
        using (host)
        {
            host.Settle();
            SemanticNode bar = host.Find("Working", Role.ProgressBar);
            await Assert.That(bar.Is(SemanticState.Busy)).IsTrue();
            int y = (int)bar.Bounds.Center.Y, x0 = (int)bar.Bounds.X, x1 = (int)bar.Bounds.Right;
            // Sampled through one 1.6 s cycle: the segment is at most 0.4 of the track, never drawn outside it,
            // and passes over both halves.
            bool left = false, right = false;
            for (int i = 0; i < 16; i++)
            {
                host.Advance(0.1);
                RgbaImage image = host.Capture();
                await Assert.That(AccentRun(image, y, x0, x1)).IsLessThanOrEqualTo(65);
                await Assert.That(AccentRun(image, y, 0, x0) + AccentRun(image, y, x1, 320)).IsEqualTo(0);
                left |= AccentRun(image, y, x0, x0 + 40) > 0;
                right |= AccentRun(image, y, x1 - 40, x1) > 0;
            }
            await Assert.That(left && right).IsTrue();
            s.Bar = false;
            app.Rerender();
            host.Pump();
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    /// <summary>Under NativeAOT: a spinner and an indeterminate bar running for 600 frames allocate nothing.</summary>
    [Test]
    public async Task ASpinnerRunningAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var s = new State { Bar = true };
        (HeadlessHost host, _) = Open(s, fonts);
        using (host)
        {
            host.Advance(1);
            int frames = host.FramesRendered;
            long before = GC.GetAllocatedBytesForCurrentThread();
            host.Advance(10);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(host.FramesRendered - frames).IsGreaterThanOrEqualTo(600);
            await Allocations.AssertNone(bytes);
        }
    }
}
