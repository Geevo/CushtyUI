using GpuCs.UI;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GpuCs.Compositing;
using GpuCs.Diagnostics;
using GpuCs.Graphics.SdlGpu;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.AtSpi;
using GpuCs.Platform.Sdl3;
using GpuCs.Text.FreeType;

namespace GpuCs.Desktop;

/// <summary>Runs a <see cref="AppBase"/> in an SDL3 window rendered with SDL_GPU.</summary>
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
            return RunLoop(app, options);
        }

        int exit = 1;
        Exception? failed = null;
        const int StackBytes = 16 * 1024 * 1024;
        var thread = new Thread(
            () =>
            {
                try
                {
                    exit = RunLoop(app, options);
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

    private static int RunLoop(AppBase app, DesktopOptions? options)
    {
        options ??= new DesktopOptions();
        // The GPU's driver takes a quarter of a second to start: it starts now, beside the fonts and the window.
        RendererFactory.StartDevice(options.Renderer);
        if (DevTools.IsEnabled)
        {
            if (HeadlessScript.Requested(out string script, out bool inline))
            {
                return HeadlessScript.Run(app, options, script, inline);
            }
        }
        else if (Array.IndexOf(Environment.GetCommandLineArgs(), "--headless") > 0
            || Environment.GetEnvironmentVariable("GPUCS_HEADLESS") is { Length: > 0 })
        {
            Console.Error.WriteLine("[gpu-cs] " + DevTools.NotInThisBuild);
            return 2;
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

        using var fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts != null)
        {
            options.AddFonts?.Invoke(fonts);
        }

        LaunchTimeline.Mark("fonts");
        using HarfBuzzShaper? shaper = fonts?.CreateShaper(); // one shaper on the app thread serves every window
        if (fonts == null)
        {
            Console.Error.WriteLine("[gpu-cs] warning: no font found (set GPUCS_FONT); text will not render.");
        }

        LaunchTimeline.Mark("shaper");
        GpuCs.Imaging.ImageSource.InstallDefaultDecoder(SdlImage.TryCreate());
        LaunchTimeline.Mark("images");

        preferences.WaitForFirstRead();
        LaunchTimeline.Mark("portal");
        // libadwaita's buttons go where the desktop's button layout says, which GNOME keeps in GSettings: the settings
        // portal gave it with the other preferences, as GTK reads it in a sandbox, before the first frame is drawn.
        if (options.Frame == WindowFrame.Custom
            && FrameStyle.GtkButtonLayout == null
            && preferences.ButtonLayout is { } layout
            && FrameStyle.Current.Name == "adwaita")
        {
            FrameStyle.GtkButtonLayout = layout;
        }

        using var windows = new DesktopWindows(options, clock, fonts, shaper) { Preferences = preferences };
        var mainOptions = new WindowOptions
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
        var mainHandle = new AppWindow(app, mainOptions, null, windows) { IsOpen = true };
        DesktopWindow main = windows.Create(mainHandle, show: false);
        LaunchTimeline.Mark("window");
        UiContext ui = main.Ui;
        Sdl3Window window = main.Window;
        Volatile.Write(ref wakeOnPreferences, window);
        RenderLoop render = main.Render;
        GpuCs.Imaging.ImageSource.Loaded = window.WakePlain; // a finished decode wakes the loop to lay it out
        // Ctrl+C or a kill closes the app the way its window would: the loop ends, the summary prints, OnClosed runs.
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            Volatile.Write(ref ui.SharedQuit.Value, true);
            window.WakePlain();
        }

        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

        // SDL packs its version as major * 1000000 + minor * 1000 + micro.
        int sdlVersion = Sdl3Window.SdlVersion;
        int major = sdlVersion / 1000000;
        int minor = sdlVersion / 1000 % 1000;
        int micro = sdlVersion % 1000;
        (int pixelWidth, int pixelHeight) = window.PixelSize;
        Console.WriteLine(
            $"[gpu-cs] SDL {major}.{minor}.{micro} ({window.VideoDriver}, {main.Surface.Kind}) | "
                + $"{render.RendererDescription}");
        Console.WriteLine($"[gpu-cs] images: {GpuCs.Imaging.ImageSource.Decoder.Name}");
        // On Wayland a window is on no display until the compositor shows it, and SDL answers with the primary
        // one until then: the display is reported once the window is on it (a DisplayChanged event, or shortly
        // after the first frame if it landed on the primary display and SDL had nothing to change).
        bool displayPending = window.VideoDriver == "wayland";
        uint displayShown = displayPending ? 0 : window.DisplayId;
        string drawable = $"scale {window.Scale:F2}, drawable {pixelWidth}x{pixelHeight} px";
        Console.WriteLine(displayPending
            ? $"[gpu-cs] {drawable}"
            : $"[gpu-cs] display {window.DisplayName}, {window.RefreshRate:F2} Hz, {drawable}");

        // Accessibility connects in the background; requests are answered on this thread between batches.
        WindowSemantics semantics = windows.Semantics;
        using AtSpiBridge? a11y = app.SemanticTree != null
            ? AtSpiBridge.Start(semantics, semantics, options.Title, window.WakePlain, frames: semantics)
            : null;
        // Windows: UI Automation, answered from each window's WM_GETOBJECT, which the window procedure hands to the
        // bridge.
        using GpuCs.Platform.Uia.UiaBridge? uia = OperatingSystem.IsWindows() && app.SemanticTree != null
            ? GpuCs.Platform.Uia.UiaBridge.Start(semantics, semantics, windows.FrameOf, window.WakePlain)
            : null;
        if (uia != null)
        {
            Sdl3Window.GetObject = uia.TryHandleGetObject;
        }

        windows.ApplyPending(); // windows opened from OnStart
        window.Show();
        LaunchTimeline.Mark("shown");
        LaunchTimeline.Close();

        LiveScript? live = DevTools.IsEnabled ? LiveScript.FromCommandLine()?.Bind(app, render) : null;

        // Whole-loop allocation check: frame and update counters miss whatever runs between them.
        double loopBaselineAt = ui.Now + LoopWarmUpSeconds;
        long mainBase = -1;
        long processBase = 0;
        List<DesktopWindow> open = windows.Open;
        // One batch: every pending event of every window handled, then published once. The loop below runs it, and so
        // does a size loop of Windows' own (see ModalPump), which holds the thread while a window's edge is dragged.
        // poll false handles just the one event, leaving the queue, whose events may describe a size the window no
        // longer has.
        bool sizeLoop = false; // inside Windows' size loop's pump (ModalPump)
        void Batch(bool got, PlatformEvent platformEvent, bool poll = true)
        {
            // Handle the whole batch of pending events (of every window) before publishing once.
            while (got)
            {
                DesktopWindow? target = platformEvent.WindowId == 0 ? main : windows.Find(platformEvent.WindowId);
                if (platformEvent.Kind == PlatformEventKind.SystemThemeChanged)
                {
                    // Not a window's event: every window hears it.
                    for (int i = 0; i < open.Count; i++)
                    {
                        open[i].HadEvents = true;
                        Handle(open[i].App, open[i].Ui, in platformEvent);
                    }
                }
                else if (target != null)
                {
                    target.HadEvents = true;
                    if (platformEvent.Kind == PlatformEventKind.PresentationChanged)
                    {
                        target.Render.AcknowledgePresentationChanged();
                    }
                    else if (platformEvent.Kind == PlatformEventKind.DisplayChanged && target == main)
                    {
                        PrintDisplay(window, ref displayPending, ref displayShown);
                    }
                    else if (platformEvent.Kind is PlatformEventKind.Activated or PlatformEventKind.Deactivated)
                    {
                        target.Handle.IsActive = platformEvent.Kind == PlatformEventKind.Activated;
                        target.Handle.Origin = target.Window.Position;
                    }

                    bool stateChanged = platformEvent.Kind
                        is PlatformEventKind.Activated
                        or PlatformEventKind.Deactivated;
                    WindowCapabilities capabilities = target.Window.Capabilities;
                    if (capabilities != target.WasCapabilities)
                    {
                        stateChanged = true; // the compositor's wm_capabilities: the buttons follow
                        target.WasCapabilities = capabilities;
                    }

                    if (platformEvent.Kind is PlatformEventKind.Resized
                        or PlatformEventKind.Shown
                        or PlatformEventKind.WindowStateChanged
                        or PlatformEventKind.Activated
                        or PlatformEventKind.Deactivated)
                    {
                        bool maximized = target.Window.IsMaximized;
                        if (maximized != target.WasMaximized)
                        {
                            stateChanged = true;
                        }

                        target.WasMaximized = maximized;
                    }

                    // In Windows' size loop the frame of a size is shown before the window has it (ModalSizing), so the
                    // window's own word of that size has nothing left to do: laying the page out again and drawing
                    // another frame held the next size's frame back by 3 ms of each step.
                    bool shown = sizeLoop && ShownAlready(in platformEvent, target.Render.PresentedPixelSize);
                    if (platformEvent.Kind != PlatformEventKind.WindowStateChanged && !shown)
                    {
                        Handle(target.App, target.Ui, in platformEvent);
                    }

                    if (stateChanged && platformEvent.Kind == PlatformEventKind.Activated)
                    {
                        preferences.Refresh(); // Windows: no message says its settings changed
                    }

                    if (stateChanged)
                    {
                        var stateEvent = new PlatformEvent
                        {
                            Kind = PlatformEventKind.WindowStateChanged,
                            WindowId = platformEvent.WindowId,
                        };
                        Handle(target.App, target.Ui, stateEvent);
                    }
                }

                if (ui.QuitRequested)
                {
                    break;
                }

                got = poll && Sdl3Window.PollAny(out platformEvent);
            }

            windows.DeliverDialogs();
            preferences.ApplyChanges(open, PreferencesChangedHandler);
            for (int i = 0; i < open.Count; i++)
            {
                // A window on the CPU, from its start or after repeated device losses, has its motion off.
                DesktopWindow each = open[i];
                if (each.Render.IsSoftware != each.Ui.SoftwareRendering)
                {
                    each.Ui.SoftwareRendering = each.Render.IsSoftware;
                    var changed = new PlatformEvent { Kind = PlatformEventKind.SystemPreferencesChanged };
                    PreferencesChangedHandler(each, changed);
                }
            }

            live?.Step(ui);
            for (int i = 0; i < open.Count && !ui.QuitRequested; i++)
            {
                DesktopWindow each = open[i];
                while (!ui.QuitRequested && each.Ui.TryTakePostedEvent(out PlatformEvent posted))
                {
                    Handle(each.App, each.Ui, in posted);
                }
            }

            a11y?.Pump();
            uia?.Pump();
            for (int i = 0; i < open.Count; i++)
            {
                DesktopWindow each = open[i];
                if (!ui.QuitRequested)
                {
                    each.App.OnEventsHandled(each.Ui);
                }

                if (each.Ui.Now >= each.App.NextTimer(each.Ui))
                {
                    each.App.OnTimer(each.Ui);
                }

                each.Ui.RestIfDue(each.App);

                // The main window publishes every batch (as it always has); others only when they have something.
                if (each == main || each.HadEvents || each.Ui.HasUncommitted)
                {
                    each.Ui.Commit();
                }

                // After the batch that had the size it came up with, so its first frame isn't of the size before.
                if (each.Window.IsShown)
                {
                    each.Render.Shown();
                }

                each.HadEvents = false;
            }

            windows.ApplyPending();
            a11y?.AfterCommit();
            uia?.AfterCommit();
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got)
            {
                GpuCs.Diagnostics.ResizeTrace.Log("main", "committed");
            }
        }

        // Windows resizes a window as soon as its size loop has been told, and until a frame of the new size arrives it
        // shows the last one stretched to it, which looks like the whole window slightly resizing and lagging behind
        // the edge (about 8 ms of every step, the same in every present mode). So the loop is told here first, with
        // the size the window is about to have, and the frame at that size is presented before the window gets it.
        void WaitForPresent(DesktopWindow target, int pixelWidth, int pixelHeight, uint moveId = 0)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0)
            {
                return;
            }

            long start = Stopwatch.GetTimestamp();
            long until = start + (Stopwatch.Frequency / 25); // 40 ms: never hold the window longer than that
            var spin = new SpinWait();
            while (target.Render.PresentedPixelSize != (pixelWidth, pixelHeight) && Stopwatch.GetTimestamp() < until)
            {
                if (moveId != 0 && target.Render.FrameWaitingForMove)
                {
                    // The frame of the new size is drawn: the window takes that size now, and the frame follows it.
                    Sdl3Window.MoveToSizing(moveId);
                    target.Render.Moved();
                    if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                    {
                        GpuCs.Diagnostics.ResizeTrace.Log("main", $"moved the window to {pixelWidth}x{pixelHeight}");
                    }
                }

                spin.SpinOnce(sleep1Threshold: -1);
            }

            target.Render.EndHold();

            if (GpuCs.Diagnostics.ResizeTrace.Enabled)
            {
                double waited = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                GpuCs.Diagnostics.ResizeTrace.Log(
                    "main",
                    $"waited {waited:F1} ms for {pixelWidth}x{pixelHeight}, "
                        + $"presented {target.Render.PresentedPixelSize}");
            }
        }

        if (OperatingSystem.IsWindows())
        {
            Sdl3Window.ModalPump = id =>
            {
                if (ui.QuitRequested || !Sdl3Window.PollAny(out PlatformEvent pending))
                {
                    return;
                }

                sizeLoop = true;
                Batch(true, pending);
                sizeLoop = false;
                DesktopWindow target = windows.Find(id) ?? main;
                (int width, int height) = target.Window.PixelSize;
                int inset = target.Window.Inset;
                WaitForPresent(target, width + (2 * inset), height + (2 * inset));
            };
            // GPUCS_SIZING_AHEAD=0 lets the window lead (a diagnostic).
            if (Environment.GetEnvironmentVariable("GPUCS_SIZING_AHEAD") != "0")
            {
                Sdl3Window.ModalSizing = (id, width, height) =>
                {
                    if (ui.QuitRequested || width <= 0 || height <= 0)
                    {
                        return;
                    }

                    DesktopWindow target = windows.Find(id) ?? main;
                    if (target.Window.Inset != 0)
                    {
                        return; // a margin of ours (Wayland) has its own sizes; Windows has none
                    }

                    var resized = new PlatformEvent
                    {
                        Kind = PlatformEventKind.Resized,
                        WindowId = id,
                        Width = width,
                        Height = height,
                        Scale = target.Window.Scale,
                    };
                    target.Render.HoldForMove();
                    Batch(true, resized, poll: false);
                    WaitForPresent(target, width, height, id);
                };
            }
        }

        while (!ui.QuitRequested)
        {
            if (mainBase < 0 && ui.Now >= loopBaselineAt)
            {
                mainBase = GC.GetAllocatedBytesForCurrentThread();
                processBase = GC.GetTotalAllocatedBytes(precise: true);
            }

            int timeout = windows.TimeoutMs();
            if (live != null && live.TimeoutMs(ui.Now) is int liveMs and >= 0)
            {
                timeout = timeout < 0 ? liveMs : Math.Min(timeout, liveMs);
            }

            if (displayPending)
            {
                double shown = render.FirstPresentTime;
                if (!double.IsNaN(shown) && ui.Now - shown >= DisplaySettleSeconds)
                {
                    PrintDisplay(window, ref displayPending, ref displayShown);
                }
                else
                {
                    timeout = timeout < 0 ? DisplayPollMs : Math.Min(timeout, DisplayPollMs);
                }
            }

            bool got = Sdl3Window.WaitAny(out PlatformEvent platformEvent, timeout);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got && platformEvent.Kind == PlatformEventKind.Resized)
            {
                GpuCs.Diagnostics.ResizeTrace.Log("main", "woke with a resize");
            }

            Batch(got, platformEvent);
            if (windows.RenderError != null)
            {
                break;
            }
        }

        Sdl3Window.GetObject = null;
        Sdl3Window.ModalPump = null;
        Sdl3Window.ModalSizing = null;
        long mainLoop = mainBase < 0 ? -1 : GC.GetAllocatedBytesForCurrentThread() - mainBase;
        long processAll = mainBase < 0 ? -1 : GC.GetTotalAllocatedBytes(precise: true) - processBase;
        windows.CloseAll(except: main);
        bool joined = render.Stop(TimeSpan.FromSeconds(2));
        LastSessionStats = render.Stats;
        PrintSummary(render, processAge, joined, launchStart);
        if (mainBase >= 0)
        {
            Console.WriteLine(
                $"  after {LoopWarmUpSeconds:F0} s warm-up   : main thread allocated {mainLoop} bytes, "
                    + $"whole process {processAll} bytes");
        }

        if (fonts != null)
        {
            Console.WriteLine($"  fonts                 : {string.Join(", ", fonts.Paths.Select(Path.GetFileName))}");
        }

        if (windows.RenderError is { } error && error != render.Error)
        {
            Console.WriteLine($"  error in another window: {error.Message}");
        }

        app.OnClosed(ui);
        return windows.RenderError == null && live?.Failed != true ? 0 : 1;
    }

    private const double DisplaySettleSeconds = 0.05;
    private const int DisplayPollMs = 20;

    /// <summary>
    /// Prints the display line unless it was already printed for this display (the fallback can run before SDL's
    /// event).
    /// </summary>
    private static void PrintDisplay(Sdl3Window window, ref bool pending, ref uint shown)
    {
        pending = false;
        uint id = window.DisplayId;
        if (id == shown)
        {
            return;
        }

        shown = id;
        Console.WriteLine($"[gpu-cs] display {window.DisplayName}, {window.RefreshRate:F2} Hz");
    }

    private static readonly Action<DesktopWindow, PlatformEvent> PreferencesChangedHandler = (window, platformEvent) =>
    {
        window.HadEvents = true;
        Handle(window.App, window.Ui, in platformEvent);
    };

    internal static void Handle(AppBase app, UiContext ui, in PlatformEvent platformEvent)
    {
        if (platformEvent.Kind is not (PlatformEventKind.None or PlatformEventKind.DisplayChanged
            or PlatformEventKind.Wake or PlatformEventKind.PresentationChanged))
        {
            ui.MarkActive();
        }

        switch (platformEvent.Kind)
        {
            case PlatformEventKind.None:
            case PlatformEventKind.DisplayChanged:
            case PlatformEventKind.Wake:
                return;
            case PlatformEventKind.Activated:
            case PlatformEventKind.Deactivated:
                // A frame of the window's own changes its shadow with focus, as the desktop's frames do.
                ui.Send(CompositorCommand.WindowActive(platformEvent.Kind == PlatformEventKind.Activated, ui.Now));
                // Back from another app, which may have installed a font: characters that had none may have one.
                if (platformEvent.Kind == PlatformEventKind.Activated && ui.Shaper?.RefreshFonts() == true)
                {
                    app.OnEvent(ui, new PlatformEvent { Kind = PlatformEventKind.FontsChanged });
                }

                return;
            case PlatformEventKind.Quit:
                ui.Quit();
                return;
            case PlatformEventKind.CloseRequested:
                if (ui.Blocked)
                {
                    // A dialog is open over it.
                    ui.Window!.ModalChild?.Raise();
                    return;
                }

                if (app.OnCloseRequested(ui))
                {
                    ui.CloseWindow();
                }

                return;
            case PlatformEventKind.Resized:
                {
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    ApplySize(ui, platformEvent.Width, platformEvent.Height, platformEvent.Scale, platformEvent.Inset);
                    ui.Send(CompositorCommand.WindowHidden(false, ui.Now)); // shown, restored or resized: visible
                    app.OnResize(ui);
                    if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                    {
                        double took = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        GpuCs.Diagnostics.ResizeTrace.Log(
                            "main",
                            $"app resized to {platformEvent.Width}x{platformEvent.Height} in {took:F2} ms");
                    }

                    return;
                }
            case PlatformEventKind.Hidden:
                ui.Send(CompositorCommand.WindowHidden(true, ui.Now)); // a spinner stops drawing frames
                return;
            case PlatformEventKind.Shown:
                ui.Send(CompositorCommand.WindowHidden(false, ui.Now));
                return;
            case PlatformEventKind.Exposed:
                ui.Send(CompositorCommand.WindowHidden(false, ui.Now));
                // Re-sending the unchanged viewport marks the compositor dirty, so the render thread
                // presents once; the renderer skips reconfiguring for an unchanged size.
                int surfaceWidth = platformEvent.Width + (2 * platformEvent.Inset);
                int surfaceHeight = platformEvent.Height + (2 * platformEvent.Inset);
                ui.Send(CompositorCommand.Viewport(
                    surfaceWidth,
                    surfaceHeight,
                    platformEvent.Scale,
                    ui.Now,
                    platformEvent.Inset));
                if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                {
                    GpuCs.Diagnostics.ResizeTrace.Log("main", "exposed: forcing a present");
                }

                return;
            case PlatformEventKind.PresentationChanged:
                app.OnEvent(ui, in platformEvent); // not user input: no latency stamp
                return;
            case PlatformEventKind.SystemThemeChanged:
                ui.SystemTheme = platformEvent.SystemTheme;
                app.OnEvent(ui, in platformEvent);
                return;
            case PlatformEventKind.WindowStateChanged:
            case PlatformEventKind.SystemPreferencesChanged:
                app.OnEvent(ui, in platformEvent); // not user input: no latency stamp
                return;
            default:
                if (ui.Blocked && BlockedByModal(platformEvent.Kind))
                {
                    if (platformEvent.Kind == PlatformEventKind.PointerDown)
                    {
                        ui.Window!.ModalChild?.Raise();
                    }

                    return;
                }

                ui.BeginInput(platformEvent.Timestamp);
                app.OnEvent(ui, in platformEvent);
                ui.EndInput();
                return;
        }
    }

    /// <summary>
    /// Input a window with a modal child open does not get (leaving, focus and size changes still arrive).
    /// </summary>
    internal static bool BlockedByModal(PlatformEventKind kind) => kind
        is PlatformEventKind.PointerMove
        or PlatformEventKind.PointerDown
        or PlatformEventKind.PointerUp
        or PlatformEventKind.Wheel
        or PlatformEventKind.KeyDown
        or PlatformEventKind.KeyUp
        or PlatformEventKind.TextInput
        or PlatformEventKind.TextEditing
        or PlatformEventKind.DropBegin
        or PlatformEventKind.DropPosition
        or PlatformEventKind.DropFile
        or PlatformEventKind.DropText
        or PlatformEventKind.DropComplete;

    /// <summary>
    /// The window is <paramref name="pixelWidth"/> by <paramref name="pixelHeight"/>, its surface that and
    /// <paramref name="inset"/> round it.
    /// </summary>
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

    internal static void ApplySize(UiContext ui, int pixelWidth, int pixelHeight, float scale, int inset = 0)
    {
        ui.Scale = scale;
        ui.Width = pixelWidth / scale;
        ui.Height = pixelHeight / scale;
        int surfaceWidth = pixelWidth + (2 * inset);
        int surfaceHeight = pixelHeight + (2 * inset);
        ui.Send(CompositorCommand.Viewport(surfaceWidth, surfaceHeight, scale, ui.Now, inset));
    }

    private const double LoopWarmUpSeconds = 5;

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
