using System.Diagnostics;
using CushtyUI.Diagnostics;

namespace CushtyUI.Platform.Cocoa;

/// <summary>
/// A window on macOS, made with AppKit directly: an NSWindow whose content view is CushtyUI's own, backed by a
/// CAMetalLayer the Metal renderer draws into. Sizes are points (the app's logical pixels) and the layer's pixels are
/// them times the screen's backing scale. The system's frame is AppKit's title bar; a frame of the app's own
/// (<see cref="WindowFrame.Custom"/>) keeps the window's rounded corners, shadow, edges and close, minimise and zoom
/// buttons but hides the rest of the title bar, the app drawing its own over the whole window round those buttons;
/// <see cref="WindowFrame.None"/> is a borderless window.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe partial class CocoaWindow : IPlatformWindow
{
    /// <inheritdoc/>
    IWebViewHost? IWindowControls.WebViews => CocoaWebViews.Of(this);

    private const nuint Titled = 1, Closable = 2, Miniaturizable = 4, Resizable = 8;
    private const nuint FullScreenMask = 1 << 14, FullSizeContentView = 1 << 15;

    private static uint s_nextId = 1;
    private static nint s_windowClass, s_delegateClass;
    private static readonly Dictionary<nint, CocoaWindow> ByWindow = [];

    private readonly nint _window, _delegate;
    private readonly bool _resizable;
    private nint _layer;
    private bool _hidden; // as last told
    private float _scale;
    private bool _closed, _maximized, _resizing, _topMost;
    private WindowBounds _restored;
    private int _wakes; // WakePresentation | WakePlain, set from any thread
    private const int WakePresentation = 1, WakePlainBit = 2;
    private int _lastWidth = -1, _lastHeight = -1;
    private float _lastScale = -1;
    private uint _display;
    private IFileDialogHost? _fileDialogs;

    /// <summary>The app's identifier (its bundle id where it has one), set before the first window.</summary>
    public static string? AppId { get; set; }

    public uint Id { get; }

    public string VideoDriver => "cocoa";

    public WindowFrame Frame { get; }

    public int Inset => 0;

    public float Scale => _scale;

    public bool IsShown { get; private set; }

    public bool DrawsOnlyOnceShown => false;

    public nint NativeHandle => 0;

    public IFileDialogHost FileDialogs => _fileDialogs ??= new CocoaFileDialogs(_window);

    /// <summary>Whether AppKit starts here (a Mac with a window server).</summary>
    public static bool Available => CocoaApp.Start();

    /// <summary>
    /// Opens a window, hidden until <see cref="Show"/>: where it was asked to be (its top-left in points from the top
    /// of the main screen), else centred on the screen, or cascaded where the system puts a new window with
    /// <paramref name="systemPlaces"/>.
    /// </summary>
    public CocoaWindow(
        string title, WindowBounds placement, bool resizable, WindowFrame frame, bool maximized,
        bool systemPlaces = false)
    {
        if (!CocoaApp.Start())
        {
            throw new InvalidOperationException("AppKit didn't start: no window server.");
        }

        Id = s_nextId++;
        Frame = frame;
        _resizable = resizable;
        nint pool = Objc.PoolPush();
        nuint style = frame switch
        {
            WindowFrame.System => Titled | Closable | Miniaturizable,
            WindowFrame.Custom => Titled | Closable | Miniaturizable | FullSizeContentView,
            _ => 0,
        };
        if (resizable && frame != WindowFrame.None)
        {
            style |= Resizable;
        }

        var content = new NSRect(0, 0, Math.Max(1, placement.Width), Math.Max(1, placement.Height));
        const nint Buffered = 2; // NSBackingStoreBuffered
        _window = Objc.Send(
            Objc.Send(WindowClass(), Sels.Alloc), Objc.Sel("initWithContentRect:styleMask:backing:defer:"), content,
            (nint)style, Buffered, 0);
        Objc.Call(_window, Objc.Sel("setReleasedWhenClosed:"), 0);
        _delegate = Objc.Send(Objc.Send(DelegateClass(), Sels.Alloc), Sels.Init);
        Objc.Call(_window, Objc.Sel("setDelegate:"), _delegate);
        ByWindow[_window] = this;
        ByWindow[_delegate] = this;

        if (frame == WindowFrame.Custom)
        {
            // The title bar's room is the app's, no title and nothing drawn, but for the system's buttons at its start,
            // which every Mac window has: the app's bar leaves them room and draws none of its own (FrameStyle.MacOS).
            const nint Hidden = 1; // NSWindowTitleHidden
            Objc.Call(_window, Objc.Sel("setTitlebarAppearsTransparent:"), 1);
            Objc.Call(_window, Objc.Sel("setTitleVisibility:"), Hidden);
        }

        const nint FullScreenPrimary = 1 << 7, Managed = 1 << 2;
        Objc.Call(_window, Objc.Sel("setCollectionBehavior:"), FullScreenPrimary | Managed);
        Objc.Call(_window, Objc.Sel("setAcceptsMouseMovedEvents:"), 1);
        SetTitle(title);
        MakeView();
        _scale = (float)Objc.SendDouble(_window, Sels.BackingScaleFactor);
        if (placement.X is int x && placement.Y is int y)
        {
            SetTopLeft(x, y);
        }
        else if (systemPlaces)
        {
            Objc.Call(_window, Objc.Sel("center"));
            s_cascade = Objc.SendPoint(_window, Objc.Sel("cascadeTopLeftFromPoint:"), s_cascade);
        }
        else
        {
            Objc.Call(_window, Objc.Sel("center"));
        }

        _maximized = maximized;
        _restored = new WindowBounds(null, null, placement.Width, placement.Height);
        _display = ReadDisplayId();
        CocoaApp.AddWindow(this);
        Objc.PoolPop(pool);
    }

    // Where the next window the system places goes: below and right of the last.
    private static NSPoint s_cascade;

    // CushtyUI's NSWindow: a borderless one can still take the keyboard, as any of the app's windows must.
    private static nint WindowClass()
    {
        if (s_windowClass != 0)
        {
            return s_windowClass;
        }

        nint type = Objc.NewClass("NSWindow", "CushtyWindow");
        Objc.AddMethod(type, "canBecomeKeyWindow", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.AddMethod(type, "canBecomeMainWindow", (delegate* unmanaged<nint, nint, byte>)&Yes, "c@:");
        Objc.Register(type);
        return s_windowClass = type;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static byte Yes(nint self, nint selector) => 1;

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static byte No(nint self, nint selector) => 0;

    // The window's delegate: closing, moving, resizing, focus, the screen and full screen, told as events.
    private static nint DelegateClass()
    {
        if (s_delegateClass != 0)
        {
            return s_delegateClass;
        }

        nint type = Objc.NewClass("NSObject", "CushtyWindowDelegate");
        Objc.AddMethod(
            type, "windowShouldClose:", (delegate* unmanaged<nint, nint, nint, byte>)&ShouldClose, "c@:@");
        AddNotification(type, "windowDidResize:", &DidResize);
        AddNotification(type, "windowDidMove:", &DidMove);
        AddNotification(type, "windowDidBecomeKey:", &DidBecomeKey);
        AddNotification(type, "windowDidResignKey:", &DidResignKey);
        AddNotification(type, "windowDidMiniaturize:", &MinimizedChanged);
        AddNotification(type, "windowDidDeminiaturize:", &MinimizedChanged);
        AddNotification(type, "windowDidEnterFullScreen:", &DidEnterFullScreen);
        AddNotification(type, "windowDidExitFullScreen:", &DidExitFullScreen);
        AddNotification(type, "windowDidChangeScreen:", &DidChangeScreen);
        AddNotification(type, "windowDidChangeBackingProperties:", &DidChangeBacking);
        AddNotification(type, "windowWillStartLiveResize:", &WillStartLiveResize);
        AddNotification(type, "windowDidEndLiveResize:", &DidEndLiveResize);
        Objc.Register(type);
        return s_delegateClass = type;
    }

    private static void AddNotification(nint type, string selector, delegate* unmanaged<nint, nint, nint, void> method)
    {
        Objc.AddMethod(type, selector, method, "v@:@");
    }

    private static CocoaWindow? Of(nint self) => ByWindow.GetValueOrDefault(self);

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static byte ShouldClose(nint self, nint selector, nint sender)
    {
        if (Of(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.CloseRequested);
        }

        return 0; // the app closes it, or not
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidResize(nint self, nint selector, nint notification) => Of(self)?.OnResized();

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidMove(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window.SaveRestored();
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidBecomeKey(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.Activated);
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidResignKey(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.Deactivated);
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void MinimizedChanged(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.WindowStateChanged);
            window.TellHidden(appHidden: false);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidEnterFullScreen(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidExitFullScreen(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            if (window._hidesOutOfFullScreen)
            {
                window._hidesOutOfFullScreen = false;
                window.Hide();
            }

            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidChangeScreen(nint self, nint selector, nint notification) =>
        Of(self)?.OnScreenChanged();

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidChangeBacking(nint self, nint selector, nint notification) =>
        Of(self)?.OnBackingChanged();

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void WillStartLiveResize(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window._resizing = true;
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void DidEndLiveResize(nint self, nint selector, nint notification)
    {
        if (Of(self) is { } window)
        {
            window._resizing = false;
            window.Enqueue(PlatformEventKind.WindowStateChanged);
        }
    }

    // ---- Main thread: what changed --------------------------------------------------------------------------------

    internal void Enqueue(PlatformEventKind kind)
    {
        long now = Stopwatch.GetTimestamp();
        CocoaApp.Enqueue(new PlatformEvent { Kind = kind, WindowId = Id, Timestamp = now });
    }

    internal void Enqueue(PlatformEvent platformEvent)
    {
        platformEvent.WindowId = Id;
        if (platformEvent.Timestamp == 0)
        {
            platformEvent.Timestamp = Stopwatch.GetTimestamp();
        }

        CocoaApp.Enqueue(platformEvent);
    }

    /// <summary>
    /// Whether the window is out of sight changed: minimised, or the whole app hidden (⌘H). Nothing of it is drawn
    /// meanwhile, a spinner's turning included.
    /// </summary>
    internal void TellHidden(bool appHidden)
    {
        bool hidden = appHidden || IsMiniaturized;
        if (hidden != _hidden)
        {
            _hidden = hidden;
            Enqueue(hidden ? PlatformEventKind.Hidden : PlatformEventKind.Shown);
        }
    }

    private void OnResized()
    {
        SaveRestored();
        if (!IsShown)
        {
            return;
        }

        QueueSizeChange(force: false);
        Enqueue(PlatformEventKind.WindowStateChanged);
        if (_resizing)
        {
            // AppKit holds the thread while the edge is dragged: the app runs on the size now, and its frame of that
            // size is presented before AppKit shows the window at it.
            WindowHooks.ModalPump?.Invoke(Id);
        }
    }

    private void OnBackingChanged()
    {
        float scale = (float)Objc.SendDouble(_window, Sels.BackingScaleFactor);
        if (scale != _scale)
        {
            _scale = scale;
            if (_layer != 0)
            {
                Objc.Call(_layer, Objc.Sel("setContentsScale:"), (double)scale);
            }

            Layers?.Scaled(scale);
        }

        if (IsShown)
        {
            QueueSizeChange(force: false);
        }
    }

    private void OnScreenChanged()
    {
        OnBackingChanged();
        uint display = ReadDisplayId();
        if (display != _display)
        {
            _display = display;
            if (IsShown)
            {
                Enqueue(PlatformEventKind.DisplayChanged);
            }
        }
    }

    private void SaveRestored()
    {
        if (State == WindowState.Normal)
        {
            _restored = CurrentBounds();
        }
    }

    private void QueueSizeChange(bool force)
    {
        QueueSize(force);
        if (_hidden)
        {
            // The app takes a size as the window in sight, and AppKit tells of a screen as a window goes in the Dock.
            Enqueue(PlatformEventKind.Hidden);
        }
    }

    private void QueueSize(bool force)
    {
        (int width, int height) = PixelSize;
        bool unchanged = width == _lastWidth && height == _lastHeight && _scale == _lastScale;
        var platformEvent = new PlatformEvent { Width = width, Height = height, Scale = _scale };
        if (unchanged && !force)
        {
            platformEvent.Kind = PlatformEventKind.Exposed;
            Enqueue(platformEvent);
            return;
        }

        (_lastWidth, _lastHeight, _lastScale) = (width, height, _scale);
        platformEvent.Kind = PlatformEventKind.Resized;
        Enqueue(platformEvent);
    }

    internal void TakeWakes()
    {
        int wakes = Interlocked.Exchange(ref _wakes, 0);
        if ((wakes & WakePresentation) != 0)
        {
            Enqueue(PlatformEventKind.PresentationChanged);
        }

        if ((wakes & WakePlainBit) != 0)
        {
            Enqueue(PlatformEventKind.Wake);
        }
    }

    public void Wake()
    {
        Interlocked.Or(ref _wakes, WakePresentation);
        CocoaApp.WakeFromAnyThread();
    }

    public void WakePlain()
    {
        Interlocked.Or(ref _wakes, WakePlainBit);
        CocoaApp.WakeFromAnyThread();
    }

    public void BeforePresent(int pixelWidth, int pixelHeight)
    {
    }

    public void AfterPresent()
    {
    }

    // ---- Where it is and how big ---------------------------------------------------------------------------------

    private NSRect ContentRect => Objc.SendRect(_window, Objc.Sel("contentRectForFrameRect:"), WindowFrameRect);

    private NSRect WindowFrameRect => Objc.SendRect(_window, Sels.Frame);

    // The height of the main screen, the first: AppKit's y goes up from its bottom, CushtyUI's down from its top.
    private static double MainScreenHeight
    {
        get
        {
            nint screens = Objc.Send(Objc.Class("NSScreen"), Objc.Sel("screens"));
            if (screens == 0 || Objc.Send(screens, Sels.Count) == 0)
            {
                return 0;
            }

            return Objc.SendRect(Objc.Send(screens, Sels.ObjectAtIndex, 0), Sels.Frame).Height;
        }
    }

    public (int Width, int Height) PixelSize
    {
        get
        {
            NSRect content = ContentRect;
            return ((int)Math.Round(content.Width * _scale), (int)Math.Round(content.Height * _scale));
        }
    }

    /// <summary>The window's content's top-left, in points from the main screen's top-left.</summary>
    public (int X, int Y) Position
    {
        get
        {
            NSRect content = ContentRect;
            double top = MainScreenHeight - (content.Y + content.Height);
            return ((int)Math.Round(content.X), (int)Math.Round(top));
        }
    }

    private void SetTopLeft(int x, int y)
    {
        // The content's top-left, as Position gives it; the frame's top is the title bar's above it.
        NSRect frame = WindowFrameRect;
        NSRect content = ContentRect;
        double titleBar = frame.Height - content.Height;
        var topLeft = new NSPoint(x, MainScreenHeight - y + titleBar);
        Objc.Call(_window, Objc.Sel("setFrameTopLeftPoint:"), topLeft);
    }

    private nint NativeScreen => Objc.Send(_window, Objc.Sel("screen"));

    private uint ReadDisplayId()
    {
        nint screen = NativeScreen;
        if (screen == 0)
        {
            return 0;
        }

        nint pool = Objc.PoolPush();
        nint description = Objc.Send(screen, Objc.Sel("deviceDescription"));
        nint number = Objc.Send(description, Objc.Sel("objectForKey:"), Objc.String("NSScreenNumber"));
        uint id = number == 0 ? 0 : (uint)Objc.Send(number, Objc.Sel("unsignedIntValue"));
        Objc.PoolPop(pool);
        return id;
    }

    public uint DisplayId => _display;

    public string DisplayName
    {
        get
        {
            nint screen = NativeScreen;
            nint name = Objc.Sel("localizedName");
            if (screen == 0 || !Objc.SendBool(screen, Sels.RespondsTo, name))
            {
                return "";
            }

            return Objc.Text(Objc.Send(screen, name));
        }
    }

    public float RefreshRate
    {
        get
        {
            nint screen = NativeScreen;
            nint rate = Objc.Sel("maximumFramesPerSecond");
            if (screen == 0 || !Objc.SendBool(screen, Sels.RespondsTo, rate))
            {
                return 0;
            }

            return Objc.Send(screen, rate);
        }
    }

    public ScreenInfo Screen
    {
        get
        {
            nint screen = NativeScreen;
            if (screen == 0)
            {
                return new ScreenInfo(DisplayName, _scale, RefreshRate, null, null);
            }

            double height = MainScreenHeight;
            WindowBounds Flipped(NSRect area) => new(
                (int)Math.Round(area.X), (int)Math.Round(height - (area.Y + area.Height)),
                (int)Math.Round(area.Width), (int)Math.Round(area.Height));
            NSRect whole = Objc.SendRect(screen, Sels.Frame);
            NSRect visible = Objc.SendRect(screen, Objc.Sel("visibleFrame"));
            return new ScreenInfo(DisplayName, _scale, RefreshRate, Flipped(whole), Flipped(visible));
        }
    }

    public NativeSurface GetNativeSurface() => new(NativeSurfaceKind.MetalLayer, 0, _layer);

    // ---- Showing it, and its place among the others ---------------------------------------------------------------

    public void Show()
    {
        if (IsShown)
        {
            _hidesOutOfFullScreen = _fullScreenAsShown = false; // on its way out of full screen, and wanted after all
            return;
        }

        Objc.Call(_window, Objc.Sel("setAlphaValue:"), 1.0); // seen through since it was hidden
        Objc.Call(_window, Objc.Sel("makeKeyAndOrderFront:"), 0);
        CocoaApp.Activate();
        if (_maximized)
        {
            _maximized = false;
            if (!IsMaximized)
            {
                Objc.Call(_window, Objc.Sel("zoom:"), 0);
            }
        }

        IsShown = true;
        StayAboveOwner();
        QueueSizeChange(force: true);
        if (_fullScreenAsShown)
        {
            _fullScreenAsShown = false;
            SetState(WindowState.FullScreen);
        }
    }

    // Hidden while full screen: off the screen once it has left full screen, which it is shown in again.
    private bool _hidesOutOfFullScreen, _fullScreenAsShown;

    public void Hide()
    {
        if (!IsShown)
        {
            return;
        }

        if (IsFullScreen)
        {
            // Ordered out while full screen, AppKit leaves the space it had, all black.
            _hidesOutOfFullScreen = _fullScreenAsShown = true;
            SetState(WindowState.Normal);
            return;
        }

        IsShown = false;
        LetGoOfDrawables();
        Objc.Call(_window, Objc.Sel("orderOut:"), 0);
        Enqueue(PlatformEventKind.WindowStateChanged);
    }

    // The layers' drawables, each as large as the window, would stay for as long as it's hidden: a layer drops one of
    // another size only as its turn to be shown comes, and off the screen none does. So each is given a pixel to show
    // in its place, with the window seen through until it's shown again. The renderer has stopped by now.
    private void LetGoOfDrawables()
    {
        const nint Visible = 1 << 1; // NSWindowOcclusionStateVisible
        if ((Objc.Send(_window, Objc.Sel("occlusionState")) & Visible) == 0)
        {
            return; // minimised or covered, its turns don't come either, and each would be waited for
        }

        Objc.Call(_window, Objc.Sel("setAlphaValue:"), 0.0);
        Objc.Call(Objc.Class("CATransaction"), Objc.Sel("flush"));
        ShowPixels(_layer);
        if (Layers is { } layers)
        {
            ShowPixels(layers.OverLayer);
        }

        // A window that leaves before its last pixel is on the screen keeps the picture that was there. Nothing says
        // when it is on every Mac (a drawable's presentedTime stays 0 on some), so it's given a few refreshes' time.
        const int Shown = 50;
        Thread.Sleep(Shown);
    }

    private static void ShowPixels(nint layer)
    {
        // Twice round the three drawables a CAMetalLayer has unless told: a window hidden again soon after it was
        // shown can still have one on its way to the screen the first time round.
        const int Turns = 3 * 2;
        NSSize size = Objc.SendSize(layer, Objc.Sel("drawableSize"));
        Objc.Call(layer, Objc.Sel("setDrawableSize:"), new NSSize(1, 1));
        bool shown = true;
        for (int turn = 0; turn < Turns && shown; turn++) // one that doesn't come was waited for a second
        {
            nint pool = Objc.PoolPush();
            nint drawable = Objc.Send(layer, Objc.Sel("nextDrawable"));
            shown = drawable != 0;
            if (shown)
            {
                Objc.Call(drawable, Objc.Sel("present"));
            }

            Objc.PoolPop(pool);
        }

        Objc.Call(layer, Objc.Sel("setDrawableSize:"), size); // for the next frame, whenever it's asked for
    }

    public void Raise()
    {
        Objc.Call(_window, Objc.Sel("makeKeyAndOrderFront:"), 0);
        CocoaApp.Activate();
    }

    public void SetParent(IPlatformWindow? parent, bool modal)
    {
        nint parentWindow = Objc.Send(_window, Objc.Sel("parentWindow"));
        if (parentWindow != 0)
        {
            Objc.Call(parentWindow, Objc.Sel("removeChildWindow:"), _window);
        }

        _owner = parent as CocoaWindow;
        if (IsShown)
        {
            StayAboveOwner();
        }
    }

    private CocoaWindow? _owner;

    // AppKit puts a child window on the screen as it's given to its parent, so a hidden one is given to it once shown.
    private void StayAboveOwner()
    {
        if (_owner is not { _closed: false } owner)
        {
            return;
        }

        const nint Above = 1; // NSWindowAbove
        Objc.Call(owner._window, Objc.Sel("addChildWindow:ordered:"), _window, Above);
        if (_topMost)
        {
            SetTopMost(true); // it was given its parent's level
        }
    }

    public void SetMinimumSize(int width, int height) =>
        Objc.Call(_window, Objc.Sel("setContentMinSize:"), new NSSize(width, height));

    public void SetMaximumSize(int width, int height)
    {
        const double Unbounded = 1e6;
        var most = new NSSize(width > 0 ? width : Unbounded, height > 0 ? height : Unbounded);
        Objc.Call(_window, Objc.Sel("setContentMaxSize:"), most);
    }

    public bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (_closed || width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return false;
        }

        return CocoaApp.SetIcon(width, height, rgba);
    }

    public void SetTitle(string title)
    {
        nint pool = Objc.PoolPush();
        Objc.Call(_window, Objc.Sel("setTitle:"), Objc.String(title));
        Objc.PoolPop(pool);
    }

    // ---- What the app's own controls ask for -----------------------------------------------------------------------

    private bool IsMiniaturized => Objc.SendBool(_window, Objc.Sel("isMiniaturized"));

    private bool IsFullScreen => (Objc.Send(_window, Objc.Sel("styleMask")) & (nint)FullScreenMask) != 0;

    // AppKit says every window the person can't resize is zoomed, whatever its size.
    public bool IsMaximized =>
        IsShown && _resizable && !IsFullScreen && Objc.SendBool(_window, Objc.Sel("isZoomed"));

    public bool IsResizing => _resizing;

    public WindowState State
    {
        get
        {
            if (IsMiniaturized)
            {
                return WindowState.Minimized;
            }

            if (IsFullScreen)
            {
                return WindowState.FullScreen;
            }

            return IsMaximized ? WindowState.Maximized : WindowState.Normal;
        }
    }

    public void SetState(WindowState state)
    {
        WindowState now = State;
        if (state == now)
        {
            return;
        }

        if (now == WindowState.Minimized)
        {
            Objc.Call(_window, Objc.Sel("deminiaturize:"), 0);
        }

        if (now == WindowState.FullScreen || state == WindowState.FullScreen)
        {
            Objc.Call(_window, Objc.Sel("toggleFullScreen:"), 0);
            return;
        }

        switch (state)
        {
            case WindowState.Minimized:
                Minimize();
                break;
            case WindowState.Maximized when !IsMaximized:
            case WindowState.Normal when IsMaximized:
                Objc.Call(_window, Objc.Sel("zoom:"), 0);
                break;
        }
    }

    public WindowBounds RestoredBounds => State == WindowState.Normal ? CurrentBounds() : _restored;

    public WindowBounds Bounds => CurrentBounds();

    private WindowBounds CurrentBounds()
    {
        NSRect content = ContentRect;
        (int x, int y) = Position;
        return new WindowBounds(x, y, (int)Math.Round(content.Width), (int)Math.Round(content.Height));
    }

    public void SetBounds(WindowBounds bounds)
    {
        if (State != WindowState.Normal)
        {
            _restored = bounds with { X = bounds.X ?? _restored.X, Y = bounds.Y ?? _restored.Y };
            return;
        }

        (int x, int y) = Position;
        var size = new NSSize(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
        Objc.Call(_window, Objc.Sel("setContentSize:"), size);
        SetTopLeft(bounds.X ?? x, bounds.Y ?? y);
    }

    public bool TopMost => _topMost;

    public void SetTopMost(bool topMost)
    {
        const nint Normal = 0, Floating = 3; // NSNormalWindowLevel, NSFloatingWindowLevel
        _topMost = topMost;
        Objc.Call(_window, Objc.Sel("setLevel:"), topMost ? Floating : Normal);
    }

    public void RequestAttention() => CocoaApp.RequestAttention();

    public void AnswerClose(bool closing)
    {
        if (!closing)
        {
            CocoaApp.RefuseSessionEnd();
        }
    }

    public void SetButtons(bool minimize, bool maximize)
    {
        nint button = Objc.Sel("standardWindowButton:");
        nint setEnabled = Objc.Sel("setEnabled:");
        nint miniaturize = Objc.Send(_window, button, 1);
        nint zoom = Objc.Send(_window, button, 2);
        if (miniaturize != 0)
        {
            Objc.Call(miniaturize, setEnabled, minimize ? 1 : 0);
        }

        if (zoom != 0)
        {
            Objc.Call(zoom, setEnabled, maximize ? 1 : 0);
        }
    }

    public void Minimize() => Objc.Call(_window, Objc.Sel("miniaturize:"), 0);

    public void ToggleMaximize()
    {
        if (IsFullScreen)
        {
            Objc.Call(_window, Objc.Sel("toggleFullScreen:"), 0);
            return;
        }

        Objc.Call(_window, Objc.Sel("zoom:"), 0);
    }

    /// <summary>AppKit moves the window from the press that is held, snapping and all, until it's let go.</summary>
    public bool BeginMove()
    {
        if (_lastPress == 0 || !_leftHeld)
        {
            return false;
        }

        nint perform = Objc.Sel("performWindowDragWithEvent:");
        if (!Objc.SendBool(_window, Sels.RespondsTo, perform))
        {
            return false;
        }

        _leftHeld = false;
        Objc.Call(_window, perform, _lastPress);
        return true;
    }

    /// <summary>A Mac has no window menu; the app's own title bar shows none.</summary>
    public bool ShowWindowMenu(float x, float y) => false;

    // No window menu, and no resize handed over from an edge the app draws: AppKit resizes a window from its own
    // edges, the app's frame or not, and has no call to start one.
    public WindowCapabilities Capabilities =>
        WindowCapabilities.All & ~WindowCapabilities.WindowMenu & ~WindowCapabilities.Resize;

    // ---- Text, the clipboard and the cursor ------------------------------------------------------------------------

    public bool SetClipboardText(ReadOnlySpan<char> text) => CocoaApp.SetClipboard(text, []);

    public bool SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html) => CocoaApp.SetClipboard(text, html);

    public int GetClipboardText(ref char[] buffer) => CocoaApp.GetClipboard(ref buffer, html: false);

    public int GetClipboardHtml(ref char[] buffer) => CocoaApp.GetClipboard(ref buffer, html: true);

    public IReadOnlyList<string> GetClipboardFiles() => CocoaApp.GetClipboardFiles();

    public byte[]? GetClipboardImage() => CocoaApp.GetClipboardImage();

    public bool SetClipboardImage(RgbaImage picture) => CocoaApp.SetClipboardImage(Png.Encode(picture));

    public void SetCursor(PointerCursor cursor) => CocoaApp.SetCursor(cursor);

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        CocoaApp.RemoveWindow(this);
        nint pool = Objc.PoolPush();
        Objc.Call(_window, Objc.Sel("setDelegate:"), 0);
        Objc.Call(_window, Objc.Sel("orderOut:"), 0);
        Objc.Call(_window, Objc.Sel("close"));
        DisposeView();
        ByWindow.Remove(_window);
        ByWindow.Remove(_delegate);
        nint window = _window, windowDelegate = _delegate;
        Objc.Release(ref windowDelegate);
        Objc.Release(ref window);
        Objc.PoolPop(pool);
    }

    public static bool WaitAny(out PlatformEvent platformEvent, int timeoutMs) =>
        CocoaApp.WaitAny(out platformEvent, timeoutMs);

    public static bool PollAny(out PlatformEvent platformEvent) => CocoaApp.PollAny(out platformEvent);

    /// <summary>The system's light or dark appearance.</summary>
    public static SystemTheme SystemTheme => CocoaApp.Theme;

    /// <summary>Whether the system asks for less motion.</summary>
    public static bool ReducedMotion => CocoaApp.ReducedMotion;

    /// <summary>Opens a web or mail link with the app the system has for it.</summary>
    public static bool OpenUrl(string url) => CocoaApp.OpenUrl(url);
}
