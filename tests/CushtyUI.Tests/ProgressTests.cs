using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class ProgressTests
{
    private sealed class State
    {
        public float Value = 0.2f;
        public bool Spinner = true, Bar, Faded;
    }

    // A determinate bar at the top; below it a scroll view whose first row is the spinner (or an indeterminate
    // bar), with 20 rows after it to scroll it away.
    private static (HeadlessHost Host, SceneApp App) Open(State state, FontLibrary fonts)
    {
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(12).Gap(8);
            ui.Progress(state.Value).Id(1).Width(200).Label("Upload");
            using (ui.Column().Id(2).Height(120).Scroll().Gap(4))
            {
                using (ui.Row().Id(1).Height(30).Opacity(state.Faded ? 0 : 1))
                {
                    if (state.Spinner)
                    {
                        ui.Spinner().Id(1).Label("Loading");
                    }

                    if (state.Bar)
                    {
                        ui.Progress().Id(2).Width(160).Label("Working");
                    }
                }

                for (int i = 0; i < 20; i++)
                {
                    ui.Text($"Row {i}").Id(10 + i).Height(24);
                }
            }
        });
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 220, Fonts = fonts });
        return (host, app);
    }

    // Reduced motion holds what moves for show. A spinner standing still says the app is stuck, so it keeps turning
    // unless the app holds it.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASpinnerTurnsWithReducedMotionUnlessTheAppHoldsIt(bool held)
    {
        var app = new SceneApp(ui =>
        {
            Element<Msg> spinner = ui.Spinner().Label("Loading");
            if (held)
            {
                spinner.Spin(0.9f, turning: false);
            }
        });
        var options = new HeadlessOptions { Width = 100, Height = 100, SystemReducedMotion = true };
        using var host = new HeadlessHost(app, options);
        host.Advance(0.5);
        await Assert.That(FramesOver(host, 0.5) > 0).IsEqualTo(!held);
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
        ColorF accent = Theme.Dark.Accent;
        int count = 0;
        for (int x = x0; x < x1; x++)
        {
            Span<byte> pixel = image.Pixel(x, y);
            if (Math.Abs(pixel[0] - accent.R * 255) < 30
                && Math.Abs(pixel[1] - accent.G * 255) < 30
                && Math.Abs(pixel[2] - accent.B * 255) < 30)
            {
                count++;
            }
        }

        return count;
    }

    [Test]
    public async Task AProgressBarSpringsToEachValue()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new State { Spinner = false };
        (HeadlessHost host, SceneApp app) = Open(state, fonts);
        using (host)
        {
            host.Settle();
            SemanticNode bar = host.Find("Upload", Role.ProgressBar);
            await Assert.That(bar.Value).IsEqualTo("0.2");
            await Assert.That(bar.Max).IsEqualTo(1f);
            int y = (int)bar.Bounds.Center.Y;
            await Assert.That(AccentRun(host.Capture(), y, 0, 320)).IsEqualTo(40); // 0.2 of 200 px

            state.Value = 0.8f;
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
            state.Value = 1.5f;
            app.Rerender();
            host.Settle();
            await Assert.That(host.Find("Upload", Role.ProgressBar).Value).IsEqualTo("1");
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task AProgressBarIsFilledInTheColourGiven()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF red = new(1, 0, 0, 1);
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(12).Gap(8);
            ui.Progress(0.5f, red).Id(1).Width(200).Label("Disk");
            ui.Progress(red).Id(2).Width(200).Label("Working");
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 100, Fonts = fonts });
        host.Settle();
        host.Advance(0.5);
        RgbaImage picture = host.Capture();
        await Assert.That(RedRun(picture, host.Find("Disk", Role.ProgressBar).Bounds)).IsEqualTo(100);
        await Assert.That(RedRun(picture, host.Find("Working", Role.ProgressBar).Bounds)).IsGreaterThan(20);
    }

    // Nobody sees a window behind the lock screen, even one that's restored or resized there as the displays go off.
    [Test]
    public async Task ASpinnerDrawsNothingWhileTheScreenIsLocked()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Spinner().Id(1).Size(24).Label("Loading"));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 100, Fonts = fonts });
        host.Settle();
        await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

        host.Post(new PlatformEvent { Kind = PlatformEventKind.ScreenLocked });
        host.Pump();
        await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        host.Post(new PlatformEvent { Kind = PlatformEventKind.Shown });
        host.Pump();
        await Assert.That(FramesOver(host, 1)).IsEqualTo(0);

        host.Post(new PlatformEvent { Kind = PlatformEventKind.ScreenUnlocked });
        host.Pump();
        await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

        // Unlocked, a window that was minimised all along still has nobody to draw for.
        host.Post(new PlatformEvent { Kind = PlatformEventKind.Hidden });
        host.Post(new PlatformEvent { Kind = PlatformEventKind.ScreenLocked });
        host.Post(new PlatformEvent { Kind = PlatformEventKind.ScreenUnlocked });
        host.Pump();
        await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
    }

    // Red pixels along the middle of a bar.
    private static int RedRun(RgbaImage image, RectF bar)
    {
        int count = 0;
        for (int x = (int)bar.X; x < bar.Right; x++)
        {
            Span<byte> pixel = image.Pixel(x, (int)bar.Center.Y);
            count += pixel[0] > 225 && pixel[1] < 30 && pixel[2] < 30 ? 1 : 0;
        }

        return count;
    }

    [Test]
    public async Task ASpinnerTurnsOnlyWhileItIsOnScreen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new State();
        (HeadlessHost host, SceneApp app) = Open(state, fonts);
        using (host)
        {
            host.Settle();
            SemanticNode spinner = host.Find("Loading", Role.ProgressBar);
            await Assert.That(spinner.Is(SemanticState.Busy)).IsTrue();
            await Assert.That(spinner.Value).IsNull();

            // On screen: a frame per refresh, and it turns.
            RgbaImage firstShot = host.Capture();
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(60);
            host.Advance(0.2);
            await Assert.That(ImageDiff.Compare(firstShot, host.Capture(), 0).Within).IsFalse();

            // Hidden window: no frames; shown again: frames.
            host.Post(new PlatformEvent { Kind = PlatformEventKind.Hidden });
            host.Pump();
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
            host.Post(new PlatformEvent { Kind = PlatformEventKind.Shown });
            await Assert.That(FramesOver(host, 1)).IsGreaterThanOrEqualTo(59);

            // At opacity 0: none.
            state.Faded = true;
            app.Rerender();
            host.Advance(0.5); // the fade
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
            state.Faded = false;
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

            // Removed: it fades out, a few frames, and then none.
            state.Spinner = false;
            app.Rerender();
            host.Pump();
            await Assert.That(FramesOver(host, 0.5)).IsLessThanOrEqualTo(8);
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task AnIndeterminateBarSlidesAcrossItsTrack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new State { Spinner = false, Bar = true };
        (HeadlessHost host, SceneApp app) = Open(state, fonts);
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
            state.Bar = false;
            app.Rerender();
            host.Pump();
            await Assert.That(FramesOver(host, 0.5)).IsLessThanOrEqualTo(8);
            await Assert.That(FramesOver(host, 1)).IsEqualTo(0);
        }
    }

    // The top of the accent-coloured run in column x, between y0 and y1; -1 if none.
    private static int AccentTop(RgbaImage image, int x, int y0, int y1)
    {
        ColorF accent = Theme.Dark.Accent;
        for (int y = y0; y < y1; y++)
        {
            Span<byte> pixel = image.Pixel(x, y);
            if (Math.Abs(pixel[0] - accent.R * 255) < 30
                && Math.Abs(pixel[1] - accent.G * 255) < 30
                && Math.Abs(pixel[2] - accent.B * 255) < 30)
            {
                return y;
            }
        }

        return -1;
    }

    [Test]
    public async Task TypingDotsBounceInTurnWithoutWakingTheApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int renders = 0;
        var app = new SceneApp(ui =>
        {
            renders++;
            ui.Root.Pad(20);
            using (ui.Row().Id(1).Gap(12).PadY(10).AlignItems(Align.Center))
            {
                for (int dot = 0; dot < 3; dot++)
                {
                    ui.Box()
                        .Id(dot + 1)
                        .Size(10, 10)
                        .Radius(5)
                        .Fill(Theme.Dark.Accent)
                        .Bounce(1, 0.8f, dot * 0.15f)
                        .Role(Role.Decoration);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 120, Height = 80, Fonts = fonts });
        host.Settle();
        int rendered = renders;
        // Dots at x = 20, 42, 64 (10 wide, 12 apart), resting with their tops at y = 30.
        int[] rest = new int[3], high = new int[3];
        for (int dot = 0; dot < 3; dot++)
        {
            rest[dot] = high[dot] = int.MaxValue;
        }

        bool turns = false;
        int framesBefore = host.FramesRendered;
        for (int i = 0; i < 20; i++)
        {
            host.Advance(0.05);
            RgbaImage image = host.Capture();
            int[] top = new int[3];
            for (int dot = 0; dot < 3; dot++)
            {
                top[dot] = AccentTop(image, 25 + dot * 22, 0, 80);
                high[dot] = Math.Min(high[dot], top[dot]);
            }
            // At some moment the first dot is up while the last is still down: they take turns.
            turns |= top[0] <= 26 && top[2] == 30;
        }

        for (int dot = 0; dot < 3; dot++)
        {
            await Assert.That(high[dot]).IsLessThanOrEqualTo(24); // lifted by 0.8 of 10 px, give or take a pixel
            await Assert.That(high[dot]).IsGreaterThanOrEqualTo(21);
        }

        await Assert.That(turns).IsTrue();
        await Assert.That(host.FramesRendered - framesBefore).IsGreaterThanOrEqualTo(59);
        await Assert.That(renders).IsEqualTo(rendered);
    }

    /// <summary>Under NativeAOT: a spinner and an indeterminate bar running for 600 frames allocate nothing.</summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task ASpinnerRunningAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new State { Bar = true };
        (HeadlessHost host, _) = Open(state, fonts);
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
