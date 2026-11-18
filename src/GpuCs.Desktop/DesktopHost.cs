using System.Diagnostics;
using System.Runtime.InteropServices;
using GpuCs.Compositing;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.AtSpi;
using GpuCs.Platform.Sdl3;
using GpuCs.Text.FreeType;

namespace GpuCs.Desktop;

/// <summary>Runs a <see cref="DesktopApp"/> in an SDL3 window rendered with Dawn.</summary>
public static class DesktopHost
{
    /// <summary>
    /// Must be called from the process main thread. Returns when the app quits (or its main window closes).
    /// <para>On Windows the loop runs in a single-threaded apartment, which OLE drag and drop needs to take files and text
    /// dragged in from other apps, and .NET's main thread is a multi-threaded one unless <c>Main</c> says otherwise (an app
    /// written with top-level statements can't): if the caller isn't in one, this runs the loop on a thread that is, and
    /// waits for it.</para>
    /// </summary>
    public static int Run(DesktopApp app, DesktopOptions? options = null)
    {
        if (!OperatingSystem.IsWindows() || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return RunLoop(app, options);
        int exit = 1;
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { exit = RunLoop(app, options); }
            catch (Exception e) { failed = e; }
        }, 16 * 1024 * 1024) { Name = "gpu-cs main" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
        return exit;
    }

    private static int RunLoop(DesktopApp app, DesktopOptions? options)
    {
        options ??= new DesktopOptions();
        if (DevTools.IsEnabled)
        {
            if (HeadlessScript.Requested(out string script, out bool inline)) return HeadlessScript.Run(app, options, script, inline);
        }
        else if (Array.IndexOf(Environment.GetCommandLineArgs(), "--headless") > 0 || Environment.GetEnvironmentVariable("GPUCS_HEADLESS") is { Length: > 0 })
        {
            Console.Error.WriteLine("[gpu-cs] " + DevTools.NotInThisBuild);
            return 2;
        }
        var clock = new SystemAnimationClock();
        double processAge = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;

        using FontLibrary? fonts = FontLibrary.CreateDefault(options.Fonts);
        if (fonts != null) options.AddFonts?.Invoke(fonts);
        using HarfBuzzShaper? shaper = fonts?.CreateShaper(); // one shaper on the app thread serves every window
        if (fonts == null) Console.Error.WriteLine("[gpu-cs] warning: no font found (set GPUCS_FONT); text will not render.");
        GpuCs.Imaging.ImageSource.InstallDefaultDecoder(SdlImage.TryCreate());

        // libadwaita's buttons go where the desktop's button layout says, which GNOME keeps in GSettings: read it from
        // the settings portal, as GTK does in a sandbox, before the first frame is drawn.
        if (options.Frame == WindowFrame.Custom && FrameStyle.GtkButtonLayout == null && FrameStyle.Current.Name == "adwaita"
            && PortalSettings.ReadString("org.gnome.desktop.wm.preferences", "button-layout") is { Length: > 0 } layout)
            FrameStyle.GtkButtonLayout = layout;

        using var windows = new DesktopWindows(options, clock, fonts, shaper);
        var mainHandle = new AppWindow(app, new WindowOptions { Title = options.Title, Width = options.Width, Height = options.Height, MinWidth = options.MinWidth, MinHeight = options.MinHeight, Frame = options.Frame }, null, windows) { IsOpen = true };
        DesktopWindow main = windows.Create(mainHandle, show: false);
        UiContext ui = main.Ui;
        Sdl3Window window = main.Window;
        RenderLoop render = main.Render;
        GpuCs.Imaging.ImageSource.Loaded = window.WakePlain; // a finished decode wakes the loop to lay it out
        // Ctrl+C or a kill closes the app the way its window would: the loop ends, the summary prints, OnClosed runs.
        Action<PosixSignalContext> stop = context =>
        {
            context.Cancel = true;
            Volatile.Write(ref ui.SharedQuit.Value, true);
            window.WakePlain();
        };
        using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, stop);
        using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, stop);

        int v = Sdl3Window.SdlVersion;
        (int pw, int ph) = window.PixelSize;
        Console.WriteLine($"[gpu-cs] SDL {v / 1000000}.{v / 1000 % 1000}.{v % 1000} ({window.VideoDriver}, {main.Surface.Kind}) | {render.RendererDescription}");
        Console.WriteLine($"[gpu-cs] images: {GpuCs.Imaging.ImageSource.Decoder.Name}");
        // On Wayland a window is on no display until the compositor shows it, and SDL answers with the primary
        // one until then: the display is reported once the window is on it (a DisplayChanged event, or shortly
        // after the first frame if it landed on the primary display and SDL had nothing to change).
        bool displayPending = window.VideoDriver == "wayland";
        uint displayShown = displayPending ? 0 : window.DisplayId;
        Console.WriteLine(displayPending
            ? $"[gpu-cs] scale {window.Scale:F2}, drawable {pw}x{ph} px"
            : $"[gpu-cs] display {window.DisplayName}, {window.RefreshRate:F2} Hz, scale {window.Scale:F2}, drawable {pw}x{ph} px");

        // Accessibility connects in the background; requests are answered on this thread between batches.
        using AtSpiBridge? a11y = app.SemanticTree != null
            ? AtSpiBridge.Start(windows.Semantics, windows.Semantics, options.Title, window.WakePlain, frames: windows.Semantics) : null;
        // Windows: UI Automation, answered from each window's WM_GETOBJECT, which the window procedure hands to the bridge.
        using GpuCs.Platform.Uia.UiaBridge? uia = OperatingSystem.IsWindows() && app.SemanticTree != null
            ? GpuCs.Platform.Uia.UiaBridge.Start(windows.Semantics, windows.Semantics, hwnd => windows.FrameOf(hwnd), window.WakePlain) : null;
        if (uia != null)
            Sdl3Window.GetObject = (nint hwnd, nint wParam, nint lParam, out nint result) => uia.TryHandleGetObject(hwnd, wParam, lParam, out result);
        windows.ApplyPending(); // windows opened from OnStart
        window.Show();

        LiveScript? live = DevTools.IsEnabled ? LiveScript.FromCommandLine()?.Bind(app, render) : null;

        // Whole-loop allocation check: frame and update counters miss whatever runs between them.
        double loopBaselineAt = ui.Now + LoopWarmUpSeconds;
        long mainBase = -1, processBase = 0;
        List<DesktopWindow> open = windows.Open;
        // One batch: every pending event of every window handled, then published once. The loop below runs it, and so does
        // a size loop of Windows' own (see ModalPump), which holds the thread while a window's edge is dragged.
        // poll false handles just the one event, leaving the queue, whose events may describe a size the window no longer has.
        void Batch(bool got, PlatformEvent ev, bool poll = true)
        {
            // Handle the whole batch of pending events (of every window) before publishing once.
            while (got)
            {
                DesktopWindow? w = ev.WindowId == 0 ? main : windows.Find(ev.WindowId);
                if (ev.Kind == PlatformEventKind.SystemThemeChanged)
                {
                    // Not a window's event: every window hears it.
                    for (int i = 0; i < open.Count; i++)
                    {
                        open[i].HadEvents = true;
                        Handle(open[i].App, open[i].Ui, in ev);
                    }
                }
                else if (w != null)
                {
                    w.HadEvents = true;
                    if (ev.Kind == PlatformEventKind.PresentationChanged) w.Render.AcknowledgePresentationChanged();
                    else if (ev.Kind == PlatformEventKind.DisplayChanged && w == main) PrintDisplay(window, ref displayPending, ref displayShown);
                    else if (ev.Kind is PlatformEventKind.Activated or PlatformEventKind.Deactivated)
                    {
                        w.Handle.IsActive = ev.Kind == PlatformEventKind.Activated;
                        w.Handle.Origin = w.Window.Position;
                    }
                    bool stateChanged = ev.Kind is PlatformEventKind.Activated or PlatformEventKind.Deactivated;
                    if (ev.Kind is PlatformEventKind.Resized or PlatformEventKind.Shown or PlatformEventKind.WindowStateChanged
                        or PlatformEventKind.Activated or PlatformEventKind.Deactivated)
                    {
                        bool maximized = w.Window.IsMaximized;
                        if (maximized != w.WasMaximized) stateChanged = true;
                        w.WasMaximized = maximized;
                    }
                    if (ev.Kind != PlatformEventKind.WindowStateChanged) Handle(w.App, w.Ui, in ev);
                    if (stateChanged) Handle(w.App, w.Ui, new PlatformEvent { Kind = PlatformEventKind.WindowStateChanged, WindowId = ev.WindowId });
                }
                if (ui.QuitRequested) break;
                got = poll && Sdl3Window.PollAny(out ev);
            }
            windows.DeliverDialogs();
            live?.Step(ui);
            for (int i = 0; i < open.Count && !ui.QuitRequested; i++)
            {
                DesktopWindow w = open[i];
                while (!ui.QuitRequested && w.Ui.TryTakePostedEvent(out PlatformEvent posted)) Handle(w.App, w.Ui, in posted);
            }
            a11y?.Pump();
            uia?.Pump();
            for (int i = 0; i < open.Count; i++)
            {
                DesktopWindow w = open[i];
                if (!ui.QuitRequested) w.App.OnEventsHandled(w.Ui);
                if (w.Ui.Now >= w.App.NextTimer(w.Ui)) w.App.OnTimer(w.Ui);
                // The main window publishes every batch (as it always has); others only when they have something.
                if (w == main || w.HadEvents || w.Ui.HasUncommitted) w.Ui.Commit();
                w.HadEvents = false;
            }
            windows.ApplyPending();
            a11y?.AfterCommit();
            uia?.AfterCommit();
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got) GpuCs.Diagnostics.ResizeTrace.Log("main", "committed");
        }
        // Windows resizes a window as soon as its size loop has been told, and until a frame of the new size arrives it shows
        // the last one stretched to it, which looks like the whole window slightly resizing and lagging behind the edge
        // (about 8 ms of every step, the same in every present mode). So the loop is told here first, with the size the
        // window is about to have, and the frame at that size is presented before the window gets it.
        void WaitForPresent(DesktopWindow target, int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0) return;
            long start = Stopwatch.GetTimestamp(), until = start + Stopwatch.Frequency / 25; // 40 ms: never hold the window longer than that
            var spin = new SpinWait();
            while (target.Render.PresentedPixelSize != (pixelWidth, pixelHeight) && Stopwatch.GetTimestamp() < until) spin.SpinOnce(sleep1Threshold: -1);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                GpuCs.Diagnostics.ResizeTrace.Log("main", $"waited {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms for {pixelWidth}x{pixelHeight}, presented {target.Render.PresentedPixelSize}");
        }
        if (OperatingSystem.IsWindows())
        {
            Sdl3Window.ModalPump = id =>
            {
                if (ui.QuitRequested || !Sdl3Window.PollAny(out PlatformEvent pending)) return;
                Batch(true, pending);
                DesktopWindow target = windows.Find(id) ?? main;
                (int pw2, int ph2) = target.Window.PixelSize;
                int inset = target.Window.Inset;
                WaitForPresent(target, pw2 + 2 * inset, ph2 + 2 * inset);
            };
            if (Environment.GetEnvironmentVariable("GPUCS_SIZING_AHEAD") != "0") // 0: let the window lead (a diagnostic)
            Sdl3Window.ModalSizing = (id, pw2, ph2) =>
            {
                if (ui.QuitRequested || pw2 <= 0 || ph2 <= 0) return;
                DesktopWindow target = windows.Find(id) ?? main;
                if (target.Window.Inset != 0) return; // a margin of ours (Wayland) has its own sizes; Windows has none
                Batch(true, new PlatformEvent { Kind = PlatformEventKind.Resized, WindowId = id, Width = pw2, Height = ph2, Scale = target.Window.Scale }, poll: false);
                WaitForPresent(target, pw2, ph2);
            };
        }

        while (!ui.QuitRequested)
        {
            if (mainBase < 0 && ui.Now >= loopBaselineAt)
            {
                mainBase = GC.GetAllocatedBytesForCurrentThread();
                processBase = GC.GetTotalAllocatedBytes(precise: true);
            }
            int timeout = windows.TimeoutMs();
            if (live != null && live.TimeoutMs(ui.Now) is int liveMs and >= 0) timeout = timeout < 0 ? liveMs : Math.Min(timeout, liveMs);
            if (displayPending)
            {
                double shown = render.FirstPresentTime;
                if (!double.IsNaN(shown) && ui.Now - shown >= DisplaySettleSeconds) PrintDisplay(window, ref displayPending, ref displayShown);
                else timeout = timeout < 0 ? DisplayPollMs : Math.Min(timeout, DisplayPollMs);
            }
            bool got = Sdl3Window.WaitAny(out PlatformEvent ev, timeout);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got && ev.Kind == PlatformEventKind.Resized) GpuCs.Diagnostics.ResizeTrace.Log("main", "woke with a resize");
            Batch(got, ev);
            if (windows.RenderError != null) break;
        }

        Sdl3Window.GetObject = null;
        Sdl3Window.ModalPump = null;
        Sdl3Window.ModalSizing = null;
        long mainLoop = mainBase < 0 ? -1 : GC.GetAllocatedBytesForCurrentThread() - mainBase;
        long processAll = mainBase < 0 ? -1 : GC.GetTotalAllocatedBytes(precise: true) - processBase;
        windows.CloseAll(except: main);
        bool joined = render.Stop(TimeSpan.FromSeconds(2));
        PrintSummary(render, processAge, joined);
        if (mainBase >= 0)
            Console.WriteLine($"  after {LoopWarmUpSeconds:F0} s warm-up   : main thread allocated {mainLoop} bytes, whole process {processAll} bytes");
        if (fonts != null) Console.WriteLine($"  fonts                 : {string.Join(", ", fonts.Paths.Select(Path.GetFileName))}");
        if (windows.RenderError is { } error && error != render.Error) Console.WriteLine($"  error in another window: {error.Message}");
        app.OnClosed(ui);
        return windows.RenderError == null && live?.Failed != true ? 0 : 1;
    }

    private const double DisplaySettleSeconds = 0.05;
    private const int DisplayPollMs = 20;

    /// <summary>Prints the display line unless it was already printed for this display (the fallback can run before SDL's event).</summary>
    private static void PrintDisplay(Sdl3Window window, ref bool pending, ref uint shown)
    {
        pending = false;
        uint id = window.DisplayId;
        if (id == shown) return;
        shown = id;
        Console.WriteLine($"[gpu-cs] display {window.DisplayName}, {window.RefreshRate:F2} Hz");
    }

    internal static void Handle(DesktopApp app, UiContext ui, in PlatformEvent ev)
    {
        switch (ev.Kind)
        {
            case PlatformEventKind.None:
            case PlatformEventKind.DisplayChanged:
            case PlatformEventKind.Wake:
                return;
            case PlatformEventKind.Activated:
            case PlatformEventKind.Deactivated:
                // A frame of the window's own changes its shadow with focus, as the desktop's frames do.
                ui.Send(CompositorCommand.WindowActive(ev.Kind == PlatformEventKind.Activated, ui.Now));
                return;
            case PlatformEventKind.Quit:
                ui.Quit();
                return;
            case PlatformEventKind.CloseRequested:
                if (ui.Blocked) { ui.Window!.ModalChild?.Raise(); return; } // a dialog is open over it
                if (app.OnCloseRequested(ui)) ui.CloseWindow();
                return;
            case PlatformEventKind.Resized:
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                ApplySize(ui, ev.Width, ev.Height, ev.Scale, ev.Inset);
                ui.Send(CompositorCommand.WindowHidden(false, ui.Now)); // shown, restored or resized: visible
                app.OnResize(ui);
                if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                    GpuCs.Diagnostics.ResizeTrace.Log("main", $"app resized to {ev.Width}x{ev.Height} in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F2} ms");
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
                ui.Send(CompositorCommand.Viewport(ev.Width + 2 * ev.Inset, ev.Height + 2 * ev.Inset, ev.Scale, ui.Now, ev.Inset));
                if (GpuCs.Diagnostics.ResizeTrace.Enabled) GpuCs.Diagnostics.ResizeTrace.Log("main", "exposed: forcing a present");
                return;
            case PlatformEventKind.PresentationChanged:
                app.OnEvent(ui, in ev); // not user input: no latency stamp
                return;
            case PlatformEventKind.SystemThemeChanged:
                ui.SystemTheme = ev.SystemTheme;
                app.OnEvent(ui, in ev);
                return;
            case PlatformEventKind.WindowStateChanged:
                app.OnEvent(ui, in ev); // not user input: no latency stamp
                return;
            default:
                if (ui.Blocked && BlockedByModal(ev.Kind))
                {
                    if (ev.Kind == PlatformEventKind.PointerDown) ui.Window!.ModalChild?.Raise();
                    return;
                }
                ui.BeginInput(ev.Timestamp);
                app.OnEvent(ui, in ev);
                ui.EndInput();
                return;
        }
    }

    /// <summary>Input a window with a modal child open does not get (leaving, focus and size changes still arrive).</summary>
    internal static bool BlockedByModal(PlatformEventKind kind) => kind is PlatformEventKind.PointerMove or PlatformEventKind.PointerDown
        or PlatformEventKind.PointerUp or PlatformEventKind.Wheel or PlatformEventKind.KeyDown or PlatformEventKind.KeyUp
        or PlatformEventKind.TextInput or PlatformEventKind.TextEditing or PlatformEventKind.DropBegin or PlatformEventKind.DropPosition
        or PlatformEventKind.DropFile or PlatformEventKind.DropText or PlatformEventKind.DropComplete;

    /// <summary>The window is <paramref name="pixelWidth"/> by <paramref name="pixelHeight"/>, its surface that and <paramref name="inset"/> round it.</summary>
    internal static void ApplySize(UiContext ui, int pixelWidth, int pixelHeight, float scale, int inset = 0)
    {
        ui.Scale = scale;
        ui.Width = pixelWidth / scale;
        ui.Height = pixelHeight / scale;
        ui.Send(CompositorCommand.Viewport(pixelWidth + 2 * inset, pixelHeight + 2 * inset, scale, ui.Now, inset));
    }

    private const double LoopWarmUpSeconds = 5;

    private static void PrintSummary(RenderLoop render, double processAgeAtMain, bool joined)
    {
        var s = render.Stats;
        Console.WriteLine("[gpu-cs] ---- session summary ----");
        Console.WriteLine($"  time to first present : {processAgeAtMain * 1000 + render.FirstPresentTime * 1000:F0} ms after process start ({render.FirstPresentTime * 1000:F0} ms after Main)");
        if (!double.IsNaN(render.FirstTextPresentTime))
            Console.WriteLine($"  first text present    : {processAgeAtMain * 1000 + render.FirstTextPresentTime * 1000:F0} ms after process start");
        if (render.GlyphCache is { } gc)
            Console.WriteLine($"  glyph atlas           : {gc.Size}x{gc.Size} R8 ({gc.Size * gc.Size / 1024} KiB, max {gc.MaxSize}), {gc.GlyphCount} glyphs, {gc.Resets} resets{(gc.Color is { } cp ? $"; colour page {cp.Size}x{cp.Size} BGRA ({cp.Size * cp.Size * 4 / 1024} KiB)" : "")}");
        Console.WriteLine($"  frames rendered       : {s.FramesRendered}, idle wake-ups {s.IdleWakeups}, deferred mid-batch {s.DeferredForBatch}");
        Console.WriteLine($"  frame cpu ms          : {s.CpuMs.Compute()}");
        Console.WriteLine($"  present interval ms   : {s.IntervalMs.Compute()}");
        Console.WriteLine($"  input->present ms     : {s.InputLatencyMs.Compute()} ({s.InputsWithoutPresent} inputs changed nothing on screen)");
        if (render.Feedback is { } fb)
        {
            Console.WriteLine($"  input->screen ms      : {fb.InputToScreenMs.Compute()} (wp_presentation)");
            Console.WriteLine($"  submit->screen ms     : {fb.SubmitToScreenMs.Compute()}");
            Console.WriteLine($"  animation             : {fb.ContinuingFrames} continuing frames, {fb.RepeatedRefreshes} refreshes showed no new frame; {(fb.PacedFrames == 0 ? "not paced" : $"{fb.PacedFrames} paced, {fb.LateFrames} a refresh late, lead {fb.LeadMs:F2} ms (frame {fb.WorkMs:F2} + margin {fb.MarginMs:F2})")}, refresh {fb.RefreshMs:F2} ms; {fb.Discarded} discarded");
        }
        if (render.Dwm is { } dwm)
        {
            Console.WriteLine($"  sample->refresh ms    : {dwm.SampleToRefreshMs.Compute()} (how old a frame's state is when its refresh shows it)");
            Console.WriteLine($"  submit->refresh ms    : {dwm.SubmitToRefreshMs.Compute()}");
            Console.WriteLine($"  animation             : {dwm.ContinuingFrames} continuing frames, {dwm.MissedFrames} missed by DWM; {(dwm.PacedFrames == 0 ? "not paced" : $"{dwm.PacedFrames} paced, lead {dwm.LeadMs:F2} ms (frame {dwm.WorkMs:F2} + margin {dwm.MarginMs:F2})")}, refresh {dwm.RefreshMs:F2} ms");
        }
        Console.WriteLine($"  gpu pass µs           : {(s.GpuTimingSupported ? s.GpuUs.Compute().ToString() : "unavailable (no timestamp-query feature, or GPUCS_GPU_TIMING=0)")}");
        Console.WriteLine($"  frame allocations     : {s.FrameAllocatedBytes} bytes total, {s.AllocatingFrames} allocating frames (after 30 warm-up)");
        Console.WriteLine($"    of which growth     : {s.GrowthFrames} frames, {s.GrowthBytes} bytes (new high-water marks; scene now {s.SceneQuadCapacity} quads)");
        Console.WriteLine($"    steady state        : {s.FrameAllocatedBytes - s.GrowthBytes} bytes in {s.AllocatingFrames - s.GrowthFrames} frames");
        if (s.DeviceLosses > 0)
            Console.WriteLine($"  device losses         : {s.DeviceLosses} recovered, loss->present ms {s.RecoveryMs.Compute()}; atlas re-upload {s.RecoveryAtlasBytes / 1024.0 / s.DeviceLosses:F1} KiB per loss");
        Console.WriteLine($"  GC collections        : gen0 {GC.CollectionCount(0)}, gen1 {GC.CollectionCount(1)}, gen2 {GC.CollectionCount(2)}");
        Console.WriteLine($"  working set           : {Environment.WorkingSet / (1024.0 * 1024.0):F1} MiB");
        if (!joined) Console.WriteLine("  warning: render thread did not stop within 2 s");
        if (render.Error != null) Console.WriteLine($"  error: {render.Error.Message}");
    }
}
