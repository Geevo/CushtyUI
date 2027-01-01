using System.Diagnostics;
using System.Runtime.InteropServices;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;

namespace CushtyUI.Platform.Pacing;

/// <summary>
/// Frame pacing on Windows, from DWM's composition timing (<c>DwmGetCompositionTimingInfo</c>: the time of a vertical
/// blank and the refresh period, on the QPC clock <see cref="Stopwatch"/> reads).
/// <para>
/// Under FIFO the render thread's acquire returns just after a flip, so a frame of an animation samples its state at
/// the start of a refresh and is shown at the next one, a whole refresh later (16.7 ms at 60 Hz, 4.2 at 240 Hz) for
/// about a millisecond of work. A frame that starts <c>lead</c> before the refresh that will show it, its own work
/// (the recent peak of acquire to submit) plus a margin DWM needs to take it, samples its state that much nearer the
/// moment it is seen: <see cref="Pace"/>. Only frames that continue an animation, drag, burst of typing or page
/// rendering every frame are paced; the first one after idle starts at once. A margin that proved too small (DWM
/// missed a frame) grows by a quarter of a millisecond and narrows again after 2 s without one. While frames take a
/// refresh or more, they start at once, as under FIFO. <c>CUSHTY_PACING=fifo</c> turns it off
/// (<see cref="PacingSetting"/>); the statistics are measured regardless.
/// </para>
/// DWM's timing is the compositor's, which on a mixed-refresh setup is the primary monitor's, as DWM refuses a window
/// handle. Measured, at 60 Hz a frame's state is 2.7 ms old when shown against FIFO's 15.8, and at 240 Hz 2.2 against
/// 3.9, with nothing missed by DWM.
/// Allocation-free after creation.
/// </summary>
internal sealed unsafe partial class DwmFramePacing : IFramePacer, IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)] // dwmapi.h packs it: sizeof is 292, not 320
    private struct TimingInfo // DWM_TIMING_INFO
    {
        public uint Size;
        public uint RateRefreshNumerator, RateRefreshDenominator;
        public ulong QpcRefreshPeriod;
        public uint RateComposeNumerator, RateComposeDenominator;
        public ulong QpcVBlank;
        public ulong CRefresh;
        public uint CDXRefresh;
        public ulong QpcCompose;
        public ulong CFrame;
        public uint CDXPresent;
        public ulong CRefreshFrame;
        public ulong CFrameSubmitted;
        public uint CDXPresentSubmitted;
        public ulong CFrameConfirmed;
        public uint CDXPresentConfirmed;
        public ulong CRefreshConfirmed;
        public uint CDXRefreshConfirmed;
        public ulong CFramesLate;
        public uint CFramesOutstanding;
        public ulong CFrameDisplayed;
        public ulong QpcFrameDisplayed;
        public ulong CRefreshFrameDisplayed;
        public ulong CFrameComplete;
        public ulong QpcFrameComplete;
        public ulong CFramePending;
        public ulong QpcFramePending;
        public ulong CFramesDisplayed;
        public ulong CFramesComplete;
        public ulong CFramesPending;
        public ulong CFramesAvailable;
        public ulong CFramesDropped;
        public ulong CFramesMissed;
        public ulong CRefreshNextDisplayed;
        public ulong CRefreshNextPresented;
        public ulong CRefreshesDisplayed;
        public ulong CRefreshesPresented;
        public ulong CRefreshStarted;
        public ulong CPixelsReceived;
        public ulong CPixelsDrawn;
        public ulong CBuffersEmpty;
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmGetCompositionTimingInfo(nint window, TimingInfo* info);
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();
    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerEx(nint attributes, string? name, uint flags, uint access);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(
        nint timer,
        long* due,
        int period,
        nint routine,
        nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint ms);
    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForMultipleObjects(
        uint count, nint* handles, [MarshalAs(UnmanagedType.Bool)] bool all, uint ms);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    private bool _global;               // DWM's timing for the compositor, not this window's
    private const uint CreateWaitableTimerHighResolution = 2;
    private const uint TimerAllAccess = 0x1F0003;

    private readonly nint _window;
    private readonly nint _timer;        // a high-resolution waitable timer: Sleep(1) can take 15 ms
    private readonly long _frequency = Stopwatch.Frequency;
    private RefreshBeat _beat;
    private long _vblank;                // a refresh's time, ticks
    private long _period;                // ticks (0 = unknown)
    private long _lastMissed;            // DWM's missed-frame count when last read
    private bool _lastContinuing;
    private long _lastSubmit;
    private long _lastShown;             // the refresh the last frame presented was made for (0 = none yet)
    private long _aimed;                 // the refresh the paced frame being made is for (0 = one that isn't paced)
    private long _frameStart;            // when the frame being made started
    private long _sampled;               // when its state was sampled: right after the swapchain image was acquired
    private long _beforePresent;         // when Present was called
    private long _work;                  // upper estimate of a frame's start to its submit
    private long _margin;                // what DWM needs after our submit: grows with missed frames
    private long _lastLate;              // when DWM last missed a frame (the margin narrows after 2 s without one)

    /// <summary>
    /// The frame's state sampled (right after its acquire) to the refresh that shows it (the first at least 0.5 ms
    /// after the submit), ms: how old the state is when seen.
    /// </summary>
    public SampleWindow SampleToRefreshMs { get; } = new();
    /// <summary>Submit to the refresh that shows it, ms.</summary>
    public SampleWindow SubmitToRefreshMs { get; } = new();
    /// <summary>
    /// Frames paced; frames that continued something; frames DWM reported missing since the statistics began.
    /// </summary>
    public long PacedFrames, ContinuingFrames, MissedFrames;
    private long _missedBase;

    public double LeadMs => (_work + _margin) * 1000.0 / _frequency;
    public double WorkMs => _work * 1000.0 / _frequency;
    public double MarginMs => _margin * 1000.0 / _frequency;
    public double RefreshMs => _period * 1000.0 / _frequency;

    private DwmFramePacing(nint window, nint timer)
    {
        _window = window;
        _timer = timer;
        _margin = _frequency * 3 / 2000; // 1.5 ms to start with
    }

    /// <summary>Null where DWM's timing isn't there (not Windows, not a window of ours, or an old Windows).</summary>
    public static DwmFramePacing? TryCreate(NativeSurface surface)
    {
        if (!OperatingSystem.IsWindows() || surface.Kind != NativeSurfaceKind.Win32 || surface.Window == 0)
        {
            return null;
        }

        try
        {
            nint timer = CreateWaitableTimerEx(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
            if (sizeof(TimingInfo) != 292)
            {
                return null; // DWM checks the size it is given
            }

            var pacer = new DwmFramePacing(surface.Window, timer);
            return pacer.Refresh() ? pacer : null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// <summary>Returns when DWM has next composed (<c>DwmFlush</c>): a refresh at most.</summary>
    public void WaitForComposition() => _ = DwmFlush();

    public void Reset()
    {
        SampleToRefreshMs.Clear();
        SubmitToRefreshMs.Clear();
        PacedFrames = ContinuingFrames = 0;
        _missedBase = _lastMissed;
        MissedFrames = 0;
    }

    /// <inheritdoc/>
    public void DisplayChanged() => _beat.DisplayChanged();

    // Reads DWM's timing: a refresh's time and the period. False if it can't be had.
    private bool Refresh()
    {
        TimingInfo info = default;
        info.Size = (uint)sizeof(TimingInfo);
        int result = DwmGetCompositionTimingInfo(_global ? 0 : _window, &info);
        if (result == unchecked((int)0x80070057) && !_global)
        {
            // Not for this window (DWM answers E_INVALIDARG: it wants a window it has present parameters for): the
            // compositor's own timing has the refresh, which is what pacing needs. Its missed-frame count is every
            // window's.
            _global = true;
            info = default;
            info.Size = (uint)sizeof(TimingInfo);
            result = DwmGetCompositionTimingInfo(0, &info);
        }

        if (result != 0 || info.QpcRefreshPeriod == 0)
        {
            return false;
        }

        _beat.Hear((long)info.QpcVBlank, (long)info.QpcRefreshPeriod);
        _period = _beat.Period;
        _vblank = _beat.Time;
        long missed = (long)info.CFramesMissed;
        if (missed > _lastMissed && !_global)
        {
            _lastLate = Stopwatch.GetTimestamp();
            _margin = Math.Min(_margin + (_frequency / 4000), _frequency / 20); // +0.25 ms, to 50 ms
        }

        _lastMissed = missed;
        MissedFrames = Math.Max(0, missed - _missedBase);
        return true;
    }

    /// <summary>The first refresh at or after <paramref name="time"/>.</summary>
    private static long NextRefresh(long time, long vblank, long period)
    {
        // Before the reference: step back to the first at or after the time.
        long periods = time >= vblank
            ? (time - vblank + period - 1) / period
            : -((vblank - time) / period);
        return vblank + (periods * period);
    }

    public void Poll()
    {
    }

    /// <summary>
    /// The refresh a frame that can be ready by <paramref name="ready"/> is made for: the first at or after it, but
    /// never one a frame was already presented for (<paramref name="lastShown"/>, 0 for none). Presented without
    /// waiting for a blank, a second frame for the same refresh would only replace the first, unseen.
    /// </summary>
    internal static long Target(long ready, long lastShown, long vblank, long period)
    {
        long first = NextRefresh(ready, vblank, period);
        // Each is worked out from the vertical blank DWM gave when it was, and the same refresh comes out a few ticks
        // apart from two of them: within half a refresh is the same one.
        return lastShown != 0 && first < lastShown + (period / 2) ? lastShown + period : first;
    }

    /// <summary>
    /// The refresh a frame presented at <paramref name="now"/> is taken to be shown at. One made for a refresh
    /// (<paramref name="aimed"/>, 0 for none) keeps it while it's still to come: woken a little late it has less than
    /// the margin left, and is shown there all the same. Booked for the one after, it left the next frame to skip a
    /// refresh. Any other frame is booked for the first the margin after it, as frames are aimed.
    /// </summary>
    internal static long Booked(long aimed, long now, long margin, long vblank, long period)
    {
        // The refresh nearest the one aimed at, by DWM's latest reading: a run aimed each from the last would drift.
        long from = aimed > now ? aimed - (period / 2) : now + margin;
        return NextRefresh(from, vblank, period);
    }

    /// <summary>
    /// Whether a run's frames each fit in a refresh: a frame's own work, and what the app took since the last present
    /// to have this one ready (nothing for an animation, a render for a page rendering every frame). Such a frame
    /// waits for its place before the refresh even when the last one's has just gone by: started at once, it came a
    /// few milliseconds after the last and the next nearly two refreshes later. One that doesn't fit starts at once,
    /// as waiting would cost it every other refresh.
    /// </summary>
    internal static bool KeepsUp(long work, long sinceLastPresent, long period) => work + sinceLastPresent < period;

    // the app thread's paced work, run once, just before a paced frame samples its state
    private Action? _beforeStart;
    private bool _paceThisFrame;

    /// <summary>
    /// Before the acquire, only the choice is made; a frame paced waits in <see cref="Acquired"/>, with the image
    /// held. A frame of a continuing animation is paced, and so is one that would otherwise be ready for a refresh a
    /// frame was already presented for: the frames are presented without waiting for a blank, and that one would
    /// only replace the other, unseen.
    /// </summary>
    public void Pace(Func<bool> stop, Action beforeStart)
    {
        long now = Stopwatch.GetTimestamp();
        _frameStart = now;
        _aimed = 0;
        _paceThisFrame = false;
        if (!Refresh())
        {
            beforeStart();
            return;
        }
        // The margin narrows 0.25 ms for each 2 s without a missed frame.
        if (_margin > _frequency * 3 / 2000 && now - _lastLate > 2 * _frequency)
        {
            _margin -= _frequency / 4000;
            _lastLate = now;
        }

        // The last frame's refresh is still to come: this one, however quick, would only take its place. It waits,
        // however long frames take.
        bool taken = now < LastTaken;
        long lastFrame = Math.Max(_lastSubmit, _passedAt);
        bool keepsUp = _lastContinuing && KeepsUp(_work, now - lastFrame, _period);
        if (PacingSetting.PacingDisabled || (!keepsUp && !taken))
        {
            beforeStart();
            return;
        }

        _beforeStart = beforeStart;
        _paceThisFrame = true;
        PacedFrames++;
    }

    /// <summary>
    /// How long before a paced frame samples its state the app is woken for its paced work (as on Linux).
    /// </summary>
    public const int AppMarginMs = 3;

    // Sleeps until about 'ticks' have passed, on the high-resolution timer, in steps of at most a millisecond so that
    // the caller's stop() is looked at; spins for the last of it.
    private void Sleep(long ticks)
    {
        long millisecond = _frequency / 1000;
        if (ticks <= 0)
        {
            return;
        }

        if (ticks < millisecond / 4 || _timer == 0)
        {
            Thread.SpinWait(20);
            return;
        }

        long due = -Math.Min(ticks, millisecond) * 10_000_000L / _frequency; // relative, in 100 ns
        if (SetWaitableTimer(_timer, &due, 0, 0, 0, false))
        {
            WaitForSingleObject(_timer, 5);
        }
    }

    /// <summary>
    /// As the interface says, on the high-resolution timer when it's soon. A page rendering every frame is told of a
    /// refresh that had nothing new by this wait: by the whole millisecond it would hear of it late, and its next
    /// frame would come early.
    /// </summary>
    public void WaitFor(WaitHandle work, double seconds)
    {
        const double Soon = 0.05;
        const double UnitsASecond = 10_000_000; // the timer's, of 100 ns; negative counts from now
        long due = -(long)(seconds * UnitsASecond);
        if (seconds > Soon || due >= 0 || _timer == 0 || !SetWaitableTimer(_timer, &due, 0, 0, 0, false))
        {
            IFramePacer.WaitInMilliseconds(work, seconds);
            return;
        }

        nint* either = stackalloc nint[2] { work.SafeWaitHandle.DangerousGetHandle(), _timer };
        WaitForMultipleObjects(2, either, all: false, uint.MaxValue);
    }

    /// <summary>
    /// Right after the swapchain image was acquired, at a flip. A paced frame now waits, holding the image, until
    /// <c>lead</c> (its own work and the margin) before the refresh it can make, then samples its state: the state is
    /// that much old when seen, instead of a whole refresh as when it is sampled at the flip and shown at the next.
    /// </summary>
    public void Acquired(long time)
    {
        if (!_paceThisFrame)
        {
            // The acquire counts in the frame's work up to 2 ms; beyond that it was waiting for an image.
            if (_frameStart != 0)
            {
                _frameStart = Math.Max(_frameStart, time - (_frequency / 500));
            }

            _sampled = time;
            return;
        }

        _paceThisFrame = false;
        long lead = _work + _margin;
        long now = time;
        long target = Target(now + lead, LastTaken, _vblank, _period);
        _aimed = target;
        long millisecond = _frequency / 1000;
        // Never before the last frame's refresh, which a frame quicker than its lead would otherwise beat to it.
        long start = Math.Max(target - lead, LastTaken);
        long wakeApp = start - (AppMarginMs * millisecond);
        bool woken = false;
        while (true)
        {
            now = Stopwatch.GetTimestamp();
            if (!woken && now >= wakeApp - (millisecond / 2))
            {
                _beforeStart!();
                woken = true;
            }

            long left = (woken ? start : wakeApp) - now;
            if (left < millisecond / 2 && woken)
            {
                break; // wakes up to half a millisecond early, never late
            }

            if (now - time > 2 * _period)
            {
                break; // never hold the image for more than two refreshes
            }

            Sleep(left - (millisecond / 2));
        }

        if (!woken)
        {
            _beforeStart!();
        }

        _frameStart = _sampled = Stopwatch.GetTimestamp();
    }

    // What a frame cost, and when it will be seen, are read from just before the present: under FIFO it blocks until
    // the refresh, and after it returns the frame looked a refresh older and 8 ms more work than it was.
    public void BeforePresent(long inputStamp, bool continuing)
    {
        _lastContinuing = continuing;
        if (continuing)
        {
            ContinuingFrames++;
        }

        long now = Stopwatch.GetTimestamp();
        _beforePresent = now;
        if (_frameStart != 0 && _period > 0)
        {
            // The recent peak: a frame that overran it was late.
            long work = Math.Min(now - _frameStart, _frequency / 30);
            _work = work > _work ? work : _work + ((work - _work) / 128);
            long shown = Booked(_aimed, now, _margin, _vblank, _period);
            _lastShown = shown;
            SampleToRefreshMs.Add((shown - (_sampled != 0 ? _sampled : _frameStart)) * 1000.0 / _frequency);
            SubmitToRefreshMs.Add((shown - now) * 1000.0 / _frequency);
        }
    }

    public void AfterPresent(long submit)
    {
        _lastSubmit = submit;
        _frameStart = 0;
        _sampled = 0;
    }

    /// <summary>
    /// The refresh the frame would have been for passes without one, and the next is for the one after, still one of
    /// the run. Taken for the first after a rest it started at once, so the page rendered twice together and then
    /// waited nearly two refreshes.
    /// </summary>
    public void PassFrame(long time)
    {
        if (_period > 0)
        {
            _passedAt = time;
            _passed = Passed(time, _work + _margin, _vblank, _period);
        }
    }

    /// <summary>
    /// The next frame shows input, and may have the refresh let pass: held for the one after, a click on a page that
    /// changes nothing but by input came to the screen a refresh later.
    /// </summary>
    public void ForgetPassedFrame()
    {
        _passedAt = 0;
        _passed = 0;
    }

    // When a page was last told to render after a render that changed nothing, and the refresh that let pass (0: none).
    private long _passedAt;
    private long _passed;

    // The latest refresh that is spoken for: the last frame's, or one let pass since.
    private long LastTaken => Math.Max(_lastShown, _passed);

    /// <summary>
    /// The refresh a page told to render at <paramref name="time"/> passes: the one nearest what a frame started then
    /// could make, as the page is told when a frame would start.
    /// </summary>
    internal static long Passed(long time, long lead, long vblank, long period) =>
        NextRefresh(time + lead - (period / 2), vblank, period);

    public void Dispose()
    {
        if (_timer != 0)
        {
            CloseHandle(_timer);
        }
    }
}
