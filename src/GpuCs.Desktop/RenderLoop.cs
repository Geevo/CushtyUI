using System.Diagnostics;
using GpuCs.Compositing;
using GpuCs.Diagnostics;
using GpuCs.Graphics.WebGpu;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.Desktop;

/// <summary>
/// The presentation thread: owns the GPU device and surface, the compositor (presented values +
/// springs), frame pacing and instrumentation. It sleeps when nothing is animating and no commands
/// are pending, so an idle UI costs zero frames and zero GPU submissions.
/// </summary>
internal sealed class RenderLoop
{
    private readonly CommandQueue _queue;
    private readonly PresentationSnapshot _snapshot;
    private readonly AnimationClock _clock;
    private readonly NativeSurface _surface;
    private readonly DesktopOptions _options;
    private readonly Compositor _compositor;
    private readonly GlyphCache? _glyphs;
    private readonly global::GpuCs.Scene.Scene _scene = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private volatile bool _stop;
    private int _initialW, _initialH;

    public FrameStats Stats { get; } = new();

    /// <summary>GPUCS_TRACE_ALLOC=1: print a per-phase breakdown of every frame that allocates after warm-up.</summary>
    private static readonly bool TraceAllocations = Environment.GetEnvironmentVariable("GPUCS_TRACE_ALLOC") == "1";
    public Exception? Error { get; private set; }
    public string? RendererDescription { get; private set; }
    public double FirstPresentTime { get; private set; } = double.NaN;
    public double FirstTextPresentTime { get; private set; } = double.NaN;
    public GlyphCache? GlyphCache => _glyphs;
    public long RenderThreadTotalAllocatedBytes { get; private set; }
    /// <summary>Wayland: when frames reached the screen (wp_presentation), and the pacing that uses it.</summary>
    public WaylandPresentationFeedback? Feedback { get; private set; }
    /// <summary>Windows: pacing from DWM's composition timing, which also measures what it paces.</summary>
    public DwmFramePacing? Dwm { get; private set; }
    private IFramePacer? _pacer;

    private volatile bool _resetStats;
    private long _presentedSize;
    /// <summary>The size in pixels of the last frame presented (0 x 0 before the first). Read from any thread.</summary>
    public (int Width, int Height) PresentedPixelSize { get { long v = Volatile.Read(ref _presentedSize); return ((int)(v >> 32), (int)v); } }
    /// <summary>Asks the render thread to start <see cref="Stats"/> and <see cref="Feedback"/> over before its next frame (a live script's measure).</summary>
    public void RequestStatsReset() => _resetStats = true;
    private bool _continuing; // the previous frame left something animating: this one continues a run
    private readonly Func<bool> _stopping;
    private readonly Action _beforeFrameStart; // answers the app's wake request just before a paced frame starts

    /// <summary>
    /// Called on the render thread after a frame whose scroll offsets moved. At most one call is in
    /// flight until the main thread calls <see cref="AcknowledgePresentationChanged"/>.
    /// </summary>
    public Action? PresentationChanged { get; set; }

    /// <summary>Called on the render thread just before each frame is presented, with its size in pixels (the
    /// window's, inset included). On Wayland the window shows the frame at that size (<c>Sdl3Window.BeforePresent</c>).</summary>
    public Action<int, int>? BeforePresent { get; set; }

    private bool _resizing; // a new size was drained since the last frame started
    internal static bool PaceResizes = Environment.GetEnvironmentVariable("GPUCS_PACE_RESIZES") == "1"; // to measure against
    private int _presentationChangedPending;
    private int _lastScrollVersion;

    public void AcknowledgePresentationChanged() => Volatile.Write(ref _presentationChangedPending, 0);

    /// <param name="rasterizer">Used only on the render thread (FreeType state is not shared with the shaper).</param>
    public RenderLoop(CommandQueue queue, PresentationSnapshot snapshot, AnimationClock clock, NativeSurface surface, DesktopOptions options, IGlyphRasterizer? rasterizer)
    {
        _glyphs = new GlyphCache(rasterizer ?? (IGlyphRasterizer)NoGlyphs.Instance); // paths need it without fonts too
        _compositor = new Compositor(_glyphs);
        _queue = queue;
        _snapshot = snapshot;
        _clock = clock;
        _surface = surface;
        _options = options;
        _thread = new Thread(Run) { Name = "gpu-cs render", IsBackground = true };
        _stopping = () => _stop; // delegates created once
        _beforeFrameStart = () =>
        {
            if (!_snapshot.TakeWakeRequest()) return;
            _snapshot.MarkCaughtUp();
            NotifyPresentation();
        };
    }

    /// <summary>Starts the thread and waits until the GPU device and surface are created.</summary>
    public void Start(int pixelWidth, int pixelHeight)
    {
        _initialW = pixelWidth;
        _initialH = pixelHeight;
        _thread.Start();
        _ready.Wait();
        if (Error != null) throw new InvalidOperationException("Renderer initialisation failed: " + Error.Message, Error);
    }

    public bool Stop(TimeSpan timeout)
    {
        _stop = true;
        _queue.Wake();
        return _thread.Join(timeout);
    }

    private void Run()
    {
        WebGpuRenderer renderer;
        try
        {
            renderer = CreateRenderer(_initialW, _initialH);
            RendererDescription = $"{renderer.AdapterName} via Dawn/{renderer.BackendName}, {renderer.SurfaceFormatName}, present={renderer.PresentModeName}";
        }
        catch (Exception e)
        {
            Error = e;
            _ready.Set();
            return;
        }
        _ready.Set();
        Feedback = WaylandPresentationFeedback.TryCreate(_surface);
        Dwm = OperatingSystem.IsWindows() ? DwmFramePacing.TryCreate(_surface) : null;
        _pacer = (IFramePacer?)Feedback ?? Dwm;
        _snapshot.PaceAtFrameStart = Feedback != null && !WaylandPresentationFeedback.PacingDisabled || Dwm != null && !DwmFramePacing.PacingDisabled;
        if (_options.LiveStats && Feedback != null)
            Console.WriteLine($"[gpu-cs] presentation feedback: wp_presentation{(WaylandPresentationFeedback.PacingDisabled ? ", pacing off (GPUCS_PACING=fifo)" : ", frames paced to it")}");

        try
        {
            Loop(renderer);
            Feedback?.Drain(200);
            Feedback?.Dispose();
            Dwm?.Dispose();
        }
        catch (Exception e)
        {
            Error = e;
            Console.Error.WriteLine("[gpu-cs] render thread crashed: " + e);
        }
        finally
        {
            RenderThreadTotalAllocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            renderer.Dispose();
        }
    }

    private WebGpuRenderer CreateRenderer(int pixelWidth, int pixelHeight)
    {
        var renderer = new WebGpuRenderer(_surface, pixelWidth, pixelHeight, _options.Pacing);
        renderer.GpuTimes = Stats.GpuUs;
        Stats.GpuTimingSupported = renderer.GpuTimingSupported;
        return renderer;
    }

    /// <summary>
    /// GPUCS_TEST_DEVICE_LOSS=&lt;seconds&gt;: force a device loss (the same path a
    /// driver reset takes) after the first present that is at least this long after the previous one.
    /// </summary>
    private static readonly double TestDeviceLossInterval =
        double.TryParse(Environment.GetEnvironmentVariable("GPUCS_TEST_DEVICE_LOSS"), System.Globalization.CultureInfo.InvariantCulture, out double s) && s > 0 ? s : 0;
    private long _lastForcedLoss;
    private long _recoveryStart;

    /// <summary>
    /// Replaces a lost device. Everything the GPU held is derived from CPU state (the compositor's
    /// presented values, the scene and the glyph cache's pixels), so a new device on the same surface
    /// plus one redraw restores the window exactly. Retries with backoff while no device can be had
    /// (a driver mid-reset); gives up after about 13 s.
    /// </summary>
    private void Recover(WebGpuRenderer renderer)
    {
        long t0 = Stopwatch.GetTimestamp();
        Console.Error.WriteLine($"[gpu-cs] GPU device lost ({renderer.DeviceLossReason?.Split('\n')[0]}); recreating it");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                renderer.RecreateDevice();
                renderer.Resize(_compositor.ViewportPixelWidth, _compositor.ViewportPixelHeight);
                long uploaded = renderer.AtlasUploadBytes;
                renderer.Prepare(_scene.Capacity, _glyphs, _compositor.Images);
                Stats.RecoveryAtlasBytes += renderer.AtlasUploadBytes - uploaded;
                Stats.GpuTimingSupported = renderer.GpuTimingSupported;
                Stats.DeviceLosses++;
                _recoveryStart = t0;
                _compositor.Invalidate();
                return;
            }
            catch (Exception e) when (attempt < 7 && !_stop)
            {
                int delay = 100 << attempt; // 0.1 s … 6.4 s, about 12.7 s in all
                Console.Error.WriteLine($"[gpu-cs] device recreation failed ({e.Message}); retrying in {delay} ms");
                Thread.Sleep(delay);
            }
        }
    }

    private void Loop(WebGpuRenderer renderer)
    {
        long lastPresent = 0;
        long pendingInput = 0;
        long reportStart = Stopwatch.GetTimestamp();
        long reportFrames = 0;
        int gen0AtReport = GC.CollectionCount(0);
        const int WarmupFrames = 30;
        long framesEver = 0; // the warm-up is once a run, not again after a reset
        double tickMs = 1000.0 / Stopwatch.Frequency;

        while (!_stop)
        {
            if (_resetStats)
            {
                _resetStats = false;
                Stats.Reset();
                _pacer?.Reset();
                lastPresent = 0;
            }
            // 1. Apply pending commands (cheap; no app code runs here).
            pendingInput = Drain(renderer, pendingInput);

            // Not on a commit point (a batch bigger than the ring is streaming in, or more was committed
            // since the drain): don't present half a batch. The commit's signal wakes us immediately.
            if (!_queue.AtCommitPoint)
            {
                Stats.DeferredForBatch++;
                _queue.WaitForWork();
                continue;
            }

            // 2. Idle: block until the application commits something or a timed redraw (caret blink) is
            //    due. No polling: with no blinking caret the wait has no timeout at all.
            _compositor.CheckTimers(_clock.Now);
            if (!_compositor.IsAnimating && !_compositor.IsLooping && !_compositor.NeedsRedraw)
            {
                lastPresent = 0;
                _continuing = false;
                _pacer?.Poll();
                // Input whose commands changed nothing on screen (a wheel at the end of a list, a hover
                // that stayed put) has no present to measure. Without this, its timestamp was charged to
                // whatever frame came next, seconds later.
                if (pendingInput != 0) { Stats.InputsWithoutPresent++; pendingInput = 0; }
                if (reportFrames > 0) Report(ref reportStart, ref reportFrames, ref gen0AtReport, idle: true);
                // Nothing to present: answer a pending wake request now rather than after a present.
                if (_snapshot.TakeWakeRequest())
                {
                    _snapshot.MarkCaughtUp();
                    NotifyPresentation();
                }
                double now0 = _clock.Now, deadline = _compositor.NextDeadline(now0);
                if (double.IsPositiveInfinity(deadline)) _queue.WaitForWork();
                else _queue.WaitForWork((int)Math.Clamp(Math.Ceiling((deadline - now0) * 1000), 1, int.MaxValue));
                Stats.IdleWakeups++;
                continue;
            }

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            int growthsBefore = GrowthCount(renderer);

            // 3. Acquire a drawable. Under FIFO this blocks until the display can take a frame,
            //    which is what paces us to the refresh rate.
            // 3a. With the compositor's presentation times, a frame starts just before the refresh that will show
            //     it, with nothing queued ahead, instead of as soon as the swapchain has an image: under FIFO
            //     that ran two frames ahead of the display while anything animated or a drag streamed in.
            // 3b. A new size starts at once: the compositor is waiting on a frame of it, and planning it for the
            //     refresh after the frame in flight held the window's edge a refresh or more behind the pointer.
            //     Wayland only: Windows paces a resize itself (WaitForPresent, ModalSizing).
            if (_resizing && !PaceResizes && _pacer is WaylandPresentationFeedback wayland) { wayland.StartNow(); _beforeFrameStart(); }
            else _pacer?.Pace(_stopping, _beforeFrameStart);
            _resizing = false;

            bool wasAnimating = _compositor.IsAnimating;
            long tAcquire = Stopwatch.GetTimestamp();
            FrameStatus status = renderer.BeginFrame();
            _pacer?.Acquired(Stopwatch.GetTimestamp());
            if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                GpuCs.Diagnostics.ResizeTrace.Log("render", $"acquire {status} in {Stopwatch.GetElapsedTime(tAcquire).TotalMilliseconds:F2} ms (viewport {_compositor.ViewportPixelWidth}x{_compositor.ViewportPixelHeight})");
            if (status == FrameStatus.DeviceLost)
            {
                Recover(renderer);
                continue;
            }
            if (status != FrameStatus.Presented)
            {
                if (_compositor.ViewportPixelWidth == 0 || _compositor.ViewportPixelHeight == 0)
                    _queue.WaitForWork(); // minimised: wait for a resize
                continue;
            }

            // 4. Commands that arrived while we waited for vsync still make this frame.
            //    Committed batches only: this frame is already acquired and must not show half a batch.
            long aBegin = GC.GetAllocatedBytesForCurrentThread();
            long beforeLateDrain = pendingInput;
            pendingInput = Drain(renderer, pendingInput, committedOnly: true);
            long aDrain = GC.GetAllocatedBytesForCurrentThread();

            // 5. Sample everything at one instant, after the wait, so motion is as fresh as possible.
            long frameStart = Stopwatch.GetTimestamp();
            double now = _clock.FromStopwatchTimestamp(frameStart);
            _compositor.Tick(now);
            long aTick = GC.GetAllocatedBytesForCurrentThread();
            _compositor.BuildScene(_scene, now);
            long aBuild = GC.GetAllocatedBytesForCurrentThread();
            _pacer?.BeforePresent(pendingInput, _continuing);
            BeforePresent?.Invoke(renderer.PixelWidth, renderer.PixelHeight); // the surface's, which a late resize doesn't move
            renderer.EndFrame(_scene, _compositor.ClearColor, _compositor.Scale, _glyphs, _compositor.Images);
            Volatile.Write(ref _presentedSize, ((long)_compositor.ViewportPixelWidth << 32) | (uint)_compositor.ViewportPixelHeight);
            _pacer?.AfterPresent(Stopwatch.GetTimestamp());
            _continuing = _compositor.IsAnimating || _compositor.IsLooping;
            long aEnd = GC.GetAllocatedBytesForCurrentThread();
            _compositor.WriteSnapshot(_snapshot, now);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled) GpuCs.Diagnostics.ResizeTrace.Log("render", "presented");
            long aSnap = GC.GetAllocatedBytesForCurrentThread();
            long frameEnd = Stopwatch.GetTimestamp();
            bool wake = !_snapshot.PaceAtFrameStart && _snapshot.TakeWakeRequest();
            if (_compositor.ScrollVersion != _lastScrollVersion || wake)
            {
                _lastScrollVersion = _compositor.ScrollVersion;
                NotifyPresentation();
            }

            // 6. Instrumentation (allocation-free).
            long allocated = aSnap - allocBefore;
            bool grew = GrowthCount(renderer) != growthsBefore;
            Stats.FramesRendered++;
            Stats.SceneQuadCapacity = _scene.Capacity;
            if (++framesEver > WarmupFrames)
            {
                Stats.FrameAllocatedBytes += allocated;
                if (allocated > 0) Stats.AllocatingFrames++;
                if (allocated > 0 && grew)
                {
                    Stats.GrowthFrames++;
                    Stats.GrowthBytes += allocated;
                }
                if (allocated > 0 && TraceAllocations)
                    Console.WriteLine($"[alloc] frame {Stats.FramesRendered}: {allocated} B{(grew ? " (capacity growth)" : "")} | begin {aBegin - allocBefore} drain {aDrain - aBegin} " +
                        $"tick {aTick - aDrain} build {aBuild - aTick} end {aEnd - aBuild} snapshot {aSnap - aEnd} | quads {_scene.QuadCount}/{_scene.Capacity} " +
                        $"viewport {_compositor.ViewportPixelWidth}x{_compositor.ViewportPixelHeight}");
            }
            Stats.CpuMs.Add((frameEnd - frameStart) * tickMs);
            if (lastPresent != 0) Stats.IntervalMs.Add((frameEnd - lastPresent) * tickMs);
            lastPresent = frameEnd;
            if (pendingInput != 0)
            {
                // GPUCS_LAT_TRACE=1: why an input took longer than half a refresh to present (allocates; diagnostics only).
                if (LatencyTrace && (frameEnd - pendingInput) * tickMs > 9)
                    Console.WriteLine($"[latency] {(frameEnd - pendingInput) * tickMs:F2} ms: acquire began {(tAcquire - pendingInput) * tickMs:F2} ms after the input and waited {(frameStart - tAcquire) * tickMs:F2} ms; " +
                        $"input {(beforeLateDrain != pendingInput ? "drained after the acquire" : "drained before it")}; previous present {(_previousPresent - pendingInput) * tickMs:F2} ms; " +
                        $"animating {wasAnimating}: {_compositor.DescribeActive(_clock.Now)}");
                Stats.InputLatencyMs.Add((frameEnd - pendingInput) * tickMs);
                pendingInput = 0;
            }
            _previousPresent = frameEnd;
            if (double.IsNaN(FirstPresentTime)) FirstPresentTime = _clock.FromStopwatchTimestamp(frameEnd);
            if (double.IsNaN(FirstTextPresentTime) && _compositor.LastGlyphCount > 0) FirstTextPresentTime = _clock.FromStopwatchTimestamp(frameEnd);
            if (_recoveryStart != 0)
            {
                double ms = Stopwatch.GetElapsedTime(_recoveryStart).TotalMilliseconds;
                Stats.RecoveryMs.Add(ms);
                _recoveryStart = 0;
                if (_options.LiveStats) Console.WriteLine($"[gpu-cs] renderer recreated; first present {ms:F1} ms after the loss was seen");
            }
            if (TestDeviceLossInterval > 0)
            {
                if (_lastForcedLoss == 0) _lastForcedLoss = frameEnd;
                else if ((frameEnd - _lastForcedLoss) * tickMs >= TestDeviceLossInterval * 1000)
                {
                    _lastForcedLoss = frameEnd;
                    renderer.ForceDeviceLoss();
                }
            }
            if (renderer.DeviceError is { } err)
            {
                Console.Error.WriteLine("[gpu-cs] GPU error: " + err);
                throw new InvalidOperationException(err);
            }

            reportFrames++;
            if (Stopwatch.GetElapsedTime(reportStart).TotalSeconds >= 1)
                Report(ref reportStart, ref reportFrames, ref gen0AtReport, idle: false);
        }
    }

    // Sum of growth counters of everything the frame body can grow (cheap; no allocation).
    private int GrowthCount(WebGpuRenderer renderer) =>
        _scene.Growths + renderer.QuadBufferGrowths + _compositor.CapacityGrowths + _snapshot.Growths + (_glyphs?.Size ?? 0) + (_glyphs?.Color?.Size ?? 0) + (_glyphs?.Growths ?? 0) + _compositor.Images.Growths;

    private void NotifyPresentation()
    {
        if (PresentationChanged is { } notify && Interlocked.Exchange(ref _presentationChangedPending, 1) == 0) notify();
    }

    private long Drain(WebGpuRenderer renderer, long pendingInput, bool committedOnly = false)
    {
        // Bounded: up to the commit point (or tail, under back-pressure) seen now, never chasing new commits.
        long limit = _queue.DrainLimit(committedOnly);
        while (_queue.TryDequeue(limit, out CompositorCommand cmd))
        {
            _compositor.Apply(cmd);
            _commandsSinceReport++;
            if (cmd.Kind == CommandKind.SetViewport)
            {
                if (renderer.PixelWidth != (int)cmd.Value.X || renderer.PixelHeight != (int)cmd.Value.Y) _resizing = true;
                renderer.Resize((int)cmd.Value.X, (int)cmd.Value.Y);
                renderer.Origin = cmd.Value.W;
                renderer.Transparent = cmd.Value.W > 0;
                if (GpuCs.Diagnostics.ResizeTrace.Enabled) GpuCs.Diagnostics.ResizeTrace.Log("render", $"viewport {(int)cmd.Value.X}x{(int)cmd.Value.Y} applied");
            }
            // Keep the earliest unpresented input so latency covers the oldest waiting event.
            if (cmd.InputTimestamp != 0 && (pendingInput == 0 || cmd.InputTimestamp < pendingInput))
                pendingInput = cmd.InputTimestamp;
        }
        return pendingInput;
    }

    private long _commandsSinceReport;
    private static readonly bool LatencyTrace = Environment.GetEnvironmentVariable("GPUCS_LAT_TRACE") == "1";
    private long _previousPresent;

    // Reporting allocates (string formatting); it runs outside the measured frame body.
    private static readonly bool DebugActive = Environment.GetEnvironmentVariable("GPUCS_DEBUG_ACTIVE") == "1";
    private readonly System.Text.StringBuilder _line = new(512);
    private byte[] _lineBytes = new byte[2048];
    private Stream? _stdout;

    // The live-stats line is built in a reused buffer and written straight to stdout: it runs on the
    // render thread, outside the per-frame allocation window, and used to allocate about 1 KB a line.
    private void Report(ref long start, ref long frames, ref int gen0, bool idle)
    {
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        // Going idle after a short burst (a slider drag goes idle between moves, 180 times a second)
        // folds into the next line instead of printing one line per burst.
        if (idle && seconds < 1) return;
        if (_options.LiveStats)
        {
            int gcs = GC.CollectionCount(0) - gen0;
            var sb = _line.Clear();
            sb.Append("[frames] ").AppendNumber(frames, null, 4).Append(" in ").AppendNumber(seconds, "F2", 5)
              .Append("s (").AppendNumber(frames / seconds, "F1", 6).Append(" fps) | cpu ");
            Stats.CpuMs.Compute().AppendTo(sb);
            sb.Append(" | interval ");
            Stats.IntervalMs.Compute().AppendTo(sb);
            sb.Append(" | gpu µs ");
            if (Stats.GpuTimingSupported) Stats.GpuUs.Compute().AppendTo(sb);
            else sb.Append("unavailable");
            sb.Append(" | alloc-frames ").AppendNumber(Stats.AllocatingFrames).Append(" | gen0 +").AppendNumber(gcs)
              .Append(" | cmds ").AppendNumber(_commandsSinceReport).Append(" | springs ").AppendNumber(_compositor.ActiveTrackCount)
              .Append(" | glyphs ").AppendNumber(_compositor.LastGlyphCount).Append(" culled ").AppendNumber(_compositor.LastCulledCount);
            if (idle) sb.Append(" | -> idle");
            sb.Append('\n');
            WriteLine(sb);
            if (DebugActive) Console.WriteLine("  active: " + _compositor.DescribeActive(_clock.Now));
        }
        start = Stopwatch.GetTimestamp();
        frames = 0;
        _commandsSinceReport = 0;
        gen0 = GC.CollectionCount(0);
    }

    private void WriteLine(System.Text.StringBuilder sb)
    {
        _stdout ??= Console.OpenStandardOutput();
        int max = System.Text.Encoding.UTF8.GetMaxByteCount(sb.Length);
        if (_lineBytes.Length < max) _lineBytes = new byte[max];
        int n = 0;
        foreach (ReadOnlyMemory<char> chunk in sb.GetChunks())
            n += System.Text.Encoding.UTF8.GetBytes(chunk.Span, _lineBytes.AsSpan(n));
        _stdout.Write(_lineBytes, 0, n);
    }
}
