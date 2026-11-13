using System.Diagnostics;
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
    /// <summary>Must be called from the process main thread.</summary>
    public static int Run(DesktopApp app, DesktopOptions? options = null)
    {
        options ??= new DesktopOptions();
        if (HeadlessScript.Requested(out string script)) return HeadlessScript.Run(app, options, script);
        var clock = new SystemAnimationClock();
        double processAge = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;

        using var window = new Sdl3Window(options.Title, options.Width, options.Height);
        using var queue = new CommandQueue();
        var snapshot = new PresentationSnapshot();
        var ui = new UiContext(queue, snapshot, clock);
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        using HarfBuzzShaper? shaper = fonts?.CreateShaper();
        using FreeTypeRasterizer? rasterizer = fonts?.CreateRasterizer();
        ui.Shaper = shaper;
        ui.TextInput = window;
        if (fonts == null) Console.Error.WriteLine("[gpu-cs] warning: no font found (set GPUCS_FONT); text will not render.");

        (int pw, int ph) = window.PixelSize;
        float scale = window.Scale;
        NativeSurface surface = window.GetNativeSurface();
        var render = new RenderLoop(queue, snapshot, clock, surface, options, rasterizer);
        render.PresentationChanged = window.Wake; // one delegate, created once
        GpuCs.Imaging.ImageSource.InstallDefaultDecoder(SdlImage.TryCreate());
        GpuCs.Imaging.ImageSource.Loaded = window.WakePlain; // a finished decode wakes the loop to lay it out
        render.Start(pw, ph);

        int v = Sdl3Window.SdlVersion;
        Console.WriteLine($"[gpu-cs] SDL {v / 1000000}.{v / 1000 % 1000}.{v % 1000} ({window.VideoDriver}, {surface.Kind}) | {render.RendererDescription}");
        Console.WriteLine($"[gpu-cs] images: {GpuCs.Imaging.ImageSource.Decoder.Name}");
        Console.WriteLine($"[gpu-cs] display {window.RefreshRate:F2} Hz, scale {scale:F2}, drawable {pw}x{ph} px");

        ApplySize(ui, pw, ph, scale);
        ui.SetBackground(new ColorF(0.07f, 0.07f, 0.09f));
        app.OnStart(ui);
        ui.Commit();
        // Accessibility connects in the background; requests are answered on this thread between batches.
        using AtSpiBridge? a11y = app.SemanticTree is { } tree ? AtSpiBridge.Start(tree, app.SemanticActions, options.Title, window.WakePlain) : null;
        window.Show();

        // Whole-loop allocation check: frame and update counters miss whatever runs between them.
        double loopBaselineAt = ui.Now + LoopWarmUpSeconds;
        long mainBase = -1, processBase = 0;
        while (!ui.QuitRequested)
        {
            if (mainBase < 0 && ui.Now >= loopBaselineAt)
            {
                mainBase = GC.GetAllocatedBytesForCurrentThread();
                processBase = GC.GetTotalAllocatedBytes(precise: true);
            }
            double timer = app.NextTimer(ui);
            int timeoutMs = ui.HasPostedEvents ? 0
                : double.IsPositiveInfinity(timer) ? -1 : (int)Math.Clamp(Math.Ceiling((timer - ui.Now) * 1000), 0, int.MaxValue);
            bool got = window.WaitEvent(out PlatformEvent ev, timeoutMs);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got && ev.Kind == PlatformEventKind.Resized) GpuCs.Diagnostics.ResizeTrace.Log("main", "woke with a resize");
            // Handle the whole batch of pending events before publishing once.
            while (got)
            {
                if (ev.Kind == PlatformEventKind.PresentationChanged) render.AcknowledgePresentationChanged();
                else if (a11y != null && ev.Kind is PlatformEventKind.Activated or PlatformEventKind.Deactivated)
                {
                    a11y.WindowActive = ev.Kind == PlatformEventKind.Activated;
                    a11y.WindowOrigin = window.Position;
                }
                Handle(app, ui, in ev);
                if (ui.QuitRequested) break;
                got = window.PollEvent(out ev);
            }
            while (!ui.QuitRequested && ui.TryTakePostedEvent(out PlatformEvent posted)) Handle(app, ui, in posted);
            a11y?.Pump();
            if (!ui.QuitRequested) app.OnEventsHandled(ui);
            if (ui.Now >= app.NextTimer(ui)) app.OnTimer(ui);
            ui.Commit();
            a11y?.AfterCommit();
            if (GpuCs.Diagnostics.ResizeTrace.Enabled && got) GpuCs.Diagnostics.ResizeTrace.Log("main", "committed");
            if (render.Error != null) break;
        }

        long mainLoop = mainBase < 0 ? -1 : GC.GetAllocatedBytesForCurrentThread() - mainBase;
        long processAll = mainBase < 0 ? -1 : GC.GetTotalAllocatedBytes(precise: true) - processBase;
        bool joined = render.Stop(TimeSpan.FromSeconds(2));
        PrintSummary(render, processAge, joined);
        if (mainBase >= 0)
            Console.WriteLine($"  after {LoopWarmUpSeconds:F0} s warm-up   : main thread allocated {mainLoop} bytes, whole process {processAll} bytes");
        if (fonts != null) Console.WriteLine($"  fonts                 : {string.Join(", ", fonts.Paths.Select(Path.GetFileName))}");
        return render.Error == null ? 0 : 1;
    }

    internal static void Handle(DesktopApp app, UiContext ui, in PlatformEvent ev)
    {
        switch (ev.Kind)
        {
            case PlatformEventKind.None:
            case PlatformEventKind.Wake:
            case PlatformEventKind.Activated:
            case PlatformEventKind.Deactivated:
                return;
            case PlatformEventKind.Quit:
            case PlatformEventKind.CloseRequested:
                ui.Quit();
                return;
            case PlatformEventKind.Resized:
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                ApplySize(ui, ev.Width, ev.Height, ev.Scale);
                app.OnResize(ui);
                if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                    GpuCs.Diagnostics.ResizeTrace.Log("main", $"app resized to {ev.Width}x{ev.Height} in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F2} ms");
                return;
            }
            case PlatformEventKind.Exposed:
                // Re-sending the unchanged viewport marks the compositor dirty, so the render thread
                // presents once; the renderer skips reconfiguring for an unchanged size.
                ui.Send(CompositorCommand.Viewport(ev.Width, ev.Height, ev.Scale, ui.Now));
                if (GpuCs.Diagnostics.ResizeTrace.Enabled) GpuCs.Diagnostics.ResizeTrace.Log("main", "exposed: forcing a present");
                return;
            case PlatformEventKind.PresentationChanged:
                app.OnEvent(ui, in ev); // not user input: no latency stamp
                return;
            default:
                ui.BeginInput(ev.Timestamp);
                app.OnEvent(ui, in ev);
                ui.EndInput();
                return;
        }
    }

    internal static void ApplySize(UiContext ui, int pixelWidth, int pixelHeight, float scale)
    {
        ui.Scale = scale;
        ui.Width = pixelWidth / scale;
        ui.Height = pixelHeight / scale;
        ui.Send(CompositorCommand.Viewport(pixelWidth, pixelHeight, scale, ui.Now));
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
