using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// The app as AppKit knows it, on the main thread: NSApplication with a delegate of CushtyUI's own, the menu bar (the
/// app's menu and an Edit menu), and the wait for events. AppKit's events are sent on to the windows, whose views
/// turn them into <see cref="PlatformEvent"/>s, queued here. Another thread wakes the wait by posting an event of the
/// app's own.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal static unsafe class CocoaApp
{
    private static readonly nuint AnyEvent = nuint.MaxValue;
    private const nint ApplicationDefined = 15; // NSEventTypeApplicationDefined
    private const short WakeSubtype = 0x6763; // "gc"

    private static readonly Queue<PlatformEvent> Pending = new();
    private static readonly List<CocoaWindow> Windows = [];
    private static readonly Queue<Action> MainThreadWork = new();
    private static readonly Lock WorkLock = new();
    private static int s_wakePosted;
    private static bool s_waiting; // in AppKit's wait for its next event
    private static bool s_started, s_failed;

    /// <summary>NSApp.</summary>
    public static nint App { get; private set; }

    private static nint s_delegate, s_defaultMode, s_distantFuture, s_distantPast, s_dateClass;
    private static nint s_cursor, s_otherEvent;
    private static PointerCursor s_cursorShape = (PointerCursor)255;

    /// <summary>The name the menus give the app: its bundle's or its process's.</summary>
    public static string AppName { get; set; } = Process.GetCurrentProcess().ProcessName;

    /// <summary>Starts AppKit once, on the main thread; false where it can't (off it, or no window server).</summary>
    public static bool Start()
    {
        if (s_started || s_failed)
        {
            return s_started;
        }

        if (!Objc.Load())
        {
            s_failed = true;
            return false;
        }

        // AppKit's windows and events are the main thread's alone: asked from another, there are none.
        if (!Objc.SendBool(Objc.Class("NSThread"), Objc.Sel("isMainThread")))
        {
            return false;
        }

        nint pool = Objc.PoolPush();
        App = Objc.Send(Objc.Class("NSApplication"), Objc.Sel("sharedApplication"));
        if (!IsAgent())
        {
            const nint Regular = 0; // NSApplicationActivationPolicyRegular: a Dock icon and a menu bar
            Objc.Send(App, Objc.Sel("setActivationPolicy:"), Regular);
        }

        // No tabs of windows, and no View menu items AppKit would add for them.
        Objc.Call(Objc.Class("NSWindow"), Objc.Sel("setAllowsAutomaticWindowTabbing:"), 0);
        s_delegate = Objc.Send(Objc.Send(AppDelegateClass(), Sels.Alloc), Sels.Init);
        Objc.Call(App, Objc.Sel("setDelegate:"), s_delegate);
        Objc.Call(App, Objc.Sel("setMainMenu:"), CocoaMenus.MakeMainMenu(AppName));
        s_otherEvent = Objc.Sel(
            "otherEventWithType:location:modifierFlags:timestamp:windowNumber:context:subtype:data1:data2:");
        s_defaultMode = Objc.Retain(Objc.String("kCFRunLoopDefaultMode"));
        s_dateClass = Objc.Class("NSDate");
        s_distantFuture = Objc.Retain(Objc.Send(s_dateClass, Objc.Sel("distantFuture")));
        s_distantPast = Objc.Retain(Objc.Send(s_dateClass, Objc.Sel("distantPast")));
        Objc.Call(App, Objc.Sel("finishLaunching"));
        WatchTheme();
        WatchLock();
        Objc.PoolPop(pool);
        s_started = true;
        return true;
    }

    // The app delegate: Quit (⌘Q, the Dock's menu, logging out) asks each window, as its close button does, and
    // the app decides; a click on the Dock icon brings the windows back.
    private static nint AppDelegateClass()
    {
        nint type = Objc.NewClass("NSObject", "CushtyAppDelegate");
        Objc.AddMethod(
            type, "applicationShouldTerminate:", (delegate* unmanaged<nint, nint, nint, nint>)&ShouldTerminate,
            "Q@:@");
        Objc.AddMethod(type, "themeChanged:", (delegate* unmanaged<nint, nint, nint, void>)&ThemeChanged, "v@:@");
        Objc.AddMethod(
            type, "applicationShouldHandleReopen:hasVisibleWindows:",
            (delegate* unmanaged<nint, nint, nint, byte, byte>)&Reopen, "c@:@c");
        Objc.AddMethod(
            type, "application:openURLs:", (delegate* unmanaged<nint, nint, nint, nint, void>)&OpenAddresses,
            "v@:@@");
        Objc.AddMethod(type, "applicationDidHide:", (delegate* unmanaged<nint, nint, nint, void>)&DidHide, "v@:@");
        Objc.AddMethod(type, "applicationDidUnhide:", (delegate* unmanaged<nint, nint, nint, void>)&DidUnhide, "v@:@");
        Objc.AddMethod(type, "screenLocked:", (delegate* unmanaged<nint, nint, nint, void>)&Locked, "v@:@");
        Objc.AddMethod(type, "screenUnlocked:", (delegate* unmanaged<nint, nint, nint, void>)&Unlocked, "v@:@");
        Objc.Register(type);
        return type;
    }

    [UnmanagedCallersOnly]
    private static void Locked(nint self, nint selector, nint notification) => Tell(PlatformEventKind.ScreenLocked);

    [UnmanagedCallersOnly]
    private static void Unlocked(nint self, nint selector, nint notification) =>
        Tell(PlatformEventKind.ScreenUnlocked);

    private static void Tell(PlatformEventKind kind)
    {
        foreach (CocoaWindow window in Windows)
        {
            window.Enqueue(kind);
        }
    }

    // Links of the app's own scheme and files opened with it, each in pieces for no window in particular: as the app
    // starts there may be none yet.
    [UnmanagedCallersOnly]
    private static void OpenAddresses(nint self, nint selector, nint sender, nint urls)
    {
        nint count = Objc.Send(urls, Sels.Count);
        for (nint i = 0; i < count; i++)
        {
            nint url = Objc.Send(urls, Sels.ObjectAtIndex, i);
            string address = Objc.Text(Objc.Send(url, Objc.Sel("absoluteString")));
            for (int at = 0; at < address.Length;)
            {
                var piece = new PlatformEvent { Kind = PlatformEventKind.OpenRequested };
                at += piece.SetText(address.AsSpan(at));
                piece.Continued = at < address.Length;
                Enqueue(piece);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void DidHide(nint self, nint selector, nint notification) => TellHidden(true);

    [UnmanagedCallersOnly]
    private static void DidUnhide(nint self, nint selector, nint notification) => TellHidden(false);

    private static void TellHidden(bool hidden)
    {
        foreach (CocoaWindow window in Windows)
        {
            window.TellHidden(hidden);
        }
    }

    [UnmanagedCallersOnly]
    private static nint ShouldTerminate(nint self, nint selector, nint sender)
    {
        CloseReason reason = HoldSessionEnd();
        foreach (CocoaWindow window in Windows)
        {
            Enqueue(new PlatformEvent
            {
                Kind = PlatformEventKind.CloseRequested,
                WindowId = window.Id,
                CloseReason = reason,
            });
        }

        const nint Cancel = 0; // NSTerminateCancel: the app closes its windows and returns from Main itself
        return Cancel;
    }

    private static nint s_sessionEnd; // the event macOS asks with as the session ends, while its answer waits

    // Logging out, restarting and shutting down ask with an Apple event that says why, and are called off by the
    // Cancel this app answers AppKit with. So the event is held: the app ending is its yes, and its no is said as a
    // window is kept open (RefuseSessionEnd).
    private static CloseReason HoldSessionEnd()
    {
        const nint Why = 0x7768793F; // kAEQuitReason, 'why?'
        nint events = Objc.Send(Objc.Class("NSAppleEventManager"), Objc.Sel("sharedAppleEventManager"));
        nint asked = Objc.Send(events, Objc.Sel("currentAppleEvent"));
        nint why = asked == 0 ? 0 : Objc.Send(asked, Objc.Sel("attributeDescriptorForKeyword:"), Why);
        CloseReason reason = why == 0 ? CloseReason.Quit : ReasonOf(CodeOf(why));
        if (reason != CloseReason.Quit)
        {
            nint held = Objc.Send(events, Objc.Sel("suspendCurrentAppleEvent"));
            RefuseSessionEnd(); // one asked before that the app never ended for
            s_sessionEnd = held;
        }

        return reason;
    }

    // A code comes as a type or as an enumerated value, and each is read by its own name.
    private static uint CodeOf(nint descriptor)
    {
        uint code = (uint)Objc.Send(descriptor, Objc.Sel("enumCodeValue"));
        return code != 0 ? code : (uint)Objc.Send(descriptor, Objc.Sel("typeCodeValue"));
    }

    private static CloseReason ReasonOf(uint why) => why switch
    {
        0x6C6F676F or 0x726C676F => CloseReason.LogOff, // kAELogOut, kAEReallyLogOut: 'logo', 'rlgo'
        0x72657374 or 0x72727374 => CloseReason.Shutdown, // kAERestart, kAEShowRestartDialog: 'rest', 'rrst'
        0x73687574 or 0x7273646E => CloseReason.Shutdown, // kAEShutDown, kAEShowShutdownDialog: 'shut', 'rsdn'
        _ => CloseReason.Quit,
    };

    /// <summary>The app keeps a window open: a session that was ending is told to wait.</summary>
    public static void RefuseSessionEnd()
    {
        if (s_sessionEnd == 0)
        {
            return;
        }

        const nint ErrorNumber = 0x6572726E, UserCanceled = -128; // keyErrorNumber, 'errn'
        nint pool = Objc.PoolPush();
        nint events = Objc.Send(Objc.Class("NSAppleEventManager"), Objc.Sel("sharedAppleEventManager"));
        nint answer = Objc.Send(events, Objc.Sel("replyAppleEventForSuspensionID:"), s_sessionEnd);
        nint no = Objc.Send(Objc.Class("NSAppleEventDescriptor"), Objc.Sel("descriptorWithInt32:"), UserCanceled);
        Objc.Call(answer, Objc.Sel("setParamDescriptor:forKeyword:"), no, ErrorNumber);
        Objc.Call(events, Objc.Sel("resumeWithSuspensionID:"), s_sessionEnd);
        s_sessionEnd = 0;
        Objc.PoolPop(pool);
    }

    [UnmanagedCallersOnly]
    private static byte Reopen(nint self, nint selector, nint sender, byte visible)
    {
        // The Dock icon was clicked, or the app opened again: a window the app hid is wanted back.
        foreach (CocoaWindow window in Windows)
        {
            window.Enqueue(PlatformEventKind.Reopened);
        }

        return 1;
    }

    // An app whose bundle says it lives without a Dock icon (LSUIElement), as one that waits by the clock does.
    private static bool IsAgent()
    {
        nint bundle = Objc.Send(Objc.Class("NSBundle"), Objc.Sel("mainBundle"));
        nint value = Objc.Send(bundle, Objc.Sel("objectForInfoDictionaryKey:"), Objc.String("LSUIElement"));
        return value != 0 && Objc.SendBool(value, Objc.Sel("boolValue"));
    }

    // Light or dark, as the system says it now: AppleInterfaceStyle is "Dark" while dark, unset while light.
    private static void WatchTheme()
    {
        nint center = Objc.Send(Objc.Class("NSDistributedNotificationCenter"), Objc.Sel("defaultCenter"));
        Objc.Send(
            center, Objc.Sel("addObserver:selector:name:object:"), s_delegate, Objc.Sel("themeChanged:"),
            Objc.String("AppleInterfaceThemeChangedNotification"), 0);

        // The accent colour (System Settings, Appearance): AppKit says so as its colours change.
        nint local = Objc.Send(Objc.Class("NSNotificationCenter"), Objc.Sel("defaultCenter"));
        Objc.Send(
            local, Objc.Sel("addObserver:selector:name:object:"), s_delegate, Objc.Sel("themeChanged:"),
            Objc.String("NSSystemColorsDidChangeNotification"), 0);
    }

    // The screen locked and unlocked. AppKit has no call for it: the login window tells every app by these names.
    private static void WatchLock()
    {
        // Told at once: by default an app that isn't in front, as none is once locked, hears only when it's back.
        const nint DeliverImmediately = 4;
        nint center = Objc.Send(Objc.Class("NSDistributedNotificationCenter"), Objc.Sel("defaultCenter"));
        nint add = Objc.Sel("addObserver:selector:name:object:suspensionBehavior:");
        var observe = (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)Objc.SendAddress;
        observe(
            center, add, s_delegate, Objc.Sel("screenLocked:"), Objc.String("com.apple.screenIsLocked"), 0,
            DeliverImmediately);
        observe(
            center, add, s_delegate, Objc.Sel("screenUnlocked:"), Objc.String("com.apple.screenIsUnlocked"), 0,
            DeliverImmediately);
    }

    /// <summary>The accent colour the user picked (System Settings, Appearance), in sRGB; null off a Mac.</summary>
    public static ColorF? AccentColor
    {
        get
        {
            if (!Objc.Load())
            {
                return null;
            }

            nint pool = Objc.PoolPush();
            nint accent = Objc.Send(Objc.Class("NSColor"), Objc.Sel("controlAccentColor"));
            nint srgb = Objc.Send(Objc.Class("NSColorSpace"), Objc.Sel("sRGBColorSpace"));
            nint color = accent == 0 ? 0 : Objc.Send(accent, Objc.Sel("colorUsingColorSpace:"), srgb);
            ColorF? read = null;
            if (color != 0)
            {
                read = new ColorF(
                    (float)Objc.SendDouble(color, Objc.Sel("redComponent")),
                    (float)Objc.SendDouble(color, Objc.Sel("greenComponent")),
                    (float)Objc.SendDouble(color, Objc.Sel("blueComponent")),
                    (float)Objc.SendDouble(color, Objc.Sel("alphaComponent")));
            }

            Objc.PoolPop(pool);
            return read;
        }
    }

    [UnmanagedCallersOnly]
    private static void ThemeChanged(nint self, nint selector, nint notification)
    {
        Enqueue(new PlatformEvent { Kind = PlatformEventKind.SystemThemeChanged, SystemTheme = Theme });
    }

    /// <summary>The system's light or dark appearance.</summary>
    public static SystemTheme Theme
    {
        get
        {
            if (!Start())
            {
                return SystemTheme.Unknown;
            }

            nint pool = Objc.PoolPush();
            nint defaults = Objc.Send(Objc.Class("NSUserDefaults"), Objc.Sel("standardUserDefaults"));
            nint style = Objc.Send(defaults, Objc.Sel("stringForKey:"), Objc.String("AppleInterfaceStyle"));
            bool dark = style != 0 && Objc.Text(style).Equals("Dark", StringComparison.OrdinalIgnoreCase);
            Objc.PoolPop(pool);
            return dark ? SystemTheme.Dark : SystemTheme.Light;
        }
    }

    /// <summary>Whether the system asks for less motion (Accessibility, Display, Reduce motion).</summary>
    public static bool ReducedMotion
    {
        get
        {
            if (!Start())
            {
                return false;
            }

            nint workspace = Objc.Send(Objc.Class("NSWorkspace"), Objc.Sel("sharedWorkspace"));
            return Objc.SendBool(workspace, Objc.Sel("accessibilityDisplayShouldReduceMotion"));
        }
    }

    public static void AddWindow(CocoaWindow window) => Windows.Add(window);

    public static void RemoveWindow(CocoaWindow window) => Windows.Remove(window);

    public static CocoaWindow? Find(uint id)
    {
        foreach (CocoaWindow window in Windows)
        {
            if (window.Id == id)
            {
                return window;
            }
        }

        return null;
    }

    /// <summary>Work for the main thread's next wait, such as a dialog, whose own loop mustn't run inside a call.
    /// </summary>
    public static void RunSoon(Action work)
    {
        lock (WorkLock)
        {
            MainThreadWork.Enqueue(work);
        }

        WakeFromAnyThread();
    }

    // ---- The wait --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The main thread's: an event for the app. AppKit calls some of the app inside its wait (Quit in the Dock's menu,
    /// a notification) and goes on waiting for an event of its own, so there one of the app's ends it.
    /// </summary>
    public static void Enqueue(in PlatformEvent platformEvent)
    {
        Pending.Enqueue(platformEvent);
        if (s_waiting)
        {
            WakeFromAnyThread();
        }
    }

    /// <summary>
    /// Thread-safe: wakes the main thread's wait with an event of the app's own, posted once until the wait takes it
    /// (a window's wakes are flags it reads then).
    /// </summary>
    public static void WakeFromAnyThread()
    {
        if (Interlocked.Exchange(ref s_wakePosted, 1) == 1 || App == 0)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        var make = (delegate* unmanaged<nint, nint, nint, NSPoint, nint, double, nint, nint, short, nint, nint, nint>)
            Objc.SendAddress;
        nint wake = make(
            Objc.Class("NSEvent"), s_otherEvent, ApplicationDefined, default, 0, 0, 0, 0, WakeSubtype, 0, 0);
        Objc.Call(App, Sels.PostEvent, wake, 1);
        Objc.PoolPop(pool);
    }

    /// <summary>Blocks until an event of any window arrives or the timeout passes (negative: none).</summary>
    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs)
    {
        long deadline = timeoutMs < 0 ? long.MaxValue
            : Stopwatch.GetTimestamp() + (timeoutMs * Stopwatch.Frequency / 1000);
        while (true)
        {
            if (TakeQueued(out platformEvent))
            {
                return true;
            }

            long now = Stopwatch.GetTimestamp();
            if (now >= deadline)
            {
                return false;
            }

            double seconds = deadline == long.MaxValue ? -1 : (double)(deadline - now) / Stopwatch.Frequency;
            PumpOne(seconds);
        }
    }

    /// <summary>The next pending event of any window, if there is one, without waiting.</summary>
    public static bool PollAny(out PlatformEvent platformEvent)
    {
        while (true)
        {
            if (TakeQueued(out platformEvent))
            {
                return true;
            }

            if (!PumpOne(0))
            {
                return false;
            }
        }
    }

    private static bool TakeQueued(out PlatformEvent platformEvent)
    {
        RunMainThreadWork();
        foreach (CocoaWindow window in Windows)
        {
            window.TakeWakes();
        }

        return Pending.TryDequeue(out platformEvent);
    }

    private static void RunMainThreadWork()
    {
        while (true)
        {
            // What was asked for so far is read below, and by TakeQueued. The wake itself may never come: a loop of
            // AppKit's own, such as a dialog's that the last work ran, takes the app's events too.
            Volatile.Write(ref s_wakePosted, 0);
            Action? work;
            lock (WorkLock)
            {
                if (!MainThreadWork.TryDequeue(out work))
                {
                    return;
                }
            }

            work();
        }
    }

    // Takes one of AppKit's events, waiting up to the seconds given (negative: as long as it takes), and sends it on
    // to its window. False when none came.
    private static bool PumpOne(double seconds)
    {
        nint pool = Objc.PoolPush();
        nint until = seconds switch
        {
            < 0 => s_distantFuture,
            0 => s_distantPast,
            _ => Objc.Send(s_dateClass, Objc.Sel("dateWithTimeIntervalSinceNow:"), seconds),
        };
        s_waiting = seconds != 0;
        nint next = Objc.Send(App, Sels.NextEvent, (nint)AnyEvent, until, s_defaultMode, 1);
        s_waiting = false;
        if (next != 0)
        {
            bool wake = Objc.Send(next, Sels.Type) == ApplicationDefined
                && (short)Objc.Send(next, Sels.Subtype) == WakeSubtype;
            if (!wake)
            {
                Objc.Call(App, Sels.SendEvent, next);
            }
        }

        Objc.PoolPop(pool);
        return next != 0;
    }

    // ---- What every window shares: the pointer's shape, the clipboard and links ------------------------------------

    /// <summary>The pointer's shape over the app's windows.</summary>
    public static void SetCursor(PointerCursor cursor)
    {
        if (cursor == s_cursorShape)
        {
            return;
        }

        s_cursorShape = cursor;
        nint type = Objc.Class("NSCursor");
        string name = cursor switch
        {
            PointerCursor.Text => "IBeamCursor",
            PointerCursor.ResizeHorizontal => "resizeLeftRightCursor",
            PointerCursor.ResizeVertical => "resizeUpDownCursor",
            PointerCursor.Pointer => "pointingHandCursor",
            PointerCursor.Grab or PointerCursor.Move => "openHandCursor",
            PointerCursor.Grabbing => "closedHandCursor",
            PointerCursor.Crosshair => "crosshairCursor",
            PointerCursor.NotAllowed => "operationNotAllowedCursor",
            PointerCursor.ResizeDiagonalDown => "_windowResizeNorthWestSouthEastCursor",
            PointerCursor.ResizeDiagonalUp => "_windowResizeNorthEastSouthWestCursor",
            _ => "arrowCursor",
        };
        nint selector = Objc.Sel(name);
        if (!Objc.SendBool(type, Sels.RespondsTo, selector))
        {
            selector = Objc.Sel("arrowCursor");
        }

        Objc.Release(ref s_cursor);
        s_cursor = Objc.Retain(Objc.Send(type, selector));
        ApplyCursor();
    }

    /// <summary>Shows the app's pointer shape again, as the pointer comes over a window.</summary>
    public static void ApplyCursor()
    {
        if (s_cursor != 0)
        {
            Objc.Call(s_cursor, Sels.Set);
        }
    }

    private static nint GeneralPasteboard() =>
        Objc.Send(Objc.Class("NSPasteboard"), Objc.Sel("generalPasteboard"));

    private const string PlainText = "public.utf8-plain-text", Html = "public.html", FileUrl = "public.file-url";
    private const string PngImage = "public.png";

    public static bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)
    {
        nint pool = Objc.PoolPush();
        nint board = GeneralPasteboard();
        Objc.Send(board, Objc.Sel("clearContents"));
        nint setString = Objc.Sel("setString:forType:");
        bool taken = Objc.SendBool(board, setString, Objc.String(text), Objc.String(PlainText));
        if (!html.IsEmpty)
        {
            Objc.Send(board, setString, Objc.String(html), Objc.String(Html));
        }

        Objc.PoolPop(pool);
        return taken;
    }

    public static int GetClipboard(ref char[] buffer, bool html)
    {
        nint pool = Objc.PoolPush();
        nint text = Objc.Send(GeneralPasteboard(), Objc.Sel("stringForType:"), Objc.String(html ? Html : PlainText));
        int length = 0;
        if (text != 0)
        {
            length = (int)Objc.Send(text, Sels.Length);
            if (buffer.Length < length)
            {
                buffer = new char[Math.Max(length, buffer.Length * 2)];
            }

            fixed (char* into = buffer)
            {
                Objc.Call(text, Sels.GetCharacters, (nint)into, new NSRange(0, (nuint)length));
            }
        }

        Objc.PoolPop(pool);
        return length;
    }

    public static List<string> GetClipboardFiles()
    {
        nint pool = Objc.PoolPush();
        List<string> paths = FilesOn(GeneralPasteboard());
        Objc.PoolPop(pool);
        return paths;
    }

    /// <summary>The files on a pasteboard, copied in Finder or dragged in.</summary>
    public static List<string> FilesOn(nint board)
    {
        var paths = new List<string>();
        nint items = Objc.Send(board, Objc.Sel("pasteboardItems"));
        nint count = items == 0 ? 0 : Objc.Send(items, Sels.Count);
        for (nint i = 0; i < count; i++)
        {
            nint item = Objc.Send(items, Sels.ObjectAtIndex, i);
            nint address = Objc.Send(item, Objc.Sel("stringForType:"), Objc.String(FileUrl));
            nint url = address == 0 ? 0 : Objc.Send(Objc.Class("NSURL"), Objc.Sel("URLWithString:"), address);
            string path = url == 0 ? "" : Objc.Text(Objc.Send(url, Objc.Sel("path")));
            if (path.Length > 0)
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    /// <summary>The picture on the clipboard as a PNG, made of a TIFF where that's all there is; null with none.
    /// </summary>
    public static byte[]? GetClipboardImage()
    {
        const nint PngFile = 4; // NSBitmapImageFileTypePNG
        nint pool = Objc.PoolPush();
        nint board = GeneralPasteboard(), dataForType = Objc.Sel("dataForType:");
        nint data = Objc.Send(board, dataForType, Objc.String(PngImage));
        nint tiff = data != 0 ? 0 : Objc.Send(board, dataForType, Objc.String("public.tiff"));
        if (tiff != 0)
        {
            nint picture = Objc.Send(Objc.Class("NSBitmapImageRep"), Objc.Sel("imageRepWithData:"), tiff);
            nint noProperties = Objc.Send(Objc.Class("NSDictionary"), Objc.Sel("dictionary"));
            data = picture == 0
                ? 0
                : Objc.Send(picture, Objc.Sel("representationUsingType:properties:"), PngFile, noProperties);
        }

        byte[]? image = null;
        if (data != 0)
        {
            byte* bytes = (byte*)Objc.Send(data, Objc.Sel("bytes"));
            image = new ReadOnlySpan<byte>(bytes, (int)Objc.Send(data, Sels.Length)).ToArray();
        }

        Objc.PoolPop(pool);
        return image is { Length: > 0 } ? image : null;
    }

    /// <summary>Puts a picture on the clipboard as a PNG, which the system makes a TIFF of for apps that want one.
    /// </summary>
    public static bool SetClipboardImage(byte[] png)
    {
        nint pool = Objc.PoolPush();
        nint board = GeneralPasteboard();
        Objc.Send(board, Objc.Sel("clearContents"));
        bool taken;
        fixed (byte* bytes = png)
        {
            nint data = Objc.Send(Objc.Class("NSData"), Objc.Sel("dataWithBytes:length:"), (nint)bytes, png.Length);
            taken = Objc.SendBool(board, Objc.Sel("setData:forType:"), data, Objc.String(PngImage));
        }

        Objc.PoolPop(pool);
        return taken;
    }

    /// <summary>Opens a web or mail link with the app the system has for it.</summary>
    public static bool OpenUrl(string url)
    {
        if (!Links.CanOpen(url) || !Start())
        {
            return false;
        }

        nint pool = Objc.PoolPush();
        nint address = Objc.Send(Objc.Class("NSURL"), Objc.Sel("URLWithString:"), Objc.String(url));
        nint workspace = Objc.Send(Objc.Class("NSWorkspace"), Objc.Sel("sharedWorkspace"));
        bool opened = address != 0 && Objc.SendBool(workspace, Objc.Sel("openURL:"), address);
        Objc.PoolPop(pool);
        return opened;
    }

    /// <summary>The app's icon, in the Dock and the app switcher: a Mac's windows have none of their own.</summary>
    public static bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        nint pool = Objc.PoolPush();
        nint image = CocoaImages.FromRgba(width, height, rgba);
        if (image != 0)
        {
            Objc.Call(App, Objc.Sel("setApplicationIconImage:"), image);
        }

        Objc.PoolPop(pool);
        return image != 0;
    }

    /// <summary>Bounces the Dock icon once, until the app is activated.</summary>
    public static void RequestAttention()
    {
        const nint Informational = 10; // NSInformationalRequest
        Objc.Send(App, Objc.Sel("requestUserAttention:"), Informational);
    }

    /// <summary>Brings the app in front of the others, as a window of it is shown.</summary>
    public static void Activate()
    {
        Objc.Call(App, Objc.Sel("activateIgnoringOtherApps:"), 1);
    }
}
