using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Platform.Cocoa;
using CushtyUI.Platform.Linux;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Hosting;

/// <summary>Runs an app (an <see cref="AppBase"/>) in a window of the desktop.</summary>
public static class DesktopHost
{
    /// <summary>
    /// Opens <paramref name="app"/>'s main window as <paramref name="window"/> says, the app as
    /// <paramref name="options"/> says (both have defaults), and runs it. Must be called from the process main thread.
    /// Returns when the app quits (or its main window closes).
    /// <para>On Windows the loop runs in a single-threaded apartment, which OLE drag and drop needs to take files and
    /// text dragged in from other apps, and .NET's main thread is a multi-threaded one unless <c>Main</c> says
    /// otherwise (an app written with top-level statements can't): if the caller isn't in one, this runs the loop on
    /// a thread that is, and waits for it.</para>
    /// </summary>
    public static int Run(AppBase app, WindowOptions? window = null, DesktopOptions? options = null)
    {
        if (OperatingSystem.IsWindows())
        {
            TerminalOutput.UseParentTerminal();
            TerminalOutput.UseUtf8InPipes();
        }

        window = MainWindowOf(window ?? new WindowOptions());
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return RunApp(app, window, options);
        }

        int exit = 1;
        Exception? failed = null;
        const int StackBytes = 16 * 1024 * 1024;
        var thread = new Thread(
            () =>
            {
                try
                {
                    exit = RunApp(app, window, options);
                }
                catch (Exception error)
                {
                    failed = error;
                }
            },
            StackBytes)
        {
            Name = "CushtyUI main",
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

    // The exit code of an app with no display to open its window on, or no renderer to draw it: 1, as any failure.
    private const int CannotStartExit = 1;

    private static int RunApp(AppBase app, WindowOptions mainOptions, DesktopOptions? options)
    {
        if (DevTools.IsEnabled && AskedSession.Run(Console.Out) is { } answered)
        {
            return answered;
        }

        // Before the GPU's device is started: a driver still making one as the process exits can crash it.
        if (!DevTools.IsEnabled && AsksForDevTools(Environment.GetCommandLineArgs()))
        {
            Console.Error.WriteLine("[cushtyui] " + DevTools.NotInThisBuild);
            return 2;
        }

        options ??= new DesktopOptions();
        // The GPU's driver takes a quarter of a second to start: it starts now, beside the fonts and the window.
        RendererFactory.StartDevice(options.Renderer);
        LinuxWebViews.DrawnWithVulkan = () => RendererFactory.DrawsWithVulkan(options.Renderer);
        if (options.Language != null)
        {
            AppLanguage.Set(options.Language);
        }

        // As the app starts: its Main may have set a culture since its words were first met.
        CultureInfo person = CultureInfo.CurrentCulture;
        AppLanguage.UsePerson(person, person.TwoLetterISOLanguageName);
        if (RunHeadless(app, mainOptions, options) is { } headlessExit)
        {
            return headlessExit;
        }

        long launchStart = Stopwatch.GetTimestamp();
        if (OperatingSystem.IsLinux())
        {
            if (SystemRegion.Read(person, Environment.GetEnvironmentVariable, SystemRegion.Find) is { } region)
            {
                AppLanguage.UsePerson(region, person.TwoLetterISOLanguageName);
            }
        }

        // A script shows the source language, the same on every machine; a person their own.
        if (options.Language == null && SystemLanguage.Read() is string language)
        {
            AppLanguage.Set(language);
        }

        LaunchTimeline.Mark("language");
        if (options.AppId != null)
        {
            DesktopPlatform.SetAppId(options.AppId); // read as each window opens
        }

        if (OperatingSystem.IsMacOS() && DesktopPlatform.UsesCocoa && options.MacMenuWords is { } words)
        {
            CocoaMenus.SetWords(words);
        }

        var clock = new SystemAnimationClock();
        // Reduced motion and the text size come off this thread, the portal's first answer while the fonts load.
        DesktopWindows? wakeOnPreferences = null;
        using var preferences = SystemPreferences.Start(() => Volatile.Read(ref wakeOnPreferences)?.WakeAny());
        double processAge = ProcessAge.Seconds();
        LaunchTimeline.Mark("preferences");

        using FontLibrary? fonts = LoadFonts(options);
        LaunchTimeline.Mark("fonts");
        using FontShaper? shaper = fonts?.CreateShaper(); // one shaper on the app thread serves every window
        LaunchTimeline.Mark("shaper");
        ImageSource.InstallDefaultDecoder();
        LaunchTimeline.Mark("images");
        preferences.WaitForFirstRead();
        LaunchTimeline.Mark("portal");
        UseDesktopsButtonLayout(mainOptions, preferences);

        using var windows = new DesktopWindows(options, clock, fonts, shaper) { Preferences = preferences };
        var mainHandle = new AppWindow(app, mainOptions, null, windows) { IsOpen = true };
        DesktopWindow main;
        try
        {
            main = windows.Create(mainHandle);
        }
        catch (Exception error) when (error is RendererUnavailableException or DisplayUnavailableException)
        {
            Console.Error.WriteLine("[cushtyui] " + error.Message);
            RendererFactory.FinishStartingDevice();
            return CannotStartExit;
        }

        LaunchTimeline.Mark("window");
        IPlatformWindow window = main.Window;
        Volatile.Write(ref wakeOnPreferences, windows);
        ImageSource.Loaded += windows.WakeAny; // a finished decode wakes the loop to lay it out

        // Ctrl+C or a kill closes the app the way its window would: the loop ends, the summary prints, OnClosed runs.
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            Volatile.Write(ref main.Ui.SharedQuit.Value, true);
            windows.WakeAny();
        }

        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

        using var loop = new DesktopLoop(app, options, mainOptions.Title, windows, main, preferences);
        PrintStart(main, loop.DisplayPending);
        using (DesktopPlatform.OpenPool())
        {
            windows.ApplyPending(); // windows opened from OnStart
            windows.Visibility.Open(main);
        }

        LaunchTimeline.Mark("shown");
        LaunchTimeline.Close();
        loop.Run();

        ImageSource.Loaded -= windows.WakeAny;
        windows.CloseAll(except: main);
        RenderLoop render = main.Render;
        // Read while the window still draws: stopping lets the GPU driver go, and with it what it held.
        long workingSet = Environment.WorkingSet;
        bool mainOpen = main.Handle.IsOpen; // else it closed before the last window did, and stopped then
        bool joined = !mainOpen || render.Stop(TimeSpan.FromSeconds(2));
        LastSessionStats = render.Stats;
        PrintSummary(render, processAge, joined, launchStart, workingSet);
        PrintSessionEnd(loop, fonts, windows.RenderError == render.Error ? null : windows.RenderError);
        loop.DisposeBridges();
        windows.CloseAll();
        windows.Unfinished.Finish(UnfinishedWork.Limit); // a save begun just before isn't cut off half written
        return windows.RenderError == null && !loop.ScriptFailed ? 0 : 1;
    }

    // Runs the app's --headless script in place of its window, if it was started with one: the exit code, else null.
    private static int? RunHeadless(AppBase app, WindowOptions window, DesktopOptions options)
    {
        return DevTools.IsEnabled && HeadlessScript.Requested(out string script, out bool inline)
            ? HeadlessScript.Run(app, window, options, script, inline)
            : null;
    }

    // Whether the app was started as its developer tools are: a build without them says so.
    private static bool AsksForDevTools(string[] args)
    {
        return Array.IndexOf(args, "--headless") > 0
            || Array.IndexOf(args, "--ask") > 0
            || Array.IndexOf(args, "--live") > 0
            || Environment.GetEnvironmentVariable("CUSHTY_HEADLESS") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("CUSHTY_LIVE") is { Length: > 0 };
    }

    private static FontLibrary? LoadFonts(DesktopOptions options)
    {
        FontLibrary? fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts == null)
        {
            Console.Error.WriteLine("[cushtyui] warning: no font found (set CUSHTY_FONT); text will not render.");
            return null;
        }

        options.AddFonts?.Invoke(fonts);
        return fonts;
    }

    // libadwaita's buttons go where the desktop's button layout says, which GNOME keeps in GSettings: the settings
    // portal gave it with the other preferences, as GTK reads it in a sandbox, before the first frame is drawn.
    private static void UseDesktopsButtonLayout(WindowOptions window, SystemPreferences preferences)
    {
        if (window.Frame != WindowFrame.System
            && FrameStyle.GtkButtonLayout == null
            && preferences.ButtonLayout is { } layout
            && FrameStyle.Current.Name == "adwaita")
        {
            FrameStyle.GtkButtonLayout = layout;
        }
    }

    /// <summary>
    /// The main window's options with the host's size where they give none, but for a side of a layer the screen gives.
    /// </summary>
    internal static WindowOptions MainWindowOf(WindowOptions window)
    {
        const int MainWidth = 960, MainHeight = 640;
        (int width, int height) = window.SizeOr(MainWidth, MainHeight);
        LayerRequest? layer = window.LayerRequest;
        return window with
        {
            Width = layer is { StretchesAcross: true } ? 0 : width,
            Height = layer is { StretchesDown: true } ? 0 : height,
        };
    }

    private static void PrintStart(DesktopWindow main, bool displayPending)
    {
        IPlatformWindow window = main.Window;
        (int pixelWidth, int pixelHeight) = window.PixelSize;
        Console.WriteLine(
            $"[cushtyui] {DesktopPlatform.Describe(window, main.Surface.Kind)} | {main.Render.RendererDescription}");
        if (ImageSource.AppDecoderName is { } decoder)
        {
            Console.WriteLine($"[cushtyui] images: {decoder}");
        }

        string drawable = $"scale {window.Scale:F2}, drawable {pixelWidth}x{pixelHeight} px";
        Console.WriteLine(displayPending
            ? $"[cushtyui] {drawable}"
            : $"[cushtyui] display {window.DisplayName}, {window.RefreshRate:F2} Hz, {drawable}");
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

    /// <summary>The frame statistics of the last window session to end, its summary's numbers, for tests.</summary>
    internal static FrameStats? LastSessionStats { get; private set; }

    private static void PrintSummary(
        RenderLoop render, double processAgeAtMain, bool joined, long launchStart, long workingSet)
    {
        FrameStats stats = render.Stats;
        Console.WriteLine("[cushtyui] ---- session summary ----");
        double mainMs = render.FirstPresentTime * 1000;
        double processMs = (processAgeAtMain * 1000) + mainMs;
        Console.WriteLine(
            $"  time to first present : {processMs:F0} ms after process start ({mainMs:F0} ms after Main)");
        string steps = LaunchTimeline.Describe(launchStart, render.FirstPresentTime, render.FirstTextPresentTime);
        Console.WriteLine($"  launch steps ms       : {steps}");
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
                    + $"refresh {feedback.RefreshMs:F2} ms; {feedback.HeldFrames} held, "
                    + $"{feedback.Discarded} discarded");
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
            : "not measured by this renderer";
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
        Console.WriteLine($"  working set           : {workingSet / (1024.0 * 1024.0):F1} MiB");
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
