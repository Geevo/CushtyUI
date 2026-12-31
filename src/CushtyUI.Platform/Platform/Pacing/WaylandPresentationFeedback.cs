using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;

namespace CushtyUI.Platform.Pacing;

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
/// at 240 Hz), which <see cref="CompositorMargin"/> learns. While frames take a refresh or more, they start at once,
/// as under FIFO.
/// </para>
/// The compositor reports CLOCK_MONOTONIC, which is what <see cref="Stopwatch"/> reads on Linux. Each window has
/// its own event queue, dispatched on its render thread. Allocation-free after creation.
/// CUSHTY_PACING=fifo turns the pacing off (feedback is still measured).
/// </summary>
internal sealed unsafe class WaylandPresentationFeedback : IFramePacer, IDisposable
{
    private const string Lib = "libwayland-client.so.0";
    private const int Slots = 16;
    private const int MaxInstances = 64;

    [StructLayout(LayoutKind.Sequential)]
    private struct WlMessage
    {
        public byte* Name;
        public byte* Signature;
        public void** Types;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlInterface
    {
        public byte* Name;
        public int Version;
        public int MethodCount;
        public WlMessage* Methods;
        public int EventCount;
        public WlMessage* Events;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct WlArgument
    {
        [FieldOffset(0)] public uint Unsigned;
        [FieldOffset(0)] public nint Pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    private struct Pending
    {
        public nint Proxy;
        // Stopwatch ticks; Target 0 = not paced.
        public long Input;
        public long Submit;
        public long Target;
        public bool Continuing;
        public bool Lost;
        public bool Alone; // no other frame in flight when it was submitted
        public long Work;
        public long Margin;
    }

    [DllImport(Lib)] private static extern nint wl_display_create_queue(nint display);
    [DllImport(Lib)] private static extern void wl_event_queue_destroy(nint queue);
    [DllImport(Lib)] private static extern nint wl_proxy_create_wrapper(nint proxy);
    [DllImport(Lib)] private static extern void wl_proxy_wrapper_destroy(nint wrapper);
    [DllImport(Lib)] private static extern void wl_proxy_set_queue(nint proxy, nint queue);
    [DllImport(Lib)] private static extern uint wl_proxy_get_version(nint proxy);
    [DllImport(Lib)]
    private static extern nint wl_proxy_marshal_array_flags(
        nint proxy,
        uint opcode,
        WlInterface* wlInterface,
        uint version,
        uint flags,
        WlArgument* args);
    [DllImport(Lib)] private static extern int wl_proxy_add_listener(nint proxy, void** implementation, nint data);
    [DllImport(Lib)] private static extern void wl_proxy_destroy(nint proxy);
    [DllImport(Lib)] private static extern int wl_display_roundtrip_queue(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_dispatch_queue_pending(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_prepare_read_queue(nint display, nint queue);
    [DllImport(Lib)] private static extern int wl_display_read_events(nint display);
    [DllImport(Lib)] private static extern void wl_display_cancel_read(nint display);
    [DllImport(Lib)] private static extern int wl_display_flush(nint display);
    [DllImport(Lib)] private static extern int wl_display_get_fd(nint display);
    [DllImport("libc")] private static extern int poll(PollFd* fds, nuint count, int timeout);

    // The callbacks find their instance by index (data = instance << 8 | slot).
    private static readonly WaylandPresentationFeedback?[] Instances = new WaylandPresentationFeedback?[MaxInstances];
    private static WlInterface* s_presentationInterface, s_feedbackInterface;
    private static void** s_registryListener, s_presentationListener, s_feedbackListener;
    private static WlInterface* s_registryInterface;
    private static readonly Lock InitLock = new();

    private readonly bool _presentWaits; // presenting holds frames to the screen's rate without us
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
    private ulong _lastSequence;

    // Pacing.
    private long _lead;             // ticks before the refresh a paced frame starts: _work + _margin
    private long _work;             // upper estimate of a frame's start to its submit
    private CompositorMargin _margin = new(); // what the compositor needs after our submit
    private long _frameStart;       // when the frame being made started (Pace returned)
    private long _plannedTarget;    // the refresh the frame being made is for
    private long _startedFor;       // the refresh the last frame started with no target began ahead of (0 = none yet)
    private long _passed;           // the refresh a render that changed nothing let pass (0 = none)
    private long _passedStart;      // as _startedFor, for such a render (0 = none)

    /// <summary>Input to on-screen, for frames that carried input.</summary>
    public SampleWindow InputToScreenMs { get; } = new();
    /// <summary>Submit (end of the frame on the render thread) to on-screen.</summary>
    public SampleWindow SubmitToScreenMs { get; } = new();
    /// <summary>
    /// Frames that continued an animation; refreshes in between that showed no new frame; paced frames shown late;
    /// frames held until the one before was answered for, with nothing to plan them by.
    /// </summary>
    public long ContinuingFrames, RepeatedRefreshes, PacedFrames, LateFrames, Discarded, HeldFrames;
    public double LeadMs => _lead * 1000.0 / Stopwatch.Frequency;
    /// <summary>Recent peak of a frame's start to its submit, ms.</summary>
    public double WorkMs => _work * 1000.0 / Stopwatch.Frequency;
    /// <summary>The compositor's margin in <see cref="LeadMs"/>, ms.</summary>
    public double MarginMs => _margin.Ticks * 1000.0 / Stopwatch.Frequency;
    public double RefreshMs => _refresh * 1000.0 / Stopwatch.Frequency;

    /// <summary>Starts the windows and counts over, on the render thread.</summary>
    public void Reset()
    {
        InputToScreenMs.Clear();
        SubmitToScreenMs.Clear();
        ContinuingFrames = RepeatedRefreshes = PacedFrames = LateFrames = Discarded = HeldFrames = 0;
    }

    public bool Available => _presentation != 0 && _clockId == 1; // CLOCK_MONOTONIC

    public static WaylandPresentationFeedback? TryCreate(NativeSurface surface, bool presentWaits)
    {
        if (surface.Kind != NativeSurfaceKind.Wayland || !OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            int index = -1;
            lock (InitLock)
            {
                for (int i = 0; i < MaxInstances; i++)
                {
                    if (Instances[i] == null)
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    return null;
                }

                EnsureInterfaces();
            }

            var feedback = new WaylandPresentationFeedback(surface, index, presentWaits);
            if (!feedback.Available)
            {
                feedback.Dispose();
                return null;
            }

            return feedback;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static void EnsureInterfaces()
    {
        if (s_presentationInterface != null)
        {
            return;
        }

        nint library = NativeLibrary.Load(Lib);
        s_registryInterface = (WlInterface*)NativeLibrary.GetExport(library, "wl_registry_interface");
        void* surfaceInterface = (void*)NativeLibrary.GetExport(library, "wl_surface_interface");
        void* outputInterface = (void*)NativeLibrary.GetExport(library, "wl_output_interface");

        // presentation-time.xml, version 1, by hand (no generated code).
        var presentation = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        var feedback = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        void** nulls = (void**)NativeMemory.AllocZeroed(8, (nuint)sizeof(void*));
        void** feedbackTypes = (void**)NativeMemory.AllocZeroed(2, (nuint)sizeof(void*));
        feedbackTypes[0] = surfaceInterface;
        feedbackTypes[1] = feedback;
        void** outputTypes = (void**)NativeMemory.AllocZeroed(1, (nuint)sizeof(void*));
        outputTypes[0] = outputInterface;

        var presentationMethods = (WlMessage*)NativeMemory.AllocZeroed(2, (nuint)sizeof(WlMessage));
        presentationMethods[0] = new WlMessage { Name = Str("destroy"), Signature = Str(""), Types = nulls };
        presentationMethods[1] = new WlMessage { Name = Str("feedback"), Signature = Str("on"), Types = feedbackTypes };
        var presentationEvents = (WlMessage*)NativeMemory.AllocZeroed(1, (nuint)sizeof(WlMessage));
        presentationEvents[0] = new WlMessage { Name = Str("clock_id"), Signature = Str("u"), Types = nulls };
        *presentation = new WlInterface
        {
            Name = Str("wp_presentation"),
            Version = 1,
            MethodCount = 2,
            Methods = presentationMethods,
            EventCount = 1,
            Events = presentationEvents,
        };

        var feedbackEvents = (WlMessage*)NativeMemory.AllocZeroed(3, (nuint)sizeof(WlMessage));
        feedbackEvents[0] = new WlMessage { Name = Str("sync_output"), Signature = Str("o"), Types = outputTypes };
        feedbackEvents[1] = new WlMessage { Name = Str("presented"), Signature = Str("uuuuuuu"), Types = nulls };
        feedbackEvents[2] = new WlMessage { Name = Str("discarded"), Signature = Str(""), Types = nulls };
        *feedback = new WlInterface
        {
            Name = Str("wp_presentation_feedback"),
            Version = 1,
            EventCount = 3,
            Events = feedbackEvents,
        };

        s_registryListener = (void**)NativeMemory.Alloc(2, (nuint)sizeof(void*));
        s_registryListener[0] = (delegate* unmanaged<nint, nint, uint, byte*, uint, void>)&OnGlobal;
        s_registryListener[1] = (delegate* unmanaged<nint, nint, uint, void>)&OnGlobalRemove;
        s_presentationListener = (void**)NativeMemory.Alloc(1, (nuint)sizeof(void*));
        s_presentationListener[0] = (delegate* unmanaged<nint, nint, uint, void>)&OnClockId;
        s_feedbackListener = (void**)NativeMemory.Alloc(3, (nuint)sizeof(void*));
        s_feedbackListener[0] = (delegate* unmanaged<nint, nint, nint, void>)&OnSyncOutput;
        delegate* unmanaged<nint, nint, uint, uint, uint, uint, uint, uint, uint, void> onPresented = &OnPresented;
        s_feedbackListener[1] = onPresented;
        s_feedbackListener[2] = (delegate* unmanaged<nint, nint, void>)&OnDiscarded;
        s_feedbackInterface = feedback;
        s_presentationInterface = presentation;
    }

    private WaylandPresentationFeedback(NativeSurface surface, int index, bool presentWaits)
    {
        _presentWaits = presentWaits;
        _index = index;
        Instances[index] = this;
        _display = surface.Display;
        _surface = surface.Window;
        _lead = _margin.Ticks;

        _queue = wl_display_create_queue(_display);
        _wrapper = wl_proxy_create_wrapper(_display);
        wl_proxy_set_queue(_wrapper, _queue);
        WlArgument argument = default; // wl_display.get_registry(new_id)
        _registry = wl_proxy_marshal_array_flags(
            _wrapper,
            1,
            s_registryInterface,
            wl_proxy_get_version(_wrapper),
            0,
            &argument);
        wl_proxy_add_listener(_registry, s_registryListener, index << 8);
        wl_display_roundtrip_queue(_display, _queue); // globals: binds wp_presentation
        wl_display_roundtrip_queue(_display, _queue); // its clock_id
    }

    private static byte* Str(string text)
    {
        byte* bytes = (byte*)NativeMemory.Alloc((nuint)text.Length + 1);
        for (int i = 0; i < text.Length; i++)
        {
            bytes[i] = (byte)text[i];
        }

        bytes[text.Length] = 0;
        return bytes;
    }

    private static bool IsPresentation(byte* name)
    {
        ReadOnlySpan<byte> want = "wp_presentation"u8;
        for (int i = 0; i < want.Length; i++)
        {
            if (name[i] != want[i])
            {
                return false;
            }
        }

        return name[want.Length] == 0;
    }

    [UnmanagedCallersOnly]
    private static void OnGlobal(nint data, nint registry, uint name, byte* interfaceName, uint version)
    {
        WaylandPresentationFeedback? self = Instances[(int)(data >> 8)];
        if (self == null || self._presentation != 0 || !IsPresentation(interfaceName))
        {
            return;
        }

        WlArgument* args = stackalloc WlArgument[4]; // wl_registry.bind(name, interface, version, new_id)
        args[0].Unsigned = name;
        args[1].Pointer = (nint)s_presentationInterface->Name;
        args[2].Unsigned = 1;
        args[3].Pointer = 0;
        self._presentation = wl_proxy_marshal_array_flags(registry, 0, s_presentationInterface, 1, 0, args);
        wl_proxy_add_listener(self._presentation, s_presentationListener, data);
    }

    [UnmanagedCallersOnly]
    private static void OnGlobalRemove(nint data, nint registry, uint name)
    {
    }
    [UnmanagedCallersOnly]
    private static void OnSyncOutput(nint data, nint feedback, nint output)
    {
    }

    [UnmanagedCallersOnly]
    private static void OnClockId(nint data, nint presentation, uint clock)
    {
        if (Instances[(int)(data >> 8)] is { } self)
        {
            self._clockId = clock;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPresented(
        nint data,
        nint feedback,
        uint secHi,
        uint secLo,
        uint nsec,
        uint refresh,
        uint sequenceHigh,
        uint sequenceLow,
        uint flags)
    {
        wl_proxy_destroy(feedback);
        WaylandPresentationFeedback? self = Instances[(int)(data >> 8)];
        if (self == null)
        {
            return;
        }

        ref Pending pending = ref self._pending[(int)(data & 0xFF)];
        long shown = (long)((((((ulong)secHi << 32) | secLo) * 1_000_000_000UL) + nsec) * self._ticksPerNs);
        if (refresh != 0)
        {
            self._refresh = (long)(refresh * self._ticksPerNs);
        }

        double toMs = 1000.0 / Stopwatch.Frequency;
        if (pending.Input != 0)
        {
            self.InputToScreenMs.Add((shown - pending.Input) * toMs);
        }

        if (pending.Submit != 0)
        {
            self.SubmitToScreenMs.Add((shown - pending.Submit) * toMs);
        }

        ulong sequence = ((ulong)sequenceHigh << 32) | sequenceLow;
        if (pending.Continuing && self._lastContinuing && self._lastShown != 0)
        {
            self.ContinuingFrames++;
            // Refreshes since the last one shown: by sequence number, else by time, else one.
            long gap;
            if (sequence > self._lastSequence && self._lastSequence != 0)
            {
                gap = (long)(sequence - self._lastSequence);
            }
            else if (self._refresh > 0)
            {
                gap = (long)Math.Round((shown - self._lastShown) / (double)self._refresh);
            }
            else
            {
                gap = 1;
            }

            if (gap > 1)
            {
                self.RepeatedRefreshes += gap - 1;
            }
        }

        if (pending.Alone && pending.Submit != 0 && shown > pending.Submit)
        {
            self._margin.Bound(shown - pending.Submit);
        }

        if (pending.Target != 0 && self._refresh > 0)
        {
            self.PacedFrames++;
            bool late = self._margin.Shown(
                pending.Target, pending.Submit, pending.Margin, self._lastShown, shown, self._refresh);
            if (late)
            {
                self.LateFrames++;
            }
        }

        self._lastSequence = sequence;
        self._lastShown = shown;
        self._lastContinuing = pending.Continuing;
        pending = default;
    }

    [UnmanagedCallersOnly]
    private static void OnDiscarded(nint data, nint feedback)
    {
        wl_proxy_destroy(feedback);
        WaylandPresentationFeedback? self = Instances[(int)(data >> 8)];
        if (self == null)
        {
            return;
        }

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
        if (PacingSetting.PacingDisabled)
        {
            return;
        }

        if (_refresh <= 0 || _lastShown == 0)
        {
            // Not where presenting waits already: with one frame in flight, and an answer later than a refresh (KWin's
            // at 240 Hz), Vulkan drew only every other refresh.
            if (!_presentWaits)
            {
                WaitForAnswer(stop);
            }

            beforeStart();
            _frameStart = Stopwatch.GetTimestamp();
            return;
        }

        _lead = _work + _margin.Ticks;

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
        // as FIFO does, 77 ms at p95). So do all frames once the compositor needs a refresh or more: started a refresh
        // or more ahead of their own, as the queue would, they gain nothing from a target, and each narrowing of the
        // margin toward it cost a late frame (KWin on a UHD 620, needing 20 to 37 ms at 60 Hz).
        if (_work >= _refresh || _margin.Ticks >= _refresh)
        {
            int limit = 1 + (int)(Math.Max(_margin.Ticks, Stopwatch.Frequency / 200) / _refresh);
            while (inFlight > limit && !stop())
            {
                WaitForEvents(1);
                inFlight = InFlight(Stopwatch.GetTimestamp(), out latest);
            }

            WaitForOwnRefresh(stop);
            beforeStart();
            _frameStart = Stopwatch.GetTimestamp();
            return;
        }

        long target = NextRefresh(now + _lead);
        // The one after a refresh passed with no frame is one of the run still, and starts for the refresh after it.
        if (_passed >= target - _refresh)
        {
            latest = Math.Max(latest, _passed);
        }

        _plannedTarget = target;
        if (latest == 0)
        {
            beforeStart();
            return;
        } // nothing in flight: nothing to queue behind

        while (target <= latest)
        {
            target += _refresh;
        }

        _plannedTarget = target;

        long ticksPerMs = Stopwatch.Frequency / 1000;
        long start = target - _lead;
        long wakeApp = start - (AppMarginMs * ticksPerMs);
        bool woken = false;
        while (!stop())
        {
            now = Stopwatch.GetTimestamp();
            if (!woken && now >= wakeApp - (ticksPerMs / 2))
            {
                beforeStart();
                woken = true;
            }

            long left = (woken ? start : wakeApp) - now;
            if (woken && left < ticksPerMs)
            {
                break; // wakes up to 1 ms early, never late
            }

            WaitForEvents((int)Math.Max(0, left / ticksPerMs));
        }

        if (!woken)
        {
            beforeStart();
        }

        _frameStart = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Waits until the refresh the last frame started ahead of has passed. The count of frames in flight doesn't hold
    /// frames back where the swap doesn't wait (OpenGL ES): each commit replaces the one before it, which the
    /// compositor discards at once, and thousands a second were drawn for sixty shown.
    /// </summary>
    private void WaitForOwnRefresh(Func<bool> stop)
    {
        long now = Stopwatch.GetTimestamp();
        long next = DwmFramePacing.Target(now, Math.Max(_startedFor, _passedStart), _lastShown, _refresh);
        long start = next - _refresh;
        while (now < start && !stop())
        {
            WaitForEvents((int)Math.Max(1, (start - now) * 1000 / Stopwatch.Frequency));
            now = Stopwatch.GetTimestamp();
        }

        _startedFor = next;
    }

    /// <summary>
    /// The refresh the frame would have been for passes without one, and the next is for the one after. With nothing in
    /// flight that one started at once, so the page rendered twice together.
    /// </summary>
    public void PassFrame(long time)
    {
        if (_refresh <= 0 || _lastShown == 0)
        {
            return;
        }

        _passedStart = DwmFramePacing.Target(time, Math.Max(_startedFor, _passedStart), _lastShown, _refresh);
        _passed = DwmFramePacing.Passed(time, _work + _margin.Ticks, _lastShown, _refresh);
    }

    /// <summary>
    /// The next frame shows input, and may have the refresh let pass: held for the one after, a click on a page that
    /// changes nothing but by input came to the screen a refresh later.
    /// </summary>
    public void ForgetPassedFrame()
    {
        _passedStart = 0;
        _passed = 0;
    }

    /// <summary>
    /// Waits for the compositor to answer for the last frame, or for a refresh of a 60 Hz screen since it, while there
    /// is nothing to plan one by: no frame of the window has been shown yet, or the compositor names no refresh. Where
    /// the swap doesn't wait (OpenGL ES) frames were drawn as fast as they could be until then: 112 in the first second
    /// in a nested KWin at 60 Hz, 1,000 every second in a headless Sway. Not for the answer alone: Sway's for a
    /// window's first frame took 200 ms, and the page's next one waited behind it.
    /// </summary>
    private void WaitForAnswer(Func<bool> stop)
    {
        if (AwaitsAnswer(Stopwatch.GetTimestamp()))
        {
            HeldFrames++;
        }

        while (AwaitsAnswer(Stopwatch.GetTimestamp()) && !stop())
        {
            WaitForEvents(1);
        }
    }

    // Whether a frame submitted less than a 60 Hz refresh ago is still unanswered.
    private bool AwaitsAnswer(long now)
    {
        foreach (ref readonly Pending pending in _pending.AsSpan())
        {
            if (pending.Proxy != 0 && now - pending.Submit < Stopwatch.Frequency / 60)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Frames in flight, and the refresh the latest of them is expected at (0 with none).</summary>
    private int InFlight(long now, out long latest)
    {
        latest = 0;
        int inFlight = 0;
        for (int i = 0; i < Slots; i++)
        {
            ref Pending pending = ref _pending[i];
            if (pending.Proxy == 0 || pending.Lost)
            {
                continue;
            }

            if (pending.Submit != 0 && now - pending.Submit > Stopwatch.Frequency / 2)
            {
                // Never answered.
                pending.Lost = true;
                continue;
            }

            long expected = pending.Target;
            if (expected == 0)
            {
                long submitted = pending.Submit != 0 ? pending.Submit : now;
                expected = NextRefresh(submitted + _margin.Ticks);
            }

            latest = Math.Max(latest, expected);
            inFlight++;
        }

        if (inFlight > 0)
        {
            latest = Math.Max(latest, _lastShown + (inFlight * _refresh));
        }

        return inFlight;
    }

    private static readonly long AcquireCountsUpTo = Stopwatch.Frequency / 500; // 2 ms

    /// <summary>
    /// How long before a paced frame starts the app is woken for its paced work (a drag flush took 1.5-3 ms in the
    /// Inbox).
    /// </summary>
    public const int AppMarginMs = 3;

    /// <summary>
    /// Blocks on the display's socket for up to <paramref name="milliseconds"/> and dispatches what arrived.
    /// </summary>
    private void WaitForEvents(int milliseconds)
    {
        while (wl_display_prepare_read_queue(_display, _queue) != 0)
        {
            // The connection has ended: what is queued is never dispatched, so the queue never empties.
            if (wl_display_dispatch_queue_pending(_display, _queue) < 0)
            {
                Thread.Sleep(milliseconds);
                return;
            }
        }

        wl_display_flush(_display);
        PollFd descriptor = new()
        {
            Fd = wl_display_get_fd(_display),
            Events = 1 /* POLLIN */
        };
        if (poll(&descriptor, 1, milliseconds) > 0)
        {
            wl_display_read_events(_display);
        }
        else
        {
            wl_display_cancel_read(_display);
        }

        wl_display_dispatch_queue_pending(_display, _queue);
    }

    /// <summary>The first refresh at or after <paramref name="time"/>, from the last one shown.</summary>
    private long NextRefresh(long time)
    {
        if (time <= _lastShown)
        {
            return _lastShown;
        }

        long refreshes = (time - _lastShown + _refresh - 1) / _refresh;
        return _lastShown + (refreshes * _refresh);
    }

    /// <summary>
    /// Right after the swapchain image was acquired. The acquire counts in the frame's work up to
    /// <see cref="AcquireCountsUpTo"/> (it took 0.5-1.2 ms on NVIDIA under KWin, and leaving it out made frames
    /// late); beyond that it was waiting for an image, which the lead should not grow to cover.
    /// </summary>
    public void Acquired(long time)
    {
        if (_frameStart != 0)
        {
            _frameStart = Math.Max(_frameStart, time - AcquireCountsUpTo);
        }
    }

    /// <summary>Right before the frame is presented: asks for feedback on the surface's next commit.</summary>
    public void BeforePresent(long inputStamp, bool continuing)
    {
        Poll();
        int slot = -1;
        for (int i = 0; i < Slots; i++)
        {
            if (_pending[i].Proxy == 0)
            {
                slot = i;
                break;
            }
        }

        _submitSlot = slot;
        if (slot < 0)
        {
            return;
        }

        bool alone = true;
        for (int i = 0; i < Slots; i++)
        {
            alone &= _pending[i].Proxy == 0 || _pending[i].Lost;
        }

        WlArgument* args = stackalloc WlArgument[2]; // wp_presentation.feedback(surface, new_id)
        args[0].Pointer = _surface;
        args[1].Pointer = 0;
        nint proxy = wl_proxy_marshal_array_flags(_presentation, 1, s_feedbackInterface, 1, 0, args);
        wl_proxy_add_listener(proxy, s_feedbackListener, (_index << 8) | slot);
        _pending[slot] = new Pending
        {
            Proxy = proxy,
            Input = inputStamp,
            Continuing = continuing,
            Target = _plannedTarget,
            Margin = _margin.Ticks,
            Alone = alone,
        };
        _plannedTarget = 0;
        wl_display_flush(_display);
    }

    /// <summary>Right after the present: the submit time.</summary>
    public void AfterPresent(long submit)
    {
        if (_submitSlot >= 0)
        {
            _pending[_submitSlot].Submit = submit;
            _pending[_submitSlot].Work = submit - _frameStart;
        }

        _submitSlot = -1;
        if (_frameStart != 0 && _refresh > 0)
        {
            // The recent peak: a frame that overran it was late (KWin at 120 Hz: frames of 0.6 ms with the odd
            // 1.5-4 ms one about every second, each a repeated refresh while the estimate only moved part of the way
            // up; decaying 1/32 a frame it had dropped again by the next one).
            long work = Math.Min(submit - _frameStart, Stopwatch.Frequency / 30);
            _work = work > _work ? work : _work + ((work - _work) / 128);
        }

        _frameStart = 0;
    }

    /// <summary>Delivers feedback that has arrived, without blocking.</summary>
    public void Poll() => WaitForEvents(0);

    /// <summary>
    /// Waits up to <paramref name="milliseconds"/> for outstanding feedback (at exit, for the statistics).
    /// </summary>
    public void Drain(int milliseconds)
    {
        long end = Stopwatch.GetTimestamp() + (milliseconds * Stopwatch.Frequency / 1000);
        while (Stopwatch.GetTimestamp() < end)
        {
            bool any = false;
            for (int i = 0; i < Slots; i++)
            {
                any |= _pending[i].Proxy != 0;
            }

            if (!any)
            {
                return;
            }

            Poll();
            Thread.Sleep(2);
        }
    }

    public void Dispose()
    {
        Instances[_index] = null; // feedback still in flight is ignored (and destroyed) when it arrives
        if (_presentation != 0)
        {
            wl_proxy_destroy(_presentation);
        }

        if (_registry != 0)
        {
            wl_proxy_destroy(_registry);
        }

        if (_wrapper != 0)
        {
            wl_proxy_wrapper_destroy(_wrapper);
        }
    }
}
