using System.Diagnostics;
using System.Text;
using GpuCs.Compositing;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.Rendering;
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
    private volatile bool _software;

    /// <summary>
    /// Whether the window is drawn on a CPU adapter (WARP, lavapipe, llvmpipe): where it started with no GPU, or
    /// went after repeated device losses. Its app's thread reads it, and turns motion off there.
    /// </summary>
    public bool IsSoftware => _software;
    private int _initialWidth;
    private int _initialHeight;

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
    private Action? _waitForComposition;
    private Action? _beforeResizePresent;
    // A frame of a new size waits, presented only once the window has been moved to that size (HoldForMove): none,
    // asked, the frame waiting, moved.
    private const int MoveNone = 0, MoveAsked = 1, MoveWaiting = 2, MoveDone = 3;
    private int _move;

    private volatile bool _resetStats;
    private long _presentedSize;
    /// <summary>
    /// The size in pixels of the last frame presented (0 x 0 before the first). Read from any thread.
    /// </summary>
    public (int Width, int Height) PresentedPixelSize
    {
        get
        {
            long packed = Volatile.Read(ref _presentedSize);
            return ((int)(packed >> 32), (int)packed);
        }
    }
    /// <summary>
    /// From the thread the window belongs to, in a step of Windows' size loop: the next frame of a new size waits,
    /// once drawn and just after a composition, until <see cref="FrameWaitingForMove"/> has been answered with
    /// <see cref="Moved"/>. DWM shows a move asked for after a present a composition after the present, so the frame
    /// was shown for a refresh in the window of the size before: dragging the top or left edge, the whole page jumped
    /// by the step and back.
    /// </summary>
    public void HoldForMove() => Volatile.Write(ref _move, MoveAsked);

    /// <summary>A frame held by <see cref="HoldForMove"/> is drawn and waits for the window to be moved.</summary>
    public bool FrameWaitingForMove => Volatile.Read(ref _move) == MoveWaiting;

    /// <summary>The window has been moved: the frame waiting is presented.</summary>
    public void Moved() => Interlocked.CompareExchange(ref _move, MoveDone, MoveWaiting);

    /// <summary>The step is over: a hold no frame took is dropped.</summary>
    public void EndHold() => Interlocked.CompareExchange(ref _move, MoveNone, MoveAsked);

    // Just before a frame of a new size is presented: just after a composition, so the present and the window's move
    // have the time to the next between them, and, when held, after the window has been moved (HoldForMove).
    private void BeforeResizePresent()
    {
        _waitForComposition?.Invoke();
        if (Interlocked.CompareExchange(ref _move, MoveWaiting, MoveAsked) != MoveAsked)
        {
            return;
        }

        long until = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 50); // 20 ms: never hold a frame longer
        var spin = new SpinWait();
        while (Volatile.Read(ref _move) != MoveDone && Stopwatch.GetTimestamp() < until)
        {
            spin.SpinOnce(sleep1Threshold: -1);
        }

        Volatile.Write(ref _move, MoveNone);
    }

    /// <summary>
    /// Asks the render thread to start <see cref="Stats"/> and <see cref="Feedback"/> over before its next frame (a
    /// live script's measure).
    /// </summary>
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
    /// window's, inset included). On Wayland the commit that carries the frame says where the window is in it and
    /// shows it at the size it was drawn (<c>Sdl3Window.BeforePresent</c>).</summary>
    public Action<int, int>? BeforePresent { get; set; }

    /// <summary>
    /// Whether a frame of this size follows one of another: not the first frame, which has no window on screen to
    /// keep in step with.
    /// </summary>
    internal static bool IsResize(long presentedSize, int width, int height)
        => presentedSize != 0 && presentedSize != (((long)width << 32) | (uint)height);

    /// <summary>
    /// Called on the render thread once each frame has been presented (<c>Sdl3Window.AfterPresent</c>).
    /// </summary>
    public Action? AfterPresent { get; set; }

    /// <summary>
    /// Set before <see cref="Begin"/> for a window that may not be drawn to until it's shown
    /// (<c>Sdl3Window.DrawsOnlyOnceShown</c>): the device is made meanwhile, and no frame is.
    /// </summary>
    public bool WaitsUntilShown
    {
        get => Volatile.Read(ref _waitsUntilShown);
        init => _waitsUntilShown = value;
    }

    private bool _waitsUntilShown;

    /// <summary>
    /// The window is on screen and its page has been committed at the size the compositor gave it (app thread, after
    /// each batch): nothing after the first.
    /// </summary>
    public void Shown()
    {
        if (WaitsUntilShown)
        {
            Volatile.Write(ref _waitsUntilShown, false);
            _queue.Wake();
        }
    }

    private int _presentationChangedPending;
    private int _lastScrollVersion;

    public void AcknowledgePresentationChanged() => Volatile.Write(ref _presentationChangedPending, 0);

    /// <param name="rasterizer">Used only on the render thread (FreeType state is not shared with the shaper).</param>
    public RenderLoop(
        CommandQueue queue,
        PresentationSnapshot snapshot,
        AnimationClock clock,
        NativeSurface surface,
        DesktopOptions options,
        IGlyphRasterizer? rasterizer)
    {
        _glyphs = new GlyphCache(rasterizer ?? NoGlyphs.Instance); // paths need it without fonts too
        _compositor = new Compositor(_glyphs);
        _queue = queue;
        _snapshot = snapshot;
        _clock = clock;
        _surface = surface;
        _options = options;
        _thread = new Thread(RunUntilStopped) { Name = "gpu-cs render", IsBackground = true };
        _stopping = () => _stop; // delegates created once
        _beforeFrameStart = () =>
        {
            if (!_snapshot.TakeWakeRequest())
            {
                return;
            }

            _snapshot.MarkCaughtUp();
            NotifyPresentation();
        };
    }

    private static readonly List<RenderLoop> Running = StopAllAsTheProcessExits();

    // Environment.Exit ends the process with windows open and drawing, and the driver's own exit handlers then free
    // what a thread inside the driver is using: NVIDIA's crashes. .NET says it's exiting before they run.
    private static List<RenderLoop> StopAllAsTheProcessExits()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll(TimeSpan.FromSeconds(2));
        return [];
    }

    private static void StopAll(TimeSpan timeout)
    {
        RenderLoop[] loops;
        lock (Running)
        {
            loops = [.. Running];
            foreach (RenderLoop loop in loops)
            {
                // One stopped already was woken then, and its queue may be gone with its window.
                if (!loop._stop)
                {
                    loop._stop = true;
                    loop._queue.Wake();
                }
            }
        }

        long start = Stopwatch.GetTimestamp();
        foreach (RenderLoop loop in loops)
        {
            TimeSpan left = timeout - Stopwatch.GetElapsedTime(start);
            if (loop._thread != Thread.CurrentThread && left > TimeSpan.Zero)
            {
                loop._thread.Join(left);
            }
        }
    }

    /// <summary>
    /// Starts the thread, which makes the GPU device and surface; <see cref="WaitUntilReady"/> waits for them, so the
    /// app's thread can do its own first work meanwhile.
    /// </summary>
    public void Begin(int pixelWidth, int pixelHeight)
    {
        _initialWidth = pixelWidth;
        _initialHeight = pixelHeight;
        lock (Running)
        {
            Running.Add(this);
            _thread.Start();
        }
    }

    /// <summary>Waits until the GPU device and surface are created; throws if they couldn't be.</summary>
    public void WaitUntilReady()
    {
        _ready.Wait();
        if (Error != null)
        {
            throw new InvalidOperationException("Renderer initialisation failed: " + Error.Message, Error);
        }
    }

    public bool Stop(TimeSpan timeout)
    {
        _stop = true;
        _queue.Wake();
        return _thread.Join(timeout);
    }

    private void RunUntilStopped()
    {
        try
        {
            Run();
        }
        finally
        {
            lock (Running)
            {
                Running.Remove(this);
            }
        }
    }

    private void Run()
    {
        IRenderer renderer;
        Dwm = OperatingSystem.IsWindows() ? DwmFramePacing.TryCreate(_surface) : null;
        bool dwmPaces = Dwm != null && !DwmFramePacing.PacingDisabled;
        try
        {
            renderer = CreateRenderer(_initialWidth, _initialHeight, dwmPaces);
            _software = renderer.IsSoftware;
            LaunchTimeline.Mark("gpu device");
            RendererDescription = $"{renderer.AdapterName} via {renderer.ProviderName}/{renderer.BackendName}, "
                + $"{renderer.SurfaceFormatName}, present={renderer.PresentModeName}";
        }
        catch (Exception error)
        {
            Error = error;
            Dwm?.Dispose();
            _ready.Set();
            return;
        }

        _ready.Set();
        Feedback = WaylandPresentationFeedback.TryCreate(_surface);
        _pacer = (IFramePacer?)Feedback ?? Dwm;
        _waitForComposition = Dwm == null ? null : Dwm.WaitForComposition;
        _beforeResizePresent = Dwm == null ? null : BeforeResizePresent;
        bool waylandPaces = Feedback != null && !WaylandPresentationFeedback.PacingDisabled;
        _snapshot.PaceAtFrameStart = waylandPaces || dwmPaces;
        if (_options.LiveStats && Feedback != null)
        {
            string pacing = WaylandPresentationFeedback.PacingDisabled
                ? ", pacing off (GPUCS_PACING=fifo)"
                : ", frames paced to it";
            TraceWriter.Standard.WriteLine($"[gpu-cs] presentation feedback: wp_presentation{pacing}");
        }

        try
        {
            Loop(renderer);
            Feedback?.Drain(200);
            Feedback?.Dispose();
            Dwm?.Dispose();
        }
        catch (Exception error)
        {
            Error = error;
            Console.Error.WriteLine("[gpu-cs] render thread crashed: " + error);
        }
        finally
        {
            RenderThreadTotalAllocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            renderer.Dispose();
        }
    }

    // Where DWM's timing paces the frames, they are presented without waiting for a vertical blank (Mailbox: a sync
    // interval of 0, the newest frame taking a queued one's place), as the pacer already starts each one for its
    // refresh. Under FIFO a present first waits for a blank and DWM composes it at the next one, and the GPU waits
    // for a buffer DWM still holds: scrolling at 240 Hz reached the screen 14 ms after its present, against 7 ms.
    private IRenderer CreateRenderer(int pixelWidth, int pixelHeight, bool dwmPaces)
    {
        PresentPacing pacing = dwmPaces && _options.Pacing == PresentPacing.Fifo
            ? PresentPacing.Mailbox
            : _options.Pacing;
        IRenderer renderer = RendererFactory.CreateWindowed(
            _options.Renderer, _surface, pixelWidth, pixelHeight, pacing);
        renderer.GpuTimes = Stats.GpuUs;
        Stats.GpuTimingSupported = renderer.GpuTimingSupported;
        return renderer;
    }

    /// <summary>
    /// GPUCS_TEST_DEVICE_LOSS=&lt;seconds&gt;: force a device loss (the same path a
    /// driver reset takes) after the first present that is at least this long after the previous one.
    /// </summary>
    private static readonly double TestDeviceLossInterval = TestDeviceLossFromEnvironment();

    private static double TestDeviceLossFromEnvironment()
    {
        string? named = Environment.GetEnvironmentVariable("GPUCS_TEST_DEVICE_LOSS");
        bool parsed = double.TryParse(named, System.Globalization.CultureInfo.InvariantCulture, out double seconds);
        return parsed && seconds > 0 ? seconds : 0;
    }

    private readonly DeviceLossBudget _lossBudget = new();
    private long _lastForcedLoss;
    private long _recoveryStart;

    /// <summary>
    /// Replaces a lost device. Everything the GPU held is derived from CPU state (the compositor's
    /// presented values, the scene and the glyph cache's pixels), so a new device on the same surface
    /// plus one redraw restores the window exactly. Retries with backoff while no device can be had
    /// (a driver mid-reset) or only a CPU one (a GPU not awake yet after a resume), taking a CPU adapter
    /// only on the last try; gives up after about 13 s. The third loss in a short time
    /// (<see cref="DeviceLossBudget"/>) goes to software on purpose, and the window stays there.
    /// </summary>
    private void Recover(IRenderer renderer)
    {
        long lossSeen = Stopwatch.GetTimestamp();
        string? reason = renderer.DeviceLossReason?.Split('\n')[0];
        bool software = _lossBudget.Spend(lossSeen);
        string how = software ? "in software, after repeated losses" : "on the GPU";
        Console.Error.WriteLine($"[gpu-cs] GPU device lost ({reason}); recreating it {how}");
        const int Attempts = 8;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // A CPU adapter only on the last try: after a resume the GPU may take a moment to come back.
                AdapterUse use = attempt == Attempts - 1 ? AdapterUse.Display : AdapterUse.GpuOnly;
                if (software)
                {
                    use = AdapterUse.Software;
                }

                renderer.RecreateDevice(use);
                if (renderer.IsSoftware != _software)
                {
                    _software = renderer.IsSoftware;
                    PresentationChanged?.Invoke(); // the app's thread takes it up
                }

                renderer.Resize(_compositor.ViewportPixelWidth, _compositor.ViewportPixelHeight);
                long uploaded = renderer.AtlasUploadBytes;
                renderer.Prepare(_scene.Capacity, _glyphs, _compositor.Images);
                Stats.RecoveryAtlasBytes += renderer.AtlasUploadBytes - uploaded;
                Stats.GpuTimingSupported = renderer.GpuTimingSupported;
                Stats.DeviceLosses++;
                _recoveryStart = lossSeen;
                _compositor.Invalidate();
                return;
            }
            catch (Exception error) when (attempt < Attempts - 1 && !_stop)
            {
                int delay = 100 << attempt; // 0.1 s … 6.4 s, about 12.7 s in all
                Console.Error.WriteLine($"[gpu-cs] device recreation failed ({error.Message}); retrying in {delay} ms");
                Thread.Sleep(delay);
            }
        }
    }

    private void Loop(IRenderer renderer)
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

            if (WaitsUntilShown)
            {
                _queue.WaitForWork();
                continue;
            }

            // 2. Idle: block until the application commits something or a timed redraw (caret blink) is
            //    due. No polling: with no blinking caret the wait has no timeout at all.
            _compositor.CheckTimers(_clock.Now);
            // A resize drained after the last frame's acquire was drawn at the size before it: draw it at its own.
            bool nothingToDraw = !_compositor.IsAnimating && !_compositor.IsLooping && !_compositor.NeedsRedraw;
            if ((nothingToDraw || _compositor.IsHidden) && !renderer.ResizePending)
            {
                // A page rendering every frame passes through here between its frames, and they are still one run.
                if (!_pageEveryFrame)
                {
                    lastPresent = 0;
                }

                _continuing = false;
                _pacer?.Poll();
                // Input whose commands changed nothing on screen (a wheel at the end of a list, a hover
                // that stayed put) has no present to measure. Without this, its timestamp was charged to
                // whatever frame came next, seconds later.
                if (pendingInput != 0)
                {
                    Stats.InputsWithoutPresent++;
                    pendingInput = 0;
                }

                if (reportFrames > 0)
                {
                    Report(ref reportStart, ref reportFrames, ref gen0AtReport, idle: true);
                }
                // Nothing to present: answer a pending wake request now rather than after a present. A page rendering
                // every frame whose render changed nothing is answered a refresh after the last, as if there had been a
                // frame: at once, it rendered again as soon as it had, 46,000 times a second.
                double frameWakeIn = FrameWakeIn();
                bool woken = _snapshot.TakeWakeRequest();
                if (frameWakeIn <= 0 && _snapshot.TakeFrameWake(_queue.Taken))
                {
                    _lastFrameWake = Stopwatch.GetTimestamp();
                    frameWakeIn = double.PositiveInfinity;
                    woken = true;
                }

                if (woken)
                {
                    _snapshot.MarkCaughtUp();
                    NotifyPresentation();
                }

                double idleNow = _clock.Now;
                double deadline = Math.Min(_compositor.NextDeadline(idleNow), idleNow + frameWakeIn);
                if (double.IsPositiveInfinity(deadline))
                {
                    _queue.WaitForWork();
                }
                else
                {
                    double milliseconds = Math.Ceiling((deadline - idleNow) * 1000);
                    _queue.WaitForWork((int)Math.Clamp(milliseconds, 1, int.MaxValue));
                }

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
            _pacer?.Pace(_stopping, _beforeFrameStart);

            bool wasAnimating = _compositor.IsAnimating;
            long acquireStart = Stopwatch.GetTimestamp();
            FrameStatus status = renderer.BeginFrame();
            _pacer?.Acquired(Stopwatch.GetTimestamp());
            if (GpuCs.Diagnostics.ResizeTrace.Enabled)
            {
                double waited = Stopwatch.GetElapsedTime(acquireStart).TotalMilliseconds;
                GpuCs.Diagnostics.ResizeTrace.Log(
                    "render",
                    $"acquire {status} in {waited:F2} ms "
                        + $"(viewport {_compositor.ViewportPixelWidth}x{_compositor.ViewportPixelHeight})");
            }

            if (status == FrameStatus.DeviceLost)
            {
                Recover(renderer);
                continue;
            }

            if (status != FrameStatus.Presented)
            {
                if (_compositor.ViewportPixelWidth == 0 || _compositor.ViewportPixelHeight == 0)
                {
                    _queue.WaitForWork(); // minimised: wait for a resize
                }

                continue;
            }

            // 4. Commands that arrived while we waited for vsync still make this frame.
            //    Committed batches only: this frame is already acquired and must not show half a batch.
            long allocAtBegin = GC.GetAllocatedBytesForCurrentThread();
            long beforeLateDrain = pendingInput;
            //    On Windows not a resize: the drawable was acquired at the size before it, and a frame laid out for the
            //    new size would be drawn into it cut off, and shown so if the window grows before the next. Not on
            //    Wayland: held, the frame of the new size came a frame later, the frame of the old size before it took
            //    SDL's ack of the new size's configure, and with none left to ack KWin moved the window by its centre
            //    (a fast drag of the right edge left it at 3 positions, 145, 100 and 60 px; held only here, at one).
            bool holdResize = OperatingSystem.IsWindows();
            pendingInput = Drain(renderer, pendingInput, committedOnly: true, holdResize);
            // What this frame shows is taken: a render that asked to be woken once it was is answered now, rather
            // than after the present, so the next has the whole frame to be made in.
            _pageEveryFrame = _snapshot.TakeFrameWake(_queue.Taken);
            if (_pageEveryFrame)
            {
                _lastFrameWake = Stopwatch.GetTimestamp();
                _snapshot.MarkCaughtUp();
                NotifyPresentation();
            }

            long allocAfterDrain = GC.GetAllocatedBytesForCurrentThread();

            // 5. Sample everything at one instant, after the wait, so motion is as fresh as possible.
            long frameStart = Stopwatch.GetTimestamp();
            double now = _clock.FromStopwatchTimestamp(frameStart);
            _compositor.Tick(now);
            long allocAfterTick = GC.GetAllocatedBytesForCurrentThread();
            _compositor.BuildScene(_scene, now);
            long allocAfterBuild = GC.GetAllocatedBytesForCurrentThread();
            _pacer?.BeforePresent(pendingInput, _continuing);
            // The surface's size, which a late resize doesn't move: a resize drained after the acquire is drawn into a
            // surface of the size before it, and a window waiting for a frame of its new size must wait for the next.
            int surfaceWidth = renderer.PixelWidth;
            int surfaceHeight = renderer.PixelHeight;
            BeforePresent?.Invoke(surfaceWidth, surfaceHeight);
            // A frame of a new size is handed over just after DWM composes, so the window's resize, which follows it
            // from the size loop, is taken up in the same composition: otherwise one often fell each side of a
            // composition, and the frame was shown in the window of the size before.
            // The wait is taken with the frame's work already submitted, so the present and the resize have the
            // whole of the time to the next composition between them: 4 ms at 240 Hz.
            bool resize = IsResize(Volatile.Read(ref _presentedSize), surfaceWidth, surfaceHeight);
            renderer.EndFrame(
                _scene,
                _compositor.ClearColor,
                _compositor.Scale,
                _glyphs,
                _compositor.Images,
                resize ? _beforeResizePresent : null);
            // Width in the high half, height in the low, so one write publishes both.
            long presentedSize = ((long)surfaceWidth << 32) | (uint)surfaceHeight;
            Volatile.Write(ref _presentedSize, presentedSize);
            AfterPresent?.Invoke();
            _pacer?.AfterPresent(Stopwatch.GetTimestamp());
            _continuing = _compositor.IsAnimating || _compositor.IsLooping;
            long allocAfterEnd = GC.GetAllocatedBytesForCurrentThread();
            _compositor.WriteSnapshot(_snapshot, now);
            if (GpuCs.Diagnostics.ResizeTrace.Enabled)
            {
                GpuCs.Diagnostics.ResizeTrace.Log("render", "presented");
            }

            long allocAfterSnapshot = GC.GetAllocatedBytesForCurrentThread();
            long frameEnd = Stopwatch.GetTimestamp();
            bool wake = !_snapshot.PaceAtFrameStart && _snapshot.TakeWakeRequest();
            if (_compositor.ScrollVersion != _lastScrollVersion || wake)
            {
                _lastScrollVersion = _compositor.ScrollVersion;
                NotifyPresentation();
            }

            // 6. Instrumentation (allocation-free).
            long allocated = allocAfterSnapshot - allocBefore;
            bool grew = GrowthCount(renderer) != growthsBefore;
            Stats.FramesRendered++;
            Stats.SceneQuadCapacity = _scene.Capacity;
            if (++framesEver > WarmupFrames)
            {
                Stats.FrameAllocatedBytes += allocated;
                if (allocated > 0)
                {
                    Stats.AllocatingFrames++;
                }

                if (allocated > 0 && grew)
                {
                    Stats.GrowthFrames++;
                    Stats.GrowthBytes += allocated;
                }

                if (allocated > 0 && TraceAllocations)
                {
                    string growth = grew ? " (capacity growth)" : "";
                    TraceWriter.Standard.WriteLine(
                        $"[alloc] frame {Stats.FramesRendered}: {allocated} B{growth} | "
                            + $"begin {allocAtBegin - allocBefore} drain {allocAfterDrain - allocAtBegin} "
                            + $"tick {allocAfterTick - allocAfterDrain} build {allocAfterBuild - allocAfterTick} "
                            + $"end {allocAfterEnd - allocAfterBuild} snapshot {allocAfterSnapshot - allocAfterEnd} | "
                            + $"quads {_scene.QuadCount}/{_scene.Capacity} "
                            + $"viewport {_compositor.ViewportPixelWidth}x{_compositor.ViewportPixelHeight}");
                }
            }

            Stats.CpuMs.Add((frameEnd - frameStart) * tickMs);
            if (lastPresent != 0)
            {
                Stats.IntervalMs.Add((frameEnd - lastPresent) * tickMs);
            }

            lastPresent = frameEnd;
            if (pendingInput != 0)
            {
                // GPUCS_LAT_TRACE=1: why an input took longer than half a refresh to present (allocates; diagnostics
                // only).
                if (LatencyTrace && (frameEnd - pendingInput) * tickMs > 9)
                {
                    string drained = beforeLateDrain != pendingInput
                        ? "drained after the acquire"
                        : "drained before it";
                    TraceWriter.Standard.WriteLine(
                        $"[latency] {(frameEnd - pendingInput) * tickMs:F2} ms: "
                            + $"acquire began {(acquireStart - pendingInput) * tickMs:F2} ms after the input "
                            + $"and waited {(frameStart - acquireStart) * tickMs:F2} ms; "
                            + $"input {drained}; previous present {(_previousPresent - pendingInput) * tickMs:F2} ms; "
                            + $"animating {wasAnimating}: {_compositor.DescribeActive(_clock.Now)}");
                }

                Stats.InputLatencyMs.Add((frameEnd - pendingInput) * tickMs);
                pendingInput = 0;
            }

            _previousPresent = frameEnd;
            if (double.IsNaN(FirstPresentTime))
            {
                FirstPresentTime = _clock.FromStopwatchTimestamp(frameEnd);
            }

            if (double.IsNaN(FirstTextPresentTime) && _compositor.LastGlyphCount > 0)
            {
                FirstTextPresentTime = _clock.FromStopwatchTimestamp(frameEnd);
            }

            if (_recoveryStart != 0)
            {
                double milliseconds = Stopwatch.GetElapsedTime(_recoveryStart).TotalMilliseconds;
                Stats.RecoveryMs.Add(milliseconds);
                _recoveryStart = 0;
                if (_options.LiveStats)
                {
                    TraceWriter.Standard.WriteLine(
                        $"[gpu-cs] renderer recreated; first present {milliseconds:F1} ms after the loss was seen");
                }
            }

            if (TestDeviceLossInterval > 0)
            {
                if (_lastForcedLoss == 0)
                {
                    _lastForcedLoss = frameEnd;
                }
                else if ((frameEnd - _lastForcedLoss) * tickMs >= TestDeviceLossInterval * 1000)
                {
                    _lastForcedLoss = frameEnd;
                    renderer.ForceDeviceLoss();
                }
            }

            if (renderer.DeviceError is { } deviceError)
            {
                Console.Error.WriteLine("[gpu-cs] GPU error: " + deviceError);
                throw new InvalidOperationException(deviceError);
            }

            reportFrames++;
            if (Stopwatch.GetElapsedTime(reportStart).TotalSeconds >= 1)
            {
                Report(ref reportStart, ref reportFrames, ref gen0AtReport, idle: false);
            }
        }
    }

    // Sum of growth counters of everything the frame body can grow (cheap; no allocation).
    private int GrowthCount(IRenderer renderer) =>
        _scene.Growths
        + renderer.QuadBufferGrowths
        + _compositor.CapacityGrowths
        + _snapshot.Growths
        + (_glyphs?.Size ?? 0)
        + (_glyphs?.Color?.Size ?? 0)
        + (_glyphs?.Growths ?? 0)
        + _compositor.Images.Growths;

    private void NotifyPresentation()
    {
        if (PresentationChanged is { } notify && Interlocked.Exchange(ref _presentationChangedPending, 1) == 0)
        {
            notify();
        }
    }

    private long Drain(
        IRenderer renderer, long pendingInput, bool committedOnly = false, bool holdResize = false)
    {
        // Bounded: up to the commit point (or tail, under back-pressure) seen now, never chasing new commits.
        long limit = _queue.DrainLimit(committedOnly);
        if (holdResize && _queue.Holds(CommandKind.SetViewport, limit))
        {
            return pendingInput;
        }

        while (_queue.TryDequeue(limit, out CompositorCommand command))
        {
            _compositor.Apply(command);
            _commandsSinceReport++;
            if (command.Kind == CommandKind.SetViewport)
            {
                renderer.Resize((int)command.Value.X, (int)command.Value.Y);
                renderer.Origin = command.Value.W;
                renderer.Transparent = command.Value.W > 0;
                if (GpuCs.Diagnostics.ResizeTrace.Enabled)
                {
                    GpuCs.Diagnostics.ResizeTrace.Log(
                        "render",
                        $"viewport {(int)command.Value.X}x{(int)command.Value.Y} applied");
                }
            }
            // Keep the earliest unpresented input so latency covers the oldest waiting event.
            if (command.InputTimestamp != 0 && (pendingInput == 0 || command.InputTimestamp < pendingInput))
            {
                pendingInput = command.InputTimestamp;
            }
        }

        return pendingInput;
    }

    private long _commandsSinceReport;

    // When a page rendering every frame was last told to render, a Stopwatch timestamp.
    private long _lastFrameWake;

    // The last frame answered a page rendering every frame: the time to the next present is a present interval.
    private bool _pageEveryFrame;

    // Seconds until a page rendering every frame whose render is taken may be told to render again (0 or less: now), a
    // refresh after the last time; infinite with none waiting.
    private double FrameWakeIn()
    {
        // Minimised, a page rendering every frame waits to be shown, as a browser's requestAnimationFrame does.
        if (_compositor.IsHidden || !_snapshot.FrameWakeDue(_queue.Taken))
        {
            return double.PositiveInfinity;
        }

        double refreshMs = _pacer?.RefreshMs ?? 0;
        double period = refreshMs > 0 ? refreshMs / 1000 : 1 / 60.0;
        return period - Stopwatch.GetElapsedTime(_lastFrameWake).TotalSeconds;
    }
    private static readonly bool LatencyTrace = Environment.GetEnvironmentVariable("GPUCS_LAT_TRACE") == "1";
    private long _previousPresent;

    // Reporting allocates (string formatting); it runs outside the measured frame body.
    private static readonly bool DebugActive = Environment.GetEnvironmentVariable("GPUCS_DEBUG_ACTIVE") == "1";
    private readonly System.Text.StringBuilder _line = new(512);

    // The live-stats line is built in a reused buffer and written straight to stdout: it runs on the
    // render thread, outside the per-frame allocation window, and used to allocate about 1 KB a line.
    private void Report(ref long start, ref long frames, ref int gen0, bool idle)
    {
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        // Going idle after a short burst (a slider drag goes idle between moves, 180 times a second)
        // folds into the next line instead of printing one line per burst.
        if (idle && seconds < 1)
        {
            return;
        }

        if (_options.LiveStats)
        {
            int collections = GC.CollectionCount(0) - gen0;
            StringBuilder text = _line.Clear();
            text.Append("[frames] ").AppendNumber(frames, null, 4).Append(" in ").AppendNumber(seconds, "F2", 5)
              .Append("s (").AppendNumber(frames / seconds, "F1", 6).Append(" fps) | cpu ");
            Stats.CpuMs.Compute().AppendTo(text);
            text.Append(" | interval ");
            Stats.IntervalMs.Compute().AppendTo(text);
            text.Append(" | gpu µs ");
            if (Stats.GpuTimingSupported)
            {
                Stats.GpuUs.Compute().AppendTo(text);
            }
            else
            {
                text.Append("unavailable");
            }

            text.Append(" | alloc-frames ").AppendNumber(Stats.AllocatingFrames)
                .Append(" | gen0 +").AppendNumber(collections)
                .Append(" | cmds ").AppendNumber(_commandsSinceReport)
                .Append(" | springs ").AppendNumber(_compositor.ActiveTrackCount)
                .Append(" | glyphs ").AppendNumber(_compositor.LastGlyphCount)
                .Append(" culled ").AppendNumber(_compositor.LastCulledCount);
            if (idle)
            {
                text.Append(" | -> idle");
            }

            text.Append('\n');
            TraceWriter.Standard.Write(text);
            if (DebugActive)
            {
                TraceWriter.Standard.WriteLine("  active: " + _compositor.DescribeActive(_clock.Now));
            }
        }

        start = Stopwatch.GetTimestamp();
        frames = 0;
        _commandsSinceReport = 0;
        gen0 = GC.CollectionCount(0);
    }
}
