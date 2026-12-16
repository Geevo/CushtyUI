using GpuCs.UI;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.Text.FreeType;

namespace GpuCs.Hosting;

/// <summary>Runs an app (an <see cref="AppBase"/>) in a window of the desktop.</summary>
public static class DesktopHost
{
    /// <summary>
    /// Must be called from the process main thread. Returns when the app quits (or its main window closes).
    /// <para>On Windows the loop runs in a single-threaded apartment, which OLE drag and drop needs to take files and
    /// text dragged in from other apps, and .NET's main thread is a multi-threaded one unless <c>Main</c> says
    /// otherwise (an app written with top-level statements can't): if the caller isn't in one, this runs the loop on
    /// a thread that is, and waits for it.</para>
    /// </summary>
    public static int Run(AppBase app, DesktopOptions? options = null)
    {
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return RunApp(app, options);
        }

        int exit = 1;
        Exception? failed = null;
        const int StackBytes = 16 * 1024 * 1024;
        var thread = new Thread(
            () =>
            {
                try
                {
                    exit = RunApp(app, options);
                }
                catch (Exception error)
                {
                    failed = error;
                }
            },
            StackBytes)
        {
            Name = "gpu-cs main",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
        }

        return exit;
    }

    private static int RunApp(AppBase app, DesktopOptions? options)
    {
        options ??= new DesktopOptions();
        // The GPU's driver takes a quarter of a second to start: it starts now, beside the fonts and the window.
        RendererFactory.StartDevice(options.Renderer);
        if (RunHeadless(app, options) is { } headlessExit)
        {
            return headlessExit;
        }

        long launchStart = Stopwatch.GetTimestamp();
        if (options.AppId != null)
        {
            Sdl3Window.AppId = options.AppId; // read as each window opens
        }

        var clock = new SystemAnimationClock();
        // Reduced motion and the text size come off this thread, the portal's first answer while the fonts load.
        Sdl3Window? wakeOnPreferences = null;
        using var preferences = SystemPreferences.Start(() => Volatile.Read(ref wakeOnPreferences)?.WakePlain());
        double processAge = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        LaunchTimeline.Mark("preferences");

        using FontLibrary? fonts = LoadFonts(options);
        LaunchTimeline.Mark("fonts");
        using HarfBuzzShaper? shaper = fonts?.CreateShaper(); // one shaper on the app thread serves every window
        LaunchTimeline.Mark("shaper");
        ImageSource.InstallDefaultDecoder(SdlImage.TryCreate());
        LaunchTimeline.Mark("images");
        preferences.WaitForFirstRead();
        LaunchTimeline.Mark("portal");
        UseDesktopsButtonLayout(options, preferences);

        using var windows = new DesktopWindows(options, clock, fonts, shaper) { Preferences = preferences };
        var mainHandle = new AppWindow(app, MainWindowOf(options), null, windows) { IsOpen = true };
        DesktopWindow main = windows.Create(mainHandle, show: false);
        LaunchTimeline.Mark("window");
        Sdl3Window window = main.Window;
        Volatile.Write(ref wakeOnPreferences, window);
        ImageSource.Loaded = window.WakePlain; // a finished decode wakes the loop to lay it out

        // Ctrl+C or a kill closes the app the way its window would: the loop ends, the summary prints, OnClosed runs.
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            Volatile.Write(ref main.Ui.SharedQuit.Value, true);
            window.WakePlain();
        }

        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

        using var loop = new DesktopLoop(app, options, windows, main, preferences);
        PrintStart(main, loop.DisplayPending);
        windows.ApplyPending(); // windows opened from OnStart
        window.Show();
        LaunchTimeline.Mark("shown");
        LaunchTimeline.Close();
        loop.Run();

        windows.CloseAll(except: main);
        RenderLoop render = main.Render;
        bool joined = render.Stop(TimeSpan.FromSeconds(2));
        LastSessionStats = render.Stats;
        PrintSummary(render, processAge, joined, launchStart);
        PrintSessionEnd(loop, fonts, windows.RenderError == render.Error ? null : windows.RenderError);
        app.OnClosed(main.Ui);
        return windows.RenderError == null && !loop.ScriptFailed ? 0 : 1;
    }

    // Runs the app's --headless script in place of its window, if it was started with one: the exit code, else null.
    private static int? RunHeadless(AppBase app, DesktopOptions options)
    {
        if (DevTools.IsEnabled)
        {
            return HeadlessScript.Requested(out string script, out bool inline)
                ? HeadlessScript.Run(app, options, script, inline)
                : null;
        }

        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--headless") > 0
            || Environment.GetEnvironmentVariable("GPUCS_HEADLESS") is { Length: > 0 })
        {
            Console.Error.WriteLine("[gpu-cs] " + DevTools.NotInThisBuild);
            return 2;
        }

        return null;
    }

    private static FontLibrary? LoadFonts(DesktopOptions options)
    {
        FontLibrary? fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts == null)
        {
            Console.Error.WriteLine("[gpu-cs] warning: no font found (set GPUCS_FONT); text will not render.");
            return null;
        }

        options.AddFonts?.Invoke(fonts);
        return fonts;
    }

    // libadwaita's buttons go where the desktop's button layout says, which GNOME keeps in GSettings: the settings
    // portal gave it with the other preferences, as GTK reads it in a sandbox, before the first frame is drawn.
    private static void UseDesktopsButtonLayout(DesktopOptions options, SystemPreferences preferences)
    {
        if (options.Frame == WindowFrame.Custom
            && FrameStyle.GtkButtonLayout == null
            && preferences.ButtonLayout is { } layout
            && FrameStyle.Current.Name == "adwaita")
        {
            FrameStyle.GtkButtonLayout = layout;
        }
    }

    private static WindowOptions MainWindowOf(DesktopOptions options) => new()
    {
        Title = options.Title,
        Width = options.Width,
        Height = options.Height,
        MinWidth = options.MinWidth,
        MinHeight = options.MinHeight,
        Frame = options.Frame,
        Maximized = options.Maximized,
        X = options.X,
        Y = options.Y,
    };

    private static void PrintStart(DesktopWindow main, bool displayPending)
    {
        Sdl3Window window = main.Window;
        // SDL packs its version as major * 1000000 + minor * 1000 + micro.
        int sdlVersion = Sdl3Window.SdlVersion;
        int major = sdlVersion / 1000000;
        int minor = sdlVersion / 1000 % 1000;
        int micro = sdlVersion % 1000;
        (int pixelWidth, int pixelHeight) = window.PixelSize;
        Console.WriteLine(
            $"[gpu-cs] SDL {major}.{minor}.{micro} ({window.VideoDriver}, {main.Surface.Kind}) | "
                + $"{main.Render.RendererDescription}");
        Console.WriteLine($"[gpu-cs] images: {ImageSource.Decoder.Name}");
        string drawable = $"scale {window.Scale:F2}, drawable {pixelWidth}x{pixelHeight} px";
        Console.WriteLine(displayPending
            ? $"[gpu-cs] {drawable}"
            : $"[gpu-cs] display {window.DisplayName}, {window.RefreshRate:F2} Hz, {drawable}");
    }

    private static void PrintSessionEnd(DesktopLoop loop, FontLibrary? fonts, Exception? otherWindowsError)
    {
        if (loop.Allocated is (long thread, long process))
        {
            Console.WriteLine(
                $"  after {DesktopLoop.WarmUpSeconds:F0} s warm-up   : main thread allocated {thread} bytes, "
                    + $"whole process {process} bytes");
        }

        if (fonts != null)
        {
            Console.WriteLine($"  fonts                 : {string.Join(", ", fonts.Paths.Select(Path.GetFileName))}");
        }

        if (otherWindowsError != null)
        {
            Console.WriteLine($"  error in another window: {otherWindowsError.Message}");
        }
    }

    /// <summary>Whether a resize or expose is of the size the window's last frame already has.</summary>
    internal static bool ShownAlready(in PlatformEvent platformEvent, (int Width, int Height) presented)
    {
        if (platformEvent.Kind is not (PlatformEventKind.Resized or PlatformEventKind.Exposed))
        {
            return false;
        }

        int surfaceWidth = platformEvent.Width + (2 * platformEvent.Inset);
        int surfaceHeight = platformEvent.Height + (2 * platformEvent.Inset);
        return presented == (surfaceWidth, surfaceHeight);
    }

    /// <summary>The frame statistics of the last window session to end, its summary's numbers, for tests.</summary>
    internal static FrameStats? LastSessionStats { get; private set; }

    private static void PrintSummary(RenderLoop render, double processAgeAtMain, bool joined, long launchStart)
    {
        FrameStats stats = render.Stats;
        Console.WriteLine("[gpu-cs] ---- session summary ----");
        double mainMs = render.FirstPresentTime * 1000;
        double processMs = (processAgeAtMain * 1000) + mainMs;
        Console.WriteLine(
            $"  time to first present : {processMs:F0} ms after process start ({mainMs:F0} ms after Main)");
        Console.WriteLine($"  launch steps ms       : {LaunchTimeline.Describe(launchStart, render)}");
        if (!double.IsNaN(render.FirstTextPresentTime))
        {
            double textMs = (processAgeAtMain * 1000) + (render.FirstTextPresentTime * 1000);
            Console.WriteLine($"  first text present    : {textMs:F0} ms after process start");
        }

        if (render.GlyphCache is { } glyphs)
        {
            string colourPage = glyphs.Color is { } page
                ? $"; colour page {page.Size}x{page.Size} BGRA ({page.Size * page.Size * 4 / 1024} KiB)"
                : "";
            Console.WriteLine(
                $"  glyph atlas           : {glyphs.Size}x{glyphs.Size} R8 ({glyphs.Size * glyphs.Size / 1024} KiB, "
                    + $"max {glyphs.MaxSize}), {glyphs.GlyphCount} glyphs, {glyphs.Resets} resets{colourPage}");
        }

        Console.WriteLine(
            $"  frames rendered       : {stats.FramesRendered}, idle wake-ups {stats.IdleWakeups}, "
                + $"deferred mid-batch {stats.DeferredForBatch}");
        Console.WriteLine($"  frame cpu ms          : {stats.CpuMs.Compute()}");
        Console.WriteLine($"  present interval ms   : {stats.IntervalMs.Compute()}");
        Console.WriteLine(
            $"  input->present ms     : {stats.InputLatencyMs.Compute()} "
                + $"({stats.InputsWithoutPresent} inputs changed nothing on screen)");
        if (render.Feedback is { } feedback)
        {
            Console.WriteLine($"  input->screen ms      : {feedback.InputToScreenMs.Compute()} (wp_presentation)");
            Console.WriteLine($"  submit->screen ms     : {feedback.SubmitToScreenMs.Compute()}");
            string pacing = feedback.PacedFrames == 0
                ? "not paced"
                : $"{feedback.PacedFrames} paced, {feedback.LateFrames} a refresh late, lead {feedback.LeadMs:F2} ms "
                    + $"(frame {feedback.WorkMs:F2} + margin {feedback.MarginMs:F2})";
            Console.WriteLine(
                $"  animation             : {feedback.ContinuingFrames} continuing frames, "
                    + $"{feedback.RepeatedRefreshes} refreshes showed no new frame; {pacing}, "
                    + $"refresh {feedback.RefreshMs:F2} ms; {feedback.Discarded} discarded");
        }

        if (render.Dwm is { } dwm)
        {
            Console.WriteLine(
                $"  sample->refresh ms    : {dwm.SampleToRefreshMs.Compute()} "
                    + "(how old a frame's state is when its refresh shows it)");
            Console.WriteLine($"  submit->refresh ms    : {dwm.SubmitToRefreshMs.Compute()}");
            string pacing = dwm.PacedFrames == 0
                ? "not paced"
                : $"{dwm.PacedFrames} paced, lead {dwm.LeadMs:F2} ms "
                    + $"(frame {dwm.WorkMs:F2} + margin {dwm.MarginMs:F2})";
            Console.WriteLine(
                $"  animation             : {dwm.ContinuingFrames} continuing frames, "
                    + $"{dwm.MissedFrames} missed by DWM; "
                    + $"{pacing}, refresh {dwm.RefreshMs:F2} ms");
        }

        string gpuPass = stats.GpuTimingSupported
            ? stats.GpuUs.Compute().ToString()
            : "unavailable (no timestamp-query feature, or GPUCS_GPU_TIMING=0)";
        Console.WriteLine($"  gpu pass µs           : {gpuPass}");
        Console.WriteLine(
            $"  frame allocations     : {stats.FrameAllocatedBytes} bytes total, "
                + $"{stats.AllocatingFrames} allocating frames (after 30 warm-up)");
        Console.WriteLine(
            $"    of which growth     : {stats.GrowthFrames} frames, {stats.GrowthBytes} bytes "
                + $"(new high-water marks; scene now {stats.SceneQuadCapacity} quads)");
        long steadyBytes = stats.FrameAllocatedBytes - stats.GrowthBytes;
        long steadyFrames = stats.AllocatingFrames - stats.GrowthFrames;
        Console.WriteLine($"    steady state        : {steadyBytes} bytes in {steadyFrames} frames");
        if (stats.DeviceLosses > 0)
        {
            double reuploadKiB = stats.RecoveryAtlasBytes / 1024.0 / stats.DeviceLosses;
            Console.WriteLine(
                $"  device losses         : {stats.DeviceLosses} recovered, "
                    + $"loss->present ms {stats.RecoveryMs.Compute()}; "
                    + $"atlas re-upload {reuploadKiB:F1} KiB per loss");
        }

        Console.WriteLine(
            $"  GC collections        : gen0 {GC.CollectionCount(0)}, gen1 {GC.CollectionCount(1)}, "
                + $"gen2 {GC.CollectionCount(2)}");
        Console.WriteLine($"  working set           : {Environment.WorkingSet / (1024.0 * 1024.0):F1} MiB");
        if (!joined)
        {
            Console.WriteLine("  warning: render thread did not stop within 2 s");
        }

        if (render.Error != null)
        {
            Console.WriteLine($"  error: {render.Error.Message}");
        }
    }
}
