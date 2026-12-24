using System.Diagnostics;
using System.Runtime.InteropServices;
using static CushtyUI.Platform.Android.AndroidNative;

namespace CushtyUI.Platform.Android;

/// <summary>
/// An app in Android's NativeActivity: the library's <c>ANativeActivity_onCreate</c> hands the activity here, and the
/// app runs on a thread of its own, as on a desktop's main thread, with the activity's window and its keys. The
/// framework calls back on its own thread: what it says is queued for the app's thread, which waits on a looper the
/// input queue and those calls wake. The app lives as long as its activity: while another app is in front (Home, or one
/// it opened) it has no window and draws nothing, and it goes on where it was when the next window comes. When the app
/// quits (Back out of it) the activity is finished, and with the activity the process ends.
/// </summary>
public static unsafe class AndroidActivity
{
    // The looper's id for the input queue's events.
    private const int InputIdent = 1;
    private const int MostQueued = 256;
    private const int StackBytes = 16 * 1024 * 1024;

    // A window going away waits this long for the drawing into it to stop, and the activity for the app to close.
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(3);

    private static readonly Lock Gate = new();
    private static readonly Queue<PlatformEvent> Pending = new(MostQueued);
    private static readonly ManualResetEventSlim WindowReady = new();
    private static NativeActivity* s_activity;
    private static Thread? s_app;
    private static nint s_looper, s_queue, s_window;
    private static int s_width, s_height;
    private static Func<TimeSpan, bool>? s_stopDrawing;
    private static Action<NativeSurface>? s_startDrawing;

    /// <summary>Whether the app runs in an activity, which then has the windows.</summary>
    public static bool Running => s_activity != null;

    /// <summary>The display's density over Android's 160 dpi: 2 on a TV's 1080p at 320.</summary>
    public static float Scale { get; private set; } = 1;

    /// <summary>The system's light or dark mode, as the activity started.</summary>
    public static SystemTheme Theme { get; private set; }

    /// <summary>The activity's window as something to draw into; its window is 0 while it has none.</summary>
    internal static NativeSurface Surface => new(NativeSurfaceKind.Android, 0, s_window);

    internal static (int Width, int Height) WindowSize => (s_width, s_height);

    /// <summary>
    /// Takes the activity the framework made, from the library's <c>ANativeActivity_onCreate</c>, and starts
    /// <paramref name="main"/> on the app's thread: it opens its window (which waits for the activity's) and returns
    /// its exit code when the app quits. Console output goes to the log (logcat), under <paramref name="tag"/>.
    /// </summary>
    public static void Start(nint activity, Func<int> main, string tag = "CushtyUI")
    {
        if (s_activity != null)
        {
            return;
        }

        s_activity = (NativeActivity*)activity;
        Jni.Start(s_activity->Vm, s_activity->Clazz);
        var log = new LogWriter(tag);
        Console.SetOut(log);
        Console.SetError(log);
        ReadConfiguration();
        Callbacks* callbacks = s_activity->Callbacks;
        callbacks->OnDestroy = &OnDestroy;
        callbacks->OnWindowFocusChanged = &OnWindowFocusChanged;
        callbacks->OnNativeWindowCreated = &OnWindowCreated;
        callbacks->OnNativeWindowResized = &OnWindowResized;
        callbacks->OnNativeWindowRedrawNeeded = &OnWindowRedrawNeeded;
        callbacks->OnNativeWindowDestroyed = &OnWindowDestroyed;
        callbacks->OnInputQueueCreated = &OnInputQueueCreated;
        callbacks->OnInputQueueDestroyed = &OnInputQueueDestroyed;
        s_app = new Thread(() => RunApp(main), StackBytes) { Name = "CushtyUI main" };
        s_app.Start();
    }

    private static void ReadConfiguration()
    {
        nint configuration = AConfiguration_new();
        AConfiguration_fromAssetManager(configuration, s_activity->AssetManager);
        int density = AConfiguration_getDensity(configuration);
        Scale = density > 0 ? density / 160f : 1;
        Theme = AConfiguration_getUiModeNight(configuration) == UiModeNightYes
            ? SystemTheme.Dark
            : SystemTheme.Light;
        AConfiguration_delete(configuration);
    }

    private static void RunApp(Func<int> main)
    {
        lock (Gate)
        {
            s_looper = ALooper_prepare(LooperPrepareAllowNonCallbacks);
            if (s_queue != 0)
            {
                AInputQueue_attachLooper(s_queue, s_looper, InputIdent, 0, 0);
            }
        }

        try
        {
            if (AndroidSystem.LinkToCheck() is { } link)
            {
                AndroidSystem.OpenUrl(link, start: false);
            }

            int exit = main();
            Console.Error.WriteLine($"[cushtyui] the app ended ({exit})");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[cushtyui] the app failed: " + error);
        }

        LeaveLooper();
        ANativeActivity_finish(s_activity);
    }

    // The looper goes with this thread, before the framework says the input queue goes: detached here, as detaching it
    // from a looper already freed aborts the process.
    private static void LeaveLooper()
    {
        lock (Gate)
        {
            if (s_queue != 0)
            {
                AInputQueue_detachLooper(s_queue);
                s_queue = 0;
            }

            s_looper = 0;
        }
    }

    /// <summary>Waits until the activity has its window, for at most <paramref name="timeout"/>.</summary>
    internal static bool WaitForWindow(TimeSpan timeout) => WindowReady.Wait(timeout);

    /// <summary>Says what draws into the window: see <see cref="AndroidWindow.DrawnBy"/>.</summary>
    internal static void DrawnBy(NativeSurface drawn, Func<TimeSpan, bool> stop, Action<NativeSurface> start)
    {
        lock (Gate)
        {
            s_stopDrawing = stop;
            s_startDrawing = start;
            if (Surface == drawn)
            {
                return;
            }

            // It went, or another came, since the app took it.
            if (s_window != 0)
            {
                start(Surface);
            }
            else
            {
                stop(TimeSpan.Zero);
            }
        }
    }

    /// <summary>Queues an event for the app's thread and wakes it: from any thread, and allocation-free.</summary>
    internal static void Post(PlatformEventKind kind)
    {
        var platformEvent = new PlatformEvent { Kind = kind, WindowId = AndroidWindow.WindowId };
        if (kind is PlatformEventKind.Resized or PlatformEventKind.Exposed)
        {
            platformEvent.Width = s_width;
            platformEvent.Height = s_height;
            platformEvent.Scale = Scale;
        }

        Post(platformEvent);
    }

    private static void Post(in PlatformEvent platformEvent)
    {
        lock (Gate)
        {
            if (Pending.Count < MostQueued)
            {
                Pending.Enqueue(platformEvent);
            }

            if (s_looper != 0)
            {
                ALooper_wake(s_looper);
            }
        }
    }

    /// <summary>The next event, waiting at most <paramref name="timeoutMs"/> (negative: no limit) for one.</summary>
    internal static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs)
    {
        if (PollAny(out platformEvent))
        {
            return true;
        }

        int fd, events;
        void* data;
        _ = ALooper_pollOnce(timeoutMs, &fd, &events, &data);
        return PollAny(out platformEvent);
    }

    /// <summary>The next event queued or come in from the input queue, if there is one.</summary>
    internal static bool PollAny(out PlatformEvent platformEvent)
    {
        lock (Gate)
        {
            ReadInput();
            return Pending.TryDequeue(out platformEvent);
        }
    }

    // Takes what the input queue has, the keys turned into the app's: the ones it knows are handled, so Back doesn't
    // end the activity but comes to the page as Escape.
    private static void ReadInput()
    {
        if (s_queue == 0)
        {
            return;
        }

        nint inputEvent;
        while (AInputQueue_getEvent(s_queue, &inputEvent) >= 0)
        {
            if (AInputQueue_preDispatchEvent(s_queue, inputEvent) != 0)
            {
                continue;
            }

            bool handled = AInputEvent_getType(inputEvent) == InputEventKey && TakeKey(inputEvent);
            AInputQueue_finishEvent(s_queue, inputEvent, handled ? 1 : 0);
        }
    }

    private static bool TakeKey(nint keyEvent)
    {
        int action = AKeyEvent_getAction(keyEvent);
        if (action is not (KeyActionDown or KeyActionUp))
        {
            return false;
        }

        int meta = AKeyEvent_getMetaState(keyEvent);
        if (!AndroidKeys.Map(AKeyEvent_getKeyCode(keyEvent), meta, out int key, out KeyModifiers modifiers))
        {
            return false;
        }

        if (Pending.Count < MostQueued)
        {
            Pending.Enqueue(new PlatformEvent
            {
                Kind = action == KeyActionDown ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp,
                WindowId = AndroidWindow.WindowId,
                Key = key,
                Modifiers = modifiers,
                Repeat = AKeyEvent_getRepeatCount(keyEvent) > 0,
                Timestamp = Stopwatch.GetTimestamp(),
            });
        }

        return true;
    }

    [UnmanagedCallersOnly]
    private static void OnWindowCreated(NativeActivity* activity, nint window)
    {
        ANativeWindow_acquire(window);
        s_width = ANativeWindow_getWidth(window);
        s_height = ANativeWindow_getHeight(window);
        Action<NativeSurface>? startDrawing;
        lock (Gate)
        {
            s_window = window;
            startDrawing = s_startDrawing;
        }

        WindowReady.Set();
        startDrawing?.Invoke(Surface);
        Post(PlatformEventKind.Resized);
        Post(PlatformEventKind.Shown);
    }

    [UnmanagedCallersOnly]
    private static void OnWindowResized(NativeActivity* activity, nint window)
    {
        s_width = ANativeWindow_getWidth(window);
        s_height = ANativeWindow_getHeight(window);
        Post(PlatformEventKind.Resized);
    }

    [UnmanagedCallersOnly]
    private static void OnWindowRedrawNeeded(NativeActivity* activity, nint window) => Post(PlatformEventKind.Exposed);

    // The window is the activity's until this returns, so it waits for the drawing to stop.
    [UnmanagedCallersOnly]
    private static void OnWindowDestroyed(NativeActivity* activity, nint window)
    {
        Post(PlatformEventKind.Hidden);
        WindowReady.Reset();
        Func<TimeSpan, bool>? stopDrawing;
        lock (Gate)
        {
            s_window = 0;
            stopDrawing = s_stopDrawing;
        }

        if (stopDrawing?.Invoke(StopWait) == false)
        {
            Console.Error.WriteLine("[cushtyui] the window went while a frame was still being drawn into it");
        }

        ANativeWindow_release(window);
    }

    [UnmanagedCallersOnly]
    private static void OnWindowFocusChanged(NativeActivity* activity, int hasFocus) =>
        Post(hasFocus != 0 ? PlatformEventKind.Activated : PlatformEventKind.Deactivated);

    [UnmanagedCallersOnly]
    private static void OnInputQueueCreated(NativeActivity* activity, nint queue)
    {
        lock (Gate)
        {
            s_queue = queue;
            if (s_looper != 0)
            {
                AInputQueue_attachLooper(queue, s_looper, InputIdent, 0, 0);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnInputQueueDestroyed(NativeActivity* activity, nint queue)
    {
        lock (Gate)
        {
            if (s_queue != 0)
            {
                AInputQueue_detachLooper(queue);
                s_queue = 0;
            }
        }
    }

    // Nothing of the app outlives its activity, and a new one starts a new process: the next app starts afresh. An app
    // still running (the system ended its activity) is asked to close, and given a moment to save.
    [UnmanagedCallersOnly]
    private static void OnDestroy(NativeActivity* activity)
    {
        Post(new PlatformEvent
        {
            Kind = PlatformEventKind.CloseRequested,
            WindowId = AndroidWindow.WindowId,
            CloseReason = CloseReason.Shutdown,
        });
        s_app?.Join(StopWait);
        Exit(0);
    }
}
