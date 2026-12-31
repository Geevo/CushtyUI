using System.Diagnostics;
using CushtyUI.Diagnostics;
using CushtyUI.Platform;
using CushtyUI.Platform.AtSpi;
using CushtyUI.Platform.Cocoa;
using CushtyUI.Platform.Portal;
using CushtyUI.Platform.Uia;

namespace CushtyUI.Hosting;

/// <summary>
/// The app's thread while it runs: waits for the windows' events, has the app handle every one that is waiting, then
/// publishes what it drew once. A window's edge being dragged on Windows runs it too, from inside that drag.
/// </summary>
internal sealed class DesktopLoop : IDisposable
{
    /// <summary>How long the app runs before what it allocates is counted.</summary>
    internal const double WarmUpSeconds = 5;

    private const double DisplaySettleSeconds = 0.05;
    private const int DisplayPollMs = 20;

    private static readonly Action<DesktopWindow, PlatformEvent> PreferencesChanged = (window, platformEvent) =>
    {
        window.HadEvents = true;
        WindowEvents.Deliver(window.App, window.Ui, in platformEvent);
    };

    private readonly DesktopWindows _windows;
    private readonly DesktopWindow _main;
    private readonly SystemPreferences _preferences;
    private readonly AtSpiBridge? _atSpi;
    private readonly UiaBridge? _uia;
    private readonly CocoaAccessibilityBridge? _cocoa;
    private readonly CocoaMenuBar? _menuBar;
    private readonly ShutdownWatch? _shutdown;
    private LiveScript? _live; // a --live script, from the start of Run

    // On Wayland a window is on no display until the compositor shows it: the display is reported once the window is on
    // it (a DisplayChanged event, or shortly after the first frame if none came).
    private bool _displayPending;
    private uint _displayShown;
    private bool _inSizeLoop; // inside Windows' size loop's pump (ModalPump)

    internal DesktopLoop(
        AppBase app,
        DesktopOptions options,
        string title,
        DesktopWindows windows,
        DesktopWindow main,
        SystemPreferences preferences)
    {
        _windows = windows;
        _main = main;
        _preferences = preferences;
        _displayPending = main.Window.VideoDriver == "wayland";
        _displayShown = _displayPending ? 0 : main.Window.DisplayId;
        _shutdown = WatchesShutdown(app, options) ? ShutdownWatch.Start(title, windows.WakeAny) : null;
        if (app.SemanticTree == null)
        {
            return;
        }

        // Accessibility connects in the background; requests are answered on this thread between batches.
        WindowSemantics semantics = windows.Semantics;
        Action wake = windows.WakeAny;
        _atSpi = AtSpiBridge.Start(semantics, semantics, title, wake, frames: semantics);
        if (OperatingSystem.IsWindows())
        {
            // UI Automation, answered from each window's WM_GETOBJECT, which the window procedure hands to the bridge.
            _uia = UiaBridge.Start(semantics, semantics, windows.FrameOf, wake);
            if (_uia != null)
            {
                WindowHooks.GetObject = _uia.TryHandleGetObject;
            }
        }
        else if (OperatingSystem.IsMacOS() && DesktopPlatform.UsesCocoa)
        {
            // NSAccessibility, answered from each window's view as AppKit asks, on this thread.
            _cocoa = CocoaAccessibilityBridge.Start(windows, wake);
            _menuBar = CocoaMenuBar.Start(windows, wake);
        }
    }

    /// <summary>Whether the main window's display isn't known yet, and is printed once it is.</summary>
    internal bool DisplayPending => _displayPending;

    /// <summary>Whether a <c>--live</c> script ran and failed.</summary>
    internal bool ScriptFailed => _live?.Failed == true;

    /// <summary>
    /// What this thread and the whole process allocated once warm, the whole loop's: the frame and update counters
    /// miss whatever runs between them. Null for a session too short to have warmed up.
    /// </summary>
    internal (long Thread, long Process)? Allocated { get; private set; }

    // The shutdown watch goes last: it holds the computer on until what the app is saving is saved.
    public void Dispose()
    {
        DisposeBridges();
        _shutdown?.Dispose();
    }

    /// <summary>Lets screen readers go, before the windows they read do.</summary>
    internal void DisposeBridges()
    {
        if (_bridgesDisposed)
        {
            return;
        }

        _bridgesDisposed = true;
        _uia?.Dispose();
        _atSpi?.Dispose();
        if (OperatingSystem.IsMacOS())
        {
            _cocoa?.Dispose();
        }
    }

    private bool _bridgesDisposed;

    /// <summary>Runs until the app quits or a window can't draw.</summary>
    internal void Run()
    {
        if (OperatingSystem.IsWindows())
        {
            FollowSizeLoop();
        }
        else if (DesktopPlatform.UsesCocoa)
        {
            // AppKit holds the thread while a window's edge is dragged, as Windows does, but resizes it itself.
            WindowHooks.ModalPump = PumpInSizeLoop;
        }

        _live = DevTools.IsEnabled ? LiveScript.FromCommandLine()?.Bind(_main.App, _main.Render) : null;
        UiContext ui = _main.Ui;
        double warmAt = ui.Now + WarmUpSeconds;
        long threadBase = -1;
        long processBase = 0;
        while (!ui.QuitRequested && _windows.RenderError == null)
        {
            if (threadBase < 0 && ui.Now >= warmAt)
            {
                threadBase = GC.GetAllocatedBytesForCurrentThread();
                processBase = GC.GetTotalAllocatedBytes(precise: true);
            }

            int timeout = NextTimeoutMs();
            _windows.IsWaiting = true;
            bool got = DesktopPlatform.WaitAny(out PlatformEvent platformEvent, timeout);
            _windows.IsWaiting = false;
            if (ResizeTrace.Enabled && got && platformEvent.Kind == PlatformEventKind.Resized)
            {
                ResizeTrace.Log("main", "woke with a resize");
            }

            Batch(got, platformEvent);
        }

        WindowHooks.GetObject = null;
        WindowHooks.ModalPump = null;
        WindowHooks.ModalSizing = null;
        WindowHooks.MenuPump = null;
        if (threadBase >= 0)
        {
            Allocated = (
                GC.GetAllocatedBytesForCurrentThread() - threadBase,
                GC.GetTotalAllocatedBytes(precise: true) - processBase);
        }
    }

    // How long to wait for an event: until a window's next timer or a script's next step, -1 for as long as it takes.
    private int NextTimeoutMs()
    {
        int timeout = _windows.TimeoutMs();
        if (_live != null)
        {
            timeout = Sooner(timeout, _live.TimeoutMs(_main.Ui.Now));
        }

        if (!_displayPending)
        {
            return timeout;
        }

        double shown = _main.Render.FirstPresentTime;
        if (!double.IsNaN(shown) && _main.Ui.Now - shown >= DisplaySettleSeconds)
        {
            PrintDisplay();
            return timeout;
        }

        return Sooner(timeout, DisplayPollMs);
    }

    private static int Sooner(int timeout, int other)
    {
        if (timeout < 0 || other < 0)
        {
            return Math.Max(timeout, other);
        }

        return Math.Min(timeout, other);
    }

    // Prints the display line unless it was already printed for this display: the fallback can run before the event.
    private void PrintDisplay()
    {
        _displayPending = false;
        IPlatformWindow window = _main.Window;
        uint id = window.DisplayId;
        if (id == _displayShown)
        {
            return;
        }

        _displayShown = id;
        Console.WriteLine($"[cushtyui] display {window.DisplayName}, {window.RefreshRate:F2} Hz");
    }

    // One batch: every pending event of every window handled, then published once. Run calls it, and so does a size
    // loop of Windows' own (FollowSizeLoop), which holds the thread while a window's edge is dragged. poll false
    // handles just the one event, leaving the queue, whose events may describe a size the window no longer has.
    private void Batch(bool got, PlatformEvent platformEvent, bool poll = true)
    {
        using CocoaPool pool = DesktopPlatform.OpenPool(); // a web page the batch closes goes at its end
        while (got)
        {
            Handle(in platformEvent);
            if (_main.Ui.QuitRequested)
            {
                break;
            }

            got = poll && DesktopPlatform.PollAny(out platformEvent);
        }

        _windows.DeliverDialogs();
        DeliverPreferences();
        if (_shutdown?.TakeShutdown() == true)
        {
            AskBeforeShutdown();
        }

        _live?.Step(_main.Ui);
        DeliverPosted();
        _windows.Unfinished.Run();
        _atSpi?.Pump();
        _uia?.Pump();
        if (OperatingSystem.IsMacOS())
        {
            _cocoa?.Pump();
            _menuBar?.Pump();
        }

        _windows.Tray?.Pump();

        Publish();
        _windows.ApplyPending();
        _atSpi?.AfterCommit();
        _uia?.AfterCommit();
        if (OperatingSystem.IsMacOS())
        {
            _cocoa?.AfterCommit();
            _menuBar?.AfterCommit();
        }

        _windows.Tray?.AfterCommit();

        if (ResizeTrace.Enabled && got)
        {
            ResizeTrace.Log("main", "committed");
        }
    }

    private void Handle(in PlatformEvent platformEvent)
    {
        if (platformEvent.Kind == PlatformEventKind.SystemThemeChanged)
        {
            // Not a window's event: every window hears it.
            List<DesktopWindow> open = _windows.Open;
            for (int i = 0; i < open.Count; i++)
            {
                open[i].HadEvents = true;
                open[i].Ui.SystemAccent = _preferences.Accent; // a change of accent comes as this too
                WindowEvents.Deliver(open[i].App, open[i].Ui, in platformEvent);
            }

            return;
        }

        DesktopWindow? target = platformEvent.WindowId == 0 ? Primary : _windows.Find(platformEvent.WindowId);
        if (target != null)
        {
            HandleFor(target, in platformEvent);
        }
    }

    /// <summary>
    /// Whether to watch the computer shutting down for <paramref name="app"/>: when it can act on it, its
    /// <c>OnCloseRequested</c> its own or <see cref="DesktopOptions.WatchShutdown"/> set; otherwise no thread and no
    /// bus connection are made for it.
    /// </summary>
    internal static bool WatchesShutdown(AppBase app, DesktopOptions options) =>
        options.WatchShutdown || app.AnswersClose;

    // The window events for no window in particular go to: the main one, or the first still open once it has closed
    // (DesktopOptions.QuitWhenLastWindowCloses).
    private DesktopWindow? Primary => _main.Handle.IsOpen ? _main : _windows.Open.FirstOrDefault();

    private void HandleFor(DesktopWindow target, in PlatformEvent platformEvent)
    {
        target.HadEvents = true;
        bool focusChanged = platformEvent.Kind is PlatformEventKind.Activated or PlatformEventKind.Deactivated;
        if (platformEvent.Kind == PlatformEventKind.PresentationChanged)
        {
            target.Render.AcknowledgePresentationChanged();
        }
        else if (platformEvent.Kind == PlatformEventKind.DisplayChanged)
        {
            target.Render.DisplayRate = target.Window.RefreshRate;
            if (target == _main)
            {
                PrintDisplay();
            }
        }
        else if (focusChanged)
        {
            target.Handle.IsActive = platformEvent.Kind == PlatformEventKind.Activated;
            target.Handle.Origin = target.Window.Position;
        }

        // In Windows' size loop the frame of a size is shown before the window has it (FollowSizeLoop), so the window's
        // own word of that size has nothing left to do: laying the page out again and drawing another frame held the
        // next size's frame back by 3 ms of each step.
        bool shown = _inSizeLoop && ShownAlready(in platformEvent, target.Render.PresentedPixelSize);
        if (!shown)
        {
            WindowEvents.Deliver(target.App, target.Ui, in platformEvent);
        }

        if (platformEvent.Kind == PlatformEventKind.Activated)
        {
            _preferences.Refresh(); // Windows: no message says its settings changed
            if (OperatingSystem.IsMacOS())
            {
                _preferences.ReadMac(); // nor a Mac's Reduce motion
            }
        }
    }

    private void DeliverPreferences()
    {
        List<DesktopWindow> open = _windows.Open;
        _preferences.ApplyChanges(open, PreferencesChanged);
        for (int i = 0; i < open.Count; i++)
        {
            // A window on the CPU, from its start or after repeated device losses, has its motion off.
            DesktopWindow window = open[i];
            if (window.Render.IsSoftware != window.Ui.SoftwareRendering)
            {
                window.Ui.SoftwareRendering = window.Render.IsSoftware;
                var changed = new PlatformEvent { Kind = PlatformEventKind.SystemPreferencesChanged };
                PreferencesChanged(window, changed);
            }
        }
    }

    private void DeliverPosted()
    {
        UiContext main = _main.Ui;
        List<DesktopWindow> open = _windows.Open;
        for (int i = 0; i < open.Count && !main.QuitRequested; i++)
        {
            DesktopWindow window = open[i];
            while (!main.QuitRequested && window.Ui.TryTakePostedEvent(out PlatformEvent posted))
            {
                WindowEvents.Deliver(window.App, window.Ui, in posted);
            }
        }
    }

    // The computer is shutting down: every window's app is asked now, on this thread, and logind let go once all have
    // answered (each saving what it must first).
    private void AskBeforeShutdown()
    {
        var shutdown = new PlatformEvent
        {
            Kind = PlatformEventKind.CloseRequested,
            CloseReason = CloseReason.Shutdown,
        };
        DesktopWindow[] open = [.. _windows.Open];
        foreach (DesktopWindow window in open)
        {
            window.HadEvents = true;
            WindowEvents.Deliver(window.App, window.Ui, in shutdown);
        }

        _shutdown!.Answered();
    }

    // Every window's timers, its render if it needs one, and what it drew sent to its render thread. A command that
    // changed the app's language or fonts as a window's work ran (one posted, or awaited) is shown by the windows
    // before it too.
    private void Publish()
    {
        (int language, int fonts) = (AppLanguage.Version, AppFonts.Version);
        PublishEach();
        if (language != AppLanguage.Version || fonts != AppFonts.Version)
        {
            PublishEach();
        }
    }

    private void PublishEach()
    {
        List<DesktopWindow> open = _windows.Open;
        for (int i = 0; i < open.Count; i++)
        {
            DesktopWindow window = open[i];
            window.Handle.CanDrawSeeThrough = window.Render.CanBeTransparent;
            if (window.HadEvents && !_main.Ui.QuitRequested)
            {
                // What changed about the window in this batch (its state, size, screen, scale), told once.
                WindowEvents.TellChanges(window.App, window.Ui);
            }

            if (!_main.Ui.QuitRequested)
            {
                window.App.OnEventsHandled(window.Ui);
            }

            if (window.Ui.Now >= window.App.NextTimer(window.Ui))
            {
                window.App.OnTimer(window.Ui);
            }

            window.Ui.RestIfDue(window.App);
            WindowEvents.FollowBlur(window.App, window.Ui);

            // The main window publishes every batch (as it always has); others only when they have something.
            if (window == _main || window.HadEvents || window.Ui.HasUncommitted)
            {
                window.Ui.Commit();
            }

            // After the batch that had the size it came up with, so its first frame isn't of the size before.
            if (window.Window.IsShown)
            {
                window.Render.Shown();
                if (window.DrawsAfterBatch)
                {
                    window.DrawsAfterBatch = false;
                    window.Render.ResumeDrawing();
                }
            }

            window.HadEvents = false;
        }
    }

    // Windows resizes a window as soon as its size loop has been told, and until a frame of the new size arrives it
    // shows the last one stretched to it, which looks like the whole window slightly resizing and lagging behind the
    // edge (about 8 ms of every step, the same in every present mode). So the loop is told here first, with the size
    // the window is about to have, and the frame at that size is presented before the window gets it.
    private void FollowSizeLoop()
    {
        WindowHooks.ModalPump = PumpInSizeLoop;
        WindowHooks.ModalSizing = DrawAheadOfSize;
        WindowHooks.MenuPump = PumpInMenu;
    }

    private bool PumpInMenu()
    {
        if (_main.Ui.QuitRequested || _windows.RenderError != null)
        {
            return false;
        }

        bool waiting = _windows.IsWaiting; // as in the size loop
        _windows.IsWaiting = false;
        bool got = DesktopPlatform.PollAny(out PlatformEvent pending);
        Batch(got, pending);
        _windows.IsWaiting = waiting;
        return !_main.Ui.QuitRequested;
    }

    private void PumpInSizeLoop(uint id)
    {
        if (_main.Ui.QuitRequested || !DesktopPlatform.PollAny(out PlatformEvent pending))
        {
            return;
        }

        _inSizeLoop = true;
        bool waiting = _windows.IsWaiting; // the wait this is called from goes on after the batch
        _windows.IsWaiting = false;
        Batch(true, pending);
        _windows.IsWaiting = waiting;
        _inSizeLoop = false;
        DesktopWindow target = _windows.Find(id) ?? _main;
        (int width, int height) = target.Window.PixelSize;
        int inset = target.Window.Inset;
        WaitForPresent(target, width + (2 * inset), height + (2 * inset));
    }

    private void DrawAheadOfSize(uint id, int width, int height)
    {
        if (_main.Ui.QuitRequested || width <= 0 || height <= 0)
        {
            return;
        }

        DesktopWindow target = _windows.Find(id) ?? _main;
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
    }

    private static void WaitForPresent(DesktopWindow target, int pixelWidth, int pixelHeight, uint moveId = 0)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        long until = start + (Stopwatch.Frequency / 25); // 40 ms: never hold the window longer than that
        while (target.Render.PresentedPixelSize != (pixelWidth, pixelHeight) && Stopwatch.GetTimestamp() < until)
        {
            if (moveId != 0 && target.Render.FrameWaitingForMove)
            {
                // The frame of the new size is drawn: the window takes that size now, and the frame follows it.
                DesktopPlatform.MoveToSizing(moveId);
                target.Render.Moved();
                if (ResizeTrace.Enabled)
                {
                    ResizeTrace.Log("main", $"moved the window to {pixelWidth}x{pixelHeight}");
                }
            }

            double left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), until).TotalMilliseconds;
            target.Render.WaitForSizeStep((int)Math.Clamp(Math.Ceiling(left), 0, 40));
        }

        target.Render.EndHold();
        if (ResizeTrace.Enabled)
        {
            double waited = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            string size = $"{pixelWidth}x{pixelHeight}";
            ResizeTrace.Log(
                "main", $"waited {waited:F1} ms for {size}, presented {target.Render.PresentedPixelSize}");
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
}
