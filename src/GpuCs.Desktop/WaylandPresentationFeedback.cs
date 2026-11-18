using System.Diagnostics;
using System.Runtime.InteropServices;
using GpuCs.Diagnostics;
using GpuCs.Platform;

namespace GpuCs.Desktop;

/// <summary>
/// When frames reach the screen, from the compositor (Wayland's wp_presentation), and frame pacing built on it.
/// <para>
/// Under FIFO a render loop that acquires as soon as it can runs ahead of the display: while something animates,
/// the swapchain fills with queued frames and each one waits two refreshes before it is shown (measured: 36 ms
/// submit to screen at 60 Hz in KWin, so a key typed during an animation took 45 ms to appear against 11 ms
/// when idle). The compositor tells us when each frame was shown and the refresh period, so the render loop
/// can instead start each frame of an animation, drag or burst of typing just before the refresh that will show
/// it, with no two frames queued for the same refresh: <see cref="Pace"/>. The lead before the refresh is the
/// recent peak of a frame's work (acquire to submit; rises at once, decays 1/128 a frame) plus the compositor's
/// margin, how long before a refresh it needs the frame (KWin on hardware: 5.3 ms at 120 Hz, more than a refresh
/// at 240 Hz). A frame shown a refresh late with the refresh before it free sets the margin 1 ms past its slack;
/// each 2 s without one narrows it by 0.25 ms (1 to 50 ms). While frames take a refresh or more, they start at
/// once, as under FIFO.
/// </para>
/// The compositor reports CLOCK_MONOTONIC, which is what <see cref="Stopwatch"/> reads on Linux. Each window has
/// its own event queue, dispatched on its render thread. Allocation-free after creation.
/// GPUCS_PACING=fifo turns the pacing off (feedback is still measured).
/// </summary>
internal sealed unsafe class WaylandPresentationFeedback : IFramePacer, IDisposable
{
    public static readonly bool PacingDisabled = Environment.GetEnvironmentVariable("GPUCS_PACING") == "fifo";

    private const string Lib = "libwayland-client.so.0";
    private const int Slots = 16;
    private const int MaxInstances = 64;

    [StructLayout(LayoutKind.Sequential)]
    private struct WlMessage { public byte* Name; public byte* Signature; public void** Types; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlInterface { public byte* Name; public int Version; public int MethodCount; public WlMessage* Methods; public int EventCount; public WlMessage* Events; }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct WlArgument
    {
        [FieldOffset(0)] public uint U;
        [FieldOffset(0)] public nint P;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events; public short Revents; }

    private struct Pending
    {
        public nint Proxy;
        public long Input, Submit, Target; // Stopwatch ticks; Target 0 = not paced
        public bool Continuing, Lost; public long Work, Margin;
    }

    [DllImport(Lib)] private static extern nint wl_display_create_queue(nint display);
    [DllImport(Lib)] private static extern void wl_event_queue_destroy(nint queue);
    [DllImport(Lib)] private static extern nint wl_proxy_create_wrapper(nint proxy);
    [DllImport(Lib)] private static extern void wl_proxy_wrapper_destroy(nint wrapper);
    [DllImport(Lib)] private static extern void wl_proxy_set_queue(nint proxy, nint queue);
    [DllImport(Lib)] private static extern uint wl_proxy_get_version(nint proxy);
    [DllImport(Lib)] private static extern nint wl_proxy_marshal_array_flags(nint proxy, uint opcode, WlInterface* iface, uint version, uint flags, WlArgument* args);
    [DllImport(Lib)] private static extern int wl_proxy_add_listener(nint proxy, void** implementation, nint data);
    [DllImport(Lib)] private static extern void wl_proxy_destroy(nint proxy);
    [DllImport(Lib)] private static extern int wl_display_roundtrip_queue(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_dispatch_queue_pending(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_prepare_read_queue(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_read_events(nint display);
    [DllImport(Lib)] private static extern void wl_display_cancel_read(nint display);
    [DllImport(Lib)] private static extern int wl_display_flush(nint display);
    [DllImport(Lib)] private static extern int wl_display_get_fd(nint display);
    [DllImport("libc")] private static extern int poll(PollFd* fds, nuint n, int timeout);

    // The callbacks find their instance by index (data = instance << 8 | slot).
    private static readonly WaylandPresentationFeedback?[] s_instances = new WaylandPresentationFeedback?[MaxInstances];
    private static WlInterface* s_presentationIface, s_feedbackIface;
    private static void** s_registryListener, s_presentationListener, s_feedbackListener;
    private static WlInterface* s_registryIface;
    private static readonly object s_init = new();

    private readonly int _index;
    private readonly nint _display, _surface, _queue, _wrapper, _registry;
    private nint _presentation;
    private uint _clockId = uint.MaxValue;
    private readonly Pending[] _pending = new Pending[Slots];
    private int _submitSlot = -1;
    private readonly double _ticksPerNs = Stopwatch.Frequency / 1e9;

    // What the compositor last told us.
    private long _lastShown;        // ticks
    private long _refresh;          // ticks (0 = unknown)
    private bool _lastContinuing;
    private ulong _lastSeq;

    // Pacing.
    private long _lead;             // ticks before the refresh a paced frame starts: _work + _margin
    private long _work;             // upper estimate of a frame's start to its submit
    private long _margin;           // what the compositor needs after our submit: grows with late frames
    private long _frameStart;       // when the frame being made started (Pace returned)
    private long _lastLate;         // when a paced frame was last late (the margin narrows after 2 s without one)
    private long _plannedTarget;    // the refresh the frame being made is for

    /// <summary>Input to on-screen, for frames that carried input.</summary>
    public SampleWindow InputToScreenMs { get; } = new();
    /// <summary>Submit (end of the frame on the render thread) to on-screen.</summary>
    public SampleWindow SubmitToScreenMs { get; } = new();
    /// <summary>Frames that continued an animation; refreshes in between that showed no new frame; paced frames shown late.</summary>
    public long ContinuingFrames, RepeatedRefreshes, PacedFrames, LateFrames, Discarded;
    public double LeadMs => _lead * 1000.0 / Stopwatch.Frequency;
    /// <summary>Recent peak of a frame's start to its submit, ms.</summary>
    public double WorkMs => _work * 1000.0 / Stopwatch.Frequency;
    /// <summary>The compositor's margin in <see cref="LeadMs"/>, ms.</summary>
    public double MarginMs => _margin * 1000.0 / Stopwatch.Frequency;
    public double RefreshMs => _refresh * 1000.0 / Stopwatch.Frequency;

    /// <summary>Starts the windows and counts over, on the render thread.</summary>
    public void Reset()
    {
        InputToScreenMs.Clear(); SubmitToScreenMs.Clear();
        ContinuingFrames = RepeatedRefreshes = PacedFrames = LateFrames = Discarded = 0;
    }

    public bool Available => _presentation != 0 && _clockId == 1; // CLOCK_MONOTONIC

    public static WaylandPresentationFeedback? TryCreate(NativeSurface surface)
    {
        if (surface.Kind != NativeSurfaceKind.Wayland || !OperatingSystem.IsLinux()) return null;
        try
        {
            int index = -1;
            lock (s_init)
            {
                for (int i = 0; i < MaxInstances; i++)
                    if (s_instances[i] == null) { index = i; break; }
                if (index < 0) return null;
                EnsureInterfaces();
            }
            var f = new WaylandPresentationFeedback(surface, index);
            if (!f.Available)
            {
                f.Dispose();
                return null;
            }
            return f;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static void EnsureInterfaces()
    {
        if (s_presentationIface != null) return;
        nint lib = NativeLibrary.Load(Lib);
        s_registryIface = (WlInterface*)NativeLibrary.GetExport(lib, "wl_registry_interface");
        void* surfaceIface = (void*)NativeLibrary.GetExport(lib, "wl_surface_interface");
        void* outputIface = (void*)NativeLibrary.GetExport(lib, "wl_output_interface");

        // presentation-time.xml, version 1, by hand (no generated code).
        var presentation = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        var feedback = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        void** nulls = (void**)NativeMemory.AllocZeroed(8, (nuint)sizeof(void*));
        void** feedbackTypes = (void**)NativeMemory.AllocZeroed(2, (nuint)sizeof(void*));
        feedbackTypes[0] = surfaceIface;
        feedbackTypes[1] = feedback;
        void** outputTypes = (void**)NativeMemory.AllocZeroed(1, (nuint)sizeof(void*));
        outputTypes[0] = outputIface;

        var pMethods = (WlMessage*)NativeMemory.AllocZeroed(2, (nuint)sizeof(WlMessage));
        pMethods[0] = new WlMessage { Name = Str("destroy"), Signature = Str(""), Types = nulls };
        pMethods[1] = new WlMessage { Name = Str("feedback"), Signature = Str("on"), Types = feedbackTypes };
        var pEvents = (WlMessage*)NativeMemory.AllocZeroed(1, (nuint)sizeof(WlMessage));
        pEvents[0] = new WlMessage { Name = Str("clock_id"), Signature = Str("u"), Types = nulls };
        *presentation = new WlInterface { Name = Str("wp_presentation"), Version = 1, MethodCount = 2, Methods = pMethods, EventCount = 1, Events = pEvents };

        var fEvents = (WlMessage*)NativeMemory.AllocZeroed(3, (nuint)sizeof(WlMessage));
        fEvents[0] = new WlMessage { Name = Str("sync_output"), Signature = Str("o"), Types = outputTypes };
        fEvents[1] = new WlMessage { Name = Str("presented"), Signature = Str("uuuuuuu"), Types = nulls };
        fEvents[2] = new WlMessage { Name = Str("discarded"), Signature = Str(""), Types = nulls };
        *feedback = new WlInterface { Name = Str("wp_presentation_feedback"), Version = 1, EventCount = 3, Events = fEvents };

        s_registryListener = (void**)NativeMemory.Alloc(2, (nuint)sizeof(void*));
        s_registryListener[0] = (delegate* unmanaged<nint, nint, uint, byte*, uint, void>)&OnGlobal;
        s_registryListener[1] = (delegate* unmanaged<nint, nint, uint, void>)&OnGlobalRemove;
        s_presentationListener = (void**)NativeMemory.Alloc(1, (nuint)sizeof(void*));
        s_presentationListener[0] = (delegate* unmanaged<nint, nint, uint, void>)&OnClockId;
        s_feedbackListener = (void**)NativeMemory.Alloc(3, (nuint)sizeof(void*));
        s_feedbackListener[0] = (delegate* unmanaged<nint, nint, nint, void>)&OnSyncOutput;
        s_feedbackListener[1] = (delegate* unmanaged<nint, nint, uint, uint, uint, uint, uint, uint, uint, void>)&OnPresented;
        s_feedbackListener[2] = (delegate* unmanaged<nint, nint, void>)&OnDiscarded;
        s_feedbackIface = feedback;
        s_presentationIface = presentation;
    }

    private WaylandPresentationFeedback(NativeSurface surface, int index)
    {
        _index = index;
        s_instances[index] = this;
        _display = surface.Display;
        _surface = surface.Window;
        _margin = Stopwatch.Frequency * 3 / 1000; // 3 ms to start; adapts
        _lead = _margin;

        _queue = wl_display_create_queue(_display);
        _wrapper = wl_proxy_create_wrapper(_display);
        wl_proxy_set_queue(_wrapper, _queue);
        WlArgument arg = default; // wl_display.get_registry(new_id)
        _registry = wl_proxy_marshal_array_flags(_wrapper, 1, s_registryIface, wl_proxy_get_version(_wrapper), 0, &arg);
        wl_proxy_add_listener(_registry, s_registryListener, index << 8);
        wl_display_roundtrip_queue(_display, _queue); // globals: binds wp_presentation
        wl_display_roundtrip_queue(_display, _queue); // its clock_id
    }

    private static byte* Str(string s)
    {
        byte* p = (byte*)NativeMemory.Alloc((nuint)s.Length + 1);
        for (int i = 0; i < s.Length; i++) p[i] = (byte)s[i];
        p[s.Length] = 0;
        return p;
    }

    private static bool IsPresentation(byte* name)
    {
        ReadOnlySpan<byte> want = "wp_presentation"u8;
        for (int i = 0; i < want.Length; i++)
            if (name[i] != want[i]) return false;
        return name[want.Length] == 0;
    }

    [UnmanagedCallersOnly]
    private static void OnGlobal(nint data, nint registry, uint name, byte* iface, uint version)
    {
        var self = s_instances[(int)(data >> 8)];
        if (self == null || self._presentation != 0 || !IsPresentation(iface)) return;
        WlArgument* args = stackalloc WlArgument[4]; // wl_registry.bind(name, interface, version, new_id)
        args[0].U = name;
        args[1].P = (nint)s_presentationIface->Name;
        args[2].U = 1;
        args[3].P = 0;
        self._presentation = wl_proxy_marshal_array_flags(registry, 0, s_presentationIface, 1, 0, args);
        wl_proxy_add_listener(self._presentation, s_presentationListener, data);
    }

    [UnmanagedCallersOnly] private static void OnGlobalRemove(nint data, nint registry, uint name) { }
    [UnmanagedCallersOnly] private static void OnSyncOutput(nint data, nint feedback, nint output) { }

    [UnmanagedCallersOnly]
    private static void OnClockId(nint data, nint presentation, uint clock)
    {
        if (s_instances[(int)(data >> 8)] is { } self) self._clockId = clock;
    }

    [UnmanagedCallersOnly]
    private static void OnPresented(nint data, nint feedback, uint secHi, uint secLo, uint nsec, uint refresh, uint seqHi, uint seqLo, uint flags)
    {
        wl_proxy_destroy(feedback);
        var self = s_instances[(int)(data >> 8)];
        if (self == null) return;
        ref Pending p = ref self._pending[(int)(data & 0xFF)];
        long shown = (long)((((ulong)secHi << 32 | secLo) * 1_000_000_000UL + nsec) * self._ticksPerNs);
        if (refresh != 0) self._refresh = (long)(refresh * self._ticksPerNs);
        double toMs = 1000.0 / Stopwatch.Frequency;
        if (p.Input != 0) self.InputToScreenMs.Add((shown - p.Input) * toMs);
        if (p.Submit != 0) self.SubmitToScreenMs.Add((shown - p.Submit) * toMs);

        ulong seq = (ulong)seqHi << 32 | seqLo;
        if (p.Continuing && self._lastContinuing && self._lastShown != 0)
        {
            self.ContinuingFrames++;
            long gap = seq > self._lastSeq && self._lastSeq != 0 ? (long)(seq - self._lastSeq)
                : self._refresh > 0 ? (long)Math.Round((shown - self._lastShown) / (double)self._refresh) : 1;
            if (gap > 1) self.RepeatedRefreshes += gap - 1;
        }
        if (p.Target != 0 && self._refresh > 0)
        {
            self.PacedFrames++;
            if (shown - p.Target > self._refresh / 2)
            {
                self.LateFrames++;
                // The compositor needed the frame earlier: the margin widens by 1 ms. Only if the refresh before ours
                // had already gone by (otherwise a late frame ahead of this one held it back), and only if it was
                // submitted on schedule (a frame whose work ran over was late for that, which the work peak takes
                // in). Setting it straight past the late frame's slack trusted one outlier: KWin at 240 Hz once
                // missed a frame submitted 11 ms ahead, and the margin stayed 12 ms for the rest of the run.
                if (self._lastShown < p.Target - self._refresh / 2 && p.Target - p.Submit >= p.Margin)
                    self._margin = Math.Min(self._margin + Stopwatch.Frequency / 1000, MaxMargin);
                self._lastLate = shown;
            }
            else if (shown - self._lastLate >= 2 * Stopwatch.Frequency)
            {
                self._margin = Math.Max(self._margin - Stopwatch.Frequency / 4000, Stopwatch.Frequency / 1000);
                self._lastLate = shown;
            }
        }
        self._lastSeq = seq;
        self._lastShown = shown;
        self._lastContinuing = p.Continuing;
        p = default;
    }

    [UnmanagedCallersOnly]
    private static void OnDiscarded(nint data, nint feedback)
    {
        wl_proxy_destroy(feedback);
        var self = s_instances[(int)(data >> 8)];
        if (self == null) return;
        self.Discarded++;
        self._lastContinuing = false;
        self._pending[(int)(data & 0xFF)] = default;
    }

    /// <summary>
    /// Waits until the frame about to be made should start: <see cref="LeadMs"/> (its own work plus the
    /// compositor's margin) before the first refresh it can make that no frame in flight is expected at. Frames in
    /// flight are allowed (a compositor that takes longer than a refresh from commit to screen, as KWin does at
    /// 240 Hz, needs two), but never two for the same refresh: that is the queue FIFO builds, where every frame
    /// waits behind the ones before it. With nothing in flight it starts at once.
    /// <paramref name="beforeStart"/> runs once, <see cref="AppMarginMs"/> before the frame starts (or at once,
    /// if that has passed): the app thread's paced work (one drag flush per frame) goes there, so the frame shows
    /// the pointer as it was just before it started rather than a refresh earlier.
    /// </summary>
    public void Pace(Func<bool> stop, Action beforeStart)
    {
        _plannedTarget = 0;
        Poll();
        long now = Stopwatch.GetTimestamp();
        _frameStart = now;
        if (PacingDisabled) return;
        if (_refresh <= 0 || _lastShown == 0) { beforeStart(); return; }
        _lead = _work + _margin;

        // The refresh the latest frame in flight is expected at; ours comes after it.
        // Each frame in flight takes a refresh of its own after the last one shown, however it was planned: a
        // frame that slipped a refresh pushes those behind it along, and planning by their targets alone kept
        // every later frame a refresh late (KWin at 240 Hz, after one late frame).
        int inFlight = InFlight(now, out long latest);

        // Frames that take a refresh or more cannot each start just before theirs: they start as soon as no more
        // frames are in flight than the compositor holds (one, plus one per refresh of its margin, taken as at
        // least the 5.3 ms KWin needed on hardware: a drag paces too few frames to learn it), overlapping
        // their wait as FIFO does without its queue (KWin at 240 Hz: a drag's 5-7 ms frames 22 ms to the screen
        // paced, 19 ms queued; one in flight was not enough there. Lavapipe's 12-27 ms frames at 60 Hz, queued
        // as FIFO does, 77 ms at p95).
        if (_work >= _refresh)
        {
            int limit = 1 + (int)(Math.Max(_margin, Stopwatch.Frequency / 200) / _refresh);
            while (inFlight > limit && !stop())
            {
                WaitForEvents(1);
                inFlight = InFlight(Stopwatch.GetTimestamp(), out latest);
            }
            beforeStart();
            _frameStart = Stopwatch.GetTimestamp();
            return;
        }
        long target = NextRefresh(now + _lead);
        _plannedTarget = target;
        if (latest == 0) { beforeStart(); return; } // nothing in flight: nothing to queue behind
        while (target <= latest) target += _refresh;
        _plannedTarget = target;

        long msTicks = Stopwatch.Frequency / 1000;
        long start = target - _lead, wakeApp = start - AppMarginMs * msTicks;
        bool woken = false;
        while (!stop())
        {
            now = Stopwatch.GetTimestamp();
            if (!woken && now >= wakeApp - msTicks / 2) { beforeStart(); woken = true; }
            long left = (woken ? start : wakeApp) - now;
            if (woken && left < msTicks) break; // wakes up to 1 ms early, never late
            WaitForEvents((int)Math.Max(0, left / msTicks));
        }
        if (!woken) beforeStart();
        _frameStart = Stopwatch.GetTimestamp();
    }

    /// <summary>Starts a frame now, unplanned (a new size, which the compositor is waiting on).</summary>
    public void StartNow()
    {
        _plannedTarget = 0;
        Poll();
        _frameStart = Stopwatch.GetTimestamp();
    }

    /// <summary>Frames in flight, and the refresh the latest of them is expected at (0 with none).</summary>
    private int InFlight(long now, out long latest)
    {
        latest = 0;
        int inFlight = 0;
        for (int i = 0; i < Slots; i++)
        {
            ref Pending p = ref _pending[i];
            if (p.Proxy == 0 || p.Lost) continue;
            if (p.Submit != 0 && now - p.Submit > Stopwatch.Frequency / 2) { p.Lost = true; continue; } // never answered
            long expected = p.Target != 0 ? p.Target : NextRefresh((p.Submit != 0 ? p.Submit : now) + _margin);
            latest = Math.Max(latest, expected);
            inFlight++;
        }
        if (inFlight > 0) latest = Math.Max(latest, _lastShown + inFlight * _refresh);
        return inFlight;
    }

    /// <summary>The compositor's margin never grows past this (50 ms: a compositor three refreshes deep at 60 Hz).</summary>
    private static readonly long MaxMargin = Stopwatch.Frequency / 20;

    private static readonly long AcquireCountsUpTo = Stopwatch.Frequency / 500; // 2 ms

    /// <summary>How long before a paced frame starts the app is woken for its paced work (a drag flush took 1.5-3 ms in the Inbox).</summary>
    public const int AppMarginMs = 3;

    /// <summary>Blocks on the display's socket for up to <paramref name="ms"/> and dispatches what arrived.</summary>
    private void WaitForEvents(int ms)
    {
        while (wl_display_prepare_read_queue(_display, _queue) != 0)
            wl_display_dispatch_queue_pending(_display, _queue);
        wl_display_flush(_display);
        PollFd fd = new() { Fd = wl_display_get_fd(_display), Events = 1 /* POLLIN */ };
        if (poll(&fd, 1, ms) > 0) wl_display_read_events(_display);
        else wl_display_cancel_read(_display);
        wl_display_dispatch_queue_pending(_display, _queue);
    }

    /// <summary>The first refresh at or after <paramref name="t"/>, from the last one shown.</summary>
    private long NextRefresh(long t)
    {
        if (t <= _lastShown) return _lastShown;
        long n = (t - _lastShown + _refresh - 1) / _refresh;
        return _lastShown + n * _refresh;
    }

    /// <summary>
    /// Right after the swapchain image was acquired. The acquire counts in the frame's work up to
    /// <see cref="AcquireCountsUpTo"/> (it took 0.5-1.2 ms on NVIDIA under KWin, and leaving it out made frames
    /// late); beyond that it was waiting for an image, which the lead should not grow to cover.
    /// </summary>
    public void Acquired(long time)
    {
        if (_frameStart != 0) _frameStart = Math.Max(_frameStart, time - AcquireCountsUpTo);
    }

    /// <summary>Right before the frame is presented: asks for feedback on the surface's next commit.</summary>
    public void BeforePresent(long inputStamp, bool continuing)
    {
        Poll();
        int slot = -1;
        for (int i = 0; i < Slots; i++)
            if (_pending[i].Proxy == 0) { slot = i; break; }
        _submitSlot = slot;
        if (slot < 0) return;
        WlArgument* args = stackalloc WlArgument[2]; // wp_presentation.feedback(surface, new_id)
        args[0].P = _surface;
        args[1].P = 0;
        nint fb = wl_proxy_marshal_array_flags(_presentation, 1, s_feedbackIface, 1, 0, args);
        wl_proxy_add_listener(fb, s_feedbackListener, _index << 8 | slot);
        _pending[slot] = new Pending { Proxy = fb, Input = inputStamp, Continuing = continuing, Target = _plannedTarget, Margin = _margin };
        _plannedTarget = 0;
        wl_display_flush(_display);
    }

    /// <summary>Right after the present: the submit time.</summary>
    public void AfterPresent(long submit)
    {
        if (_submitSlot >= 0) { _pending[_submitSlot].Submit = submit; _pending[_submitSlot].Work = submit - _frameStart; }
        _submitSlot = -1;
        if (_frameStart != 0 && _refresh > 0)
        {
            // The recent peak: a frame that overran it was late (KWin at 120 Hz: frames of 0.6 ms with the odd
            // 1.5-4 ms one about every second, each a repeated refresh while the estimate only moved part of the way up;
            // decaying 1/32 a frame it had dropped again by the next one).
            long w = Math.Min(submit - _frameStart, Stopwatch.Frequency / 30);
            _work = w > _work ? w : _work + (w - _work) / 128;
        }
        _frameStart = 0;
    }

    /// <summary>Delivers feedback that has arrived, without blocking.</summary>
    public void Poll() => WaitForEvents(0);

    /// <summary>Waits up to <paramref name="ms"/> for outstanding feedback (at exit, for the statistics).</summary>
    public void Drain(int ms)
    {
        long end = Stopwatch.GetTimestamp() + ms * Stopwatch.Frequency / 1000;
        while (Stopwatch.GetTimestamp() < end)
        {
            bool any = false;
            for (int i = 0; i < Slots; i++) any |= _pending[i].Proxy != 0;
            if (!any) return;
            Poll();
            Thread.Sleep(2);
        }
    }

    public void Dispose()
    {
        s_instances[_index] = null; // feedback still in flight is ignored (and destroyed) when it arrives
        if (_presentation != 0) wl_proxy_destroy(_presentation);
        if (_registry != 0) wl_proxy_destroy(_registry);
        if (_wrapper != 0) wl_proxy_wrapper_destroy(_wrapper);
    }
}
