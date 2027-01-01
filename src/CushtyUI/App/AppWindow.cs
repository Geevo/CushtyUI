using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// How a window looks and behaves as it opens: the main window's, given to the host
/// (<c>DesktopHost.Run(app, new WindowOptions { ... })</c>), and another's, given to <c>OpenWindow</c>.
/// </summary>
public sealed record WindowOptions
{
    /// <summary>The window's title, until the page showing names it (<c>Content("Inbox")</c>).</summary>
    public string Title { get; init; } = "CushtyUI";

    /// <summary>
    /// Size in logical pixels, without a frame the system draws; 0 for the host's: 960 by 640 for the main window,
    /// 480 by 360 for another.
    /// </summary>
    public int Width { get; init; }

    /// <summary>How high the window opens.</summary>
    public int Height { get; init; }

    /// <summary>The smallest size the user can resize it to, in logical pixels; 0 for no limit.</summary>
    public int MinWidth { get; init; }

    /// <summary>The lowest it can be made.</summary>
    public int MinHeight { get; init; }

    /// <summary>The largest size the user can resize it to, in logical pixels; 0 for no limit.</summary>
    public int MaxWidth { get; init; }

    /// <summary>The highest it can be made.</summary>
    public int MaxHeight { get; init; }

    /// <summary>
    /// Where the window's top-left goes, in screen coordinates (<see cref="AppWindow.RestoredBounds"/> gives them to
    /// save); given, they win over <see cref="Start"/>. Ignored on Wayland, where the compositor places every window.
    /// </summary>
    public int? X { get; init; }

    /// <summary>Where its top is; null leaves it to the system.</summary>
    public int? Y { get; init; }

    /// <summary>
    /// Where a window with no <see cref="X"/> and <see cref="Y"/> opens; null for the usual: the main window centred
    /// on a screen, another centred over the window that opened it.
    /// </summary>
    public WindowStart? Start { get; init; }

    /// <summary>
    /// Opens it maximised, minimised or full screen; <see cref="Width"/> and <see cref="Height"/> are then the size it
    /// restores to.
    /// </summary>
    public WindowState State { get; init; }

    /// <summary>
    /// Whether it's on screen as it opens. False makes it and starts its app, timers and background work included, and
    /// leaves it out of sight, without taking the keyboard, until <see cref="AppWindow.Show"/>: an app started at
    /// login, say, that waits in the background. Always on screen on Android and in a browser.
    /// </summary>
    public bool Visible { get; init; } = true;

    /// <summary>Whether the person can resize it.</summary>
    public bool Resizable { get; init; } = true;

    /// <summary>
    /// Who draws the frame: the system (title bar, borders, caption buttons), the app
    /// (<see cref="WindowFrame.Custom"/>, with <c>TitleBar()</c> and <c>WindowButtons()</c>, still resized from its
    /// edges and shadowed by the system), or nobody (<see cref="WindowFrame.None"/>).
    /// </summary>
    public WindowFrame Frame { get; init; }

    /// <summary>
    /// Opens at the size of what its views lay out, across, down or both, rather than <see cref="Width"/> and
    /// <see cref="Height"/>: a dialog as big as its form. Kept within the min and max sizes and the screen's work
    /// area; the user can resize it after, where it is <see cref="Resizable"/>.
    /// </summary>
    public SizeToContent SizeToContent { get; init; }

    /// <summary>
    /// Has a minimise button, and can be minimised from the window menu: true by default. A frame the app draws
    /// (<c>WindowButtons()</c>) leaves it out too.
    /// </summary>
    public bool MinimizeButton { get; init; } = true;

    /// <summary>
    /// Has a maximise button, and can be maximised by the window menu or a double click on its title bar: true by
    /// default (a window that isn't <see cref="Resizable"/> has none either way).
    /// </summary>
    public bool MaximizeButton { get; init; } = true;

    /// <summary>Kept above other apps' windows, where the platform can (not on Wayland).</summary>
    public bool TopMost { get; init; }

    /// <summary>
    /// The desktop shows through the window, blurred, wherever nothing is filled: leave a toolbar or a side panel
    /// without a fill to have it there, and fill what is read (<c>Colors.Surface</c>). Where the system can't, or
    /// transparency is reduced, the window has its solid background, so it needs no second look: a page that wants one
    /// asks <see cref="AppWindow.IsBlurred"/>. <see cref="Theme.DesktopTint"/> says how much of the desktop is seen.
    /// Windows 11 and Wayland desktops that offer it (KDE Plasma does).
    /// </summary>
    public bool DesktopBlur { get; init; }

    /// <summary>
    /// A dialog: the window that opened it takes no input (pointer, keys, drops, assistive actions) until it
    /// closes, and a click there raises the dialog instead. The platform is asked to keep it on top.
    /// </summary>
    public bool Modal { get; init; }

    /// <summary>
    /// Owned by the window that opened it: kept above it and closed with it. False for a window of its own (a second
    /// document), with its own task bar button, left open when its opener closes.
    /// </summary>
    public bool Owned { get; init; } = true;

    /// <summary>
    /// Makes it part of the desktop, held to the screen's edges, over or under the windows: a panel, a dock, a
    /// wallpaper. Null, as it is by default, for an ordinary window. <see cref="AppWindow.IsLayer"/> says whether the
    /// system could: where it can't, the window opens as an ordinary one, with these options.
    /// </summary>
    public LayerOptions? Layer { get; init; }

    /// <summary>What the platform is asked for, for <see cref="Layer"/>: a side that follows the content has a size.
    /// </summary>
    internal LayerRequest? LayerRequest => LayerRequest.For(
        Layer,
        widthGiven: Width > 0 || SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight,
        heightGiven: Height > 0 || SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight);

    /// <summary>The size to open at: <see cref="Width"/> and <see cref="Height"/>, or the host's for 0.</summary>
    internal (int Width, int Height) SizeOr(int width, int height) =>
        (Width > 0 ? Width : width, Height > 0 ? Height : height);
}

/// <summary>Which of a window's sides follow what its views lay out as it opens.</summary>
public enum SizeToContent : byte
{
    /// <summary><see cref="WindowOptions.Width"/> and <see cref="WindowOptions.Height"/>.</summary>
    None,
    /// <summary>As wide as its content, as high as <see cref="WindowOptions.Height"/>.</summary>
    Width,
    /// <summary>As high as its content at <see cref="WindowOptions.Width"/>.</summary>
    Height,
    /// <summary>As wide and as high as its content.</summary>
    WidthAndHeight,
}

/// <summary>The host side of windows: opening, closing and waking (desktop or headless).</summary>
internal interface IWindowSystem
{
    /// <summary>Opens the window after the current batch of events.</summary>
    void Open(AppWindow window);
    /// <summary>Closes the window (and its children) after the current batch of events.</summary>
    void Close(AppWindow window);
    /// <summary>Asks for another pass over every window (another window's state changed).</summary>
    void Wake();
    /// <summary>Raises a window (a click on a window blocked by its modal child raises the child).</summary>
    void Raise(AppWindow window);
    /// <summary>Carries out the window's requests (state, bounds, on top) after the current batch of events.</summary>
    void Apply(AppWindow window);
    /// <summary>Hides the window and those it owns, or shows them again. Between batches.</summary>
    void SetVisible(AppWindow window, bool visible);

    /// <summary>Whether the desktop has a tray to show icons in. Each window renders again when it changes.</summary>
    bool HasTray => false;

    /// <summary>
    /// The element at <paramref name="visualId"/> of the window is an icon in the tray, looking like
    /// <paramref name="look"/>: a new one, or one that changed or whose menu did.
    /// </summary>
    void ShowTray(AppWindow window, int visualId, TrayLook look)
    {
    }

    /// <summary>That icon is described no more.</summary>
    void HideTray(AppWindow window, int visualId)
    {
    }
}

/// <summary>
/// A window of the app: what it is (its state, bounds, screen) and what it can be asked to do. A view or an app
/// reaches its own as a bare <c>Window</c>; <c>OpenWindow</c> returns another's. Each has its own
/// <see cref="AppBase"/>, <see cref="UiContext"/> and render thread; all of them run their app callbacks on the one
/// app thread, so windows can call each other directly.
/// </summary>
/// <remarks>
/// A request (setting <see cref="State"/>, <see cref="Bounds"/> or <see cref="TopMost"/>, <see cref="Raise"/>) is
/// carried out after the current batch of events, and reading it back gives what the platform has confirmed: the
/// views render again when the change lands, and the app's <c>OnWindowChanged</c> hears what changed. A request the
/// platform can't carry out does nothing (<see cref="Capabilities"/> says which beforehand); nothing throws.
/// </remarks>
public sealed class AppWindow
{
    private readonly IWindowSystem? _system;
    private WindowState? _wantState;
    private WindowBounds? _wantBounds;
    private bool? _wantTopMost;
    private bool? _wantVisible;

    // What the app last heard of the window: a change is told to OnWindowChanged and renders the views again.
    private WindowLook _heard;
    private string _screenName = "";

    internal AppWindow(AppBase app, WindowOptions options, AppWindow? parent, IWindowSystem? system)
    {
        App = app;
        Options = options;
        Title = options.Title;
        Parent = parent;
        _system = system;
        app.HostWindow ??= this;
    }

    /// <summary>The app this window shows.</summary>
    public AppBase App { get; }
    /// <summary>What the window was opened with. Changing it now changes nothing.</summary>
    public WindowOptions Options { get; }

    /// <summary>
    /// What the window is called now: <see cref="WindowOptions.Title"/>, or what the page names it with
    /// <c>Content(title)</c> or <c>WindowTitle(text)</c>. Screen readers name the window by it too.
    /// </summary>
    public string Title { get; internal set; } = "";

    /// <summary>The window that opened this one; null for the main window.</summary>
    public AppWindow? Parent { get; }
    /// <summary>This is the app's first window: closing it quits the app.</summary>
    public bool IsMain => Parent == null;

    /// <summary>
    /// Owned by <see cref="Parent"/>: kept above it and closed with it (<see cref="WindowOptions.Owned"/>).
    /// </summary>
    public bool IsOwned => Parent != null && Options.Owned;

    /// <summary>From <c>OpenWindow</c> until it is closed (by the app, the user or its owner closing).</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>The window's context, once it has opened (after the batch that asked for it).</summary>
    public UiContext? Ui { get; internal set; }

    /// <summary>Modal children open now: while above zero this window takes no input.</summary>
    public int ModalChildren { get; internal set; }

    /// <summary>The modal child to raise when this blocked window is clicked.</summary>
    internal AppWindow? ModalChild;

    /// <summary>What the platform's window does when asked, once it has opened; null before and with no host.</summary>
    internal IWindowControls? Controls;

    /// <summary>Has the keyboard (as the platform last said).</summary>
    public bool IsActive { get; internal set; }

    /// <summary>
    /// Normal, minimised, maximised or full screen, as the platform last confirmed: right after it is set it still
    /// reads what it was, until the change lands. Set it to ask for another. Wayland never says a window is minimised.
    /// </summary>
    public WindowState State
    {
        get => Controls?.State ?? Options.State;
        set => Request(ref _wantState, value);
    }

    /// <summary>Minimises the window, as its caption button does: <c>State = WindowState.Minimized</c>.</summary>
    public void Minimize() => State = WindowState.Minimized;

    /// <summary>Maximises the window, or restores it when it is maximised, as its caption button does.</summary>
    public void ToggleMaximize() =>
        State = State == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Where the window is and how big: its size in logical px without a frame the system draws, its top-left in
    /// screen coordinates (null on Wayland). Set it to move or resize the window (a null X or Y keeps the position);
    /// set on a maximised or full-screen window, it changes the bounds the window restores to.
    /// </summary>
    public WindowBounds Bounds
    {
        get
        {
            NoteSizeRead();
            return Controls?.Bounds ?? new WindowBounds(Options.X, Options.Y, Options.Width, Options.Height);
        }

        set => Request(ref _wantBounds, value);
    }

    /// <summary>
    /// Where the window goes back to when restored, to save as the app closes and give back as
    /// <see cref="WindowOptions.X"/>, <see cref="WindowOptions.Width"/> and the rest next time, with
    /// <see cref="State"/>: while it is maximised, minimised or full screen, the bounds it had before; otherwise
    /// <see cref="Bounds"/>.
    /// </summary>
    public WindowBounds RestoredBounds
    {
        get
        {
            NoteSizeRead();
            return Controls?.RestoredBounds
                ?? new WindowBounds(Options.X, Options.Y, Options.Width, Options.Height);
        }
    }

    private void NoteSizeRead()
    {
        if (Ui is { } ui)
        {
            ui.SizeReads++;
        }
    }

    /// <summary>Who draws the window's frame: the system, the app, or nobody.</summary>
    public WindowFrame Frame => IsLayer ? WindowFrame.None : Options.Frame;

    /// <summary>
    /// The window is part of the desktop, as <see cref="WindowOptions.Layer"/> asked. False for an ordinary window, and
    /// for one that asked where the system has no layers (GNOME, X11, Windows, macOS), once it has opened. A layer can
    /// be resized and hidden, and none of the rest: <see cref="Capabilities"/> says so.
    /// </summary>
    public bool IsLayer => Controls?.IsLayer ?? false;

    /// <summary>The display the window is mostly on: its name, scale, refresh rate and where it is.</summary>
    public ScreenInfo Screen => Controls?.Screen ?? default;

    /// <summary>
    /// Physical px per logical px in this window: its screen's scale, which follows the window from screen to screen
    /// (the views render again at it, and the logical size stays).
    /// </summary>
    public float Scale => Ui?.Scale ?? 1;

    /// <summary>
    /// Whether the blurred desktop shows through the window now: it was opened with
    /// <see cref="WindowOptions.DesktopBlur"/>, the system blurs what's behind windows and transparency isn't reduced
    /// (<see cref="UiContext.ReducedTransparency"/>). It can change while the app runs, as the user turns transparency
    /// off in the system's settings: the views render again when it does.
    /// </summary>
    public bool IsBlurred => Options.DesktopBlur && CanDrawSeeThrough && Ui is { ReducedTransparency: false }
        && Controls is { CanBlurDesktop: true };

    /// <summary>The window's renderer can leave parts of it clear; kept current by the host.</summary>
    internal bool CanDrawSeeThrough { get; set; } = true;

    /// <summary>It is drawn as it was before <see cref="IsBlurred"/> changed.</summary>
    internal bool BlurChanged => IsBlurred != _drawnBlurred;

    private bool _drawnBlurred;

    /// <summary>
    /// Has the window drawn as <see cref="IsBlurred"/> says, if it isn't, in the frame of the next commit.
    /// </summary>
    internal void FollowBlur()
    {
        if (!BlurChanged || Ui is not { } ui)
        {
            return;
        }

        bool blurred = IsBlurred;
        _drawnBlurred = blurred;
        Controls?.SetDesktopBlur(blurred);
        ui.Send(CompositorCommand.Blurred(blurred, ui.Now));
    }

    /// <summary>Kept above other apps' windows: set to ask (nothing where it can't be, Wayland).</summary>
    public bool TopMost
    {
        get => Controls?.TopMost ?? false;
        set => Request(ref _wantTopMost, value);
    }

    /// <summary>
    /// What the platform lets this window do, less what its options leave out (a minimise or maximise button): a page
    /// offers a control only where its flag is set.
    /// </summary>
    public WindowCapabilities Capabilities
    {
        get
        {
            WindowCapabilities capabilities = Controls?.Capabilities ?? WindowCapabilities.None;
            if (!Options.MinimizeButton)
            {
                capabilities &= ~WindowCapabilities.Minimize;
            }

            if (!Options.MaximizeButton || !Options.Resizable)
            {
                capabilities &= ~WindowCapabilities.Maximize;
            }

            return capabilities;
        }
    }

    /// <summary>Whether the platform lets this window do <paramref name="capability"/>.</summary>
    public bool Can(WindowCapabilities capability) => (Capabilities & capability) == capability;

    /// <summary>
    /// The user is resizing the window by its frame now: <c>OnWindowChanged</c> hears
    /// <see cref="WindowChanges.Resizing"/> as it starts and ends (false where the platform doesn't say, X11).
    /// </summary>
    public bool IsResizing => Controls?.IsResizing ?? false;

    /// <summary>
    /// Asks the user to look at the window, without taking the keyboard from what they are doing: its task bar
    /// button flashes, or its entry is marked, until they activate it. Nothing while it is active.
    /// </summary>
    public void RequestAttention()
    {
        if (IsOpen && !IsActive)
        {
            Controls?.RequestAttention();
        }
    }

    /// <summary>
    /// A token that lets an app this one starts open in front and with the keyboard, for the click or key that asked
    /// for it: on Wayland a desktop may otherwise open it behind this window. Ask for it as the app is started, one for
    /// each, and set it as <c>XDG_ACTIVATION_TOKEN</c> in the new process's environment. Null on other systems, where
    /// the desktop gives none, and once the window has closed: start the app without it then.
    /// </summary>
    public string? GetActivationToken() => IsOpen ? Controls?.GetActivationToken() : null;

    /// <summary>
    /// Asks to close the window as the user would: the app's <c>OnCloseRequested</c> hears
    /// <see cref="CloseReason.App"/> after the current batch of events and decides. <see cref="Close"/> doesn't ask.
    /// </summary>
    public void RequestClose()
    {
        if (IsOpen)
        {
            Ui?.PostEvent(new PlatformEvent { Kind = PlatformEventKind.CloseRequested, CloseReason = CloseReason.App });
        }
    }

    /// <summary>
    /// The platform's handles for the window, for an API that wants an owner window: the HWND on Windows, the
    /// wl_surface and wl_display on Wayland, the window id and connection on X11. Empty before it opens and headless.
    /// </summary>
    public NativeSurface Native { get; internal set; }

    // Accessibility: the id in the app's combined tree of each of this window's elements, by its visual id here and
    // which element at that id it is (WindowSemantics); FrameId is its root's id there.
    internal readonly Dictionary<(int Local, uint Made), int> AccessibleIds = [];
    internal int FrameId = -1;
    internal (int X, int Y) Origin;

    /// <summary>
    /// Closes the window after the current batch of events, without asking the app (its owned windows too). Closing
    /// the main window quits, unless <c>DesktopOptions.QuitWhenLastWindowCloses</c> keeps the app until the last.
    /// </summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        if (_system == null)
        {
            Ui?.Quit();
        }
        else
        {
            _system.Close(this);
        }
    }

    /// <summary>
    /// On screen, minimised included: false from <see cref="Hide"/>, or opening with
    /// <see cref="WindowOptions.Visible"/> false, until <see cref="Show"/>.
    /// </summary>
    public bool IsVisible => IsOpen && (Controls?.IsVisible ?? true);

    /// <summary>
    /// Takes the window off the screen and the task bar or Dock and keeps it open: the app, its timers and background
    /// work go on, and its page keeps its state. It draws nothing meanwhile and gives back the memory it was drawn
    /// with. The windows it owns are hidden with it. A modal window can't be hidden by itself: close it.
    /// </summary>
    /// <remarks>
    /// The app needs a way to <see cref="Show"/> it again, such as an icon by the clock. On macOS a click on the app's
    /// Dock icon shows it.
    /// </remarks>
    public void Hide()
    {
        if (!Options.Modal)
        {
            Request(ref _wantVisible, false);
        }
    }

    /// <summary>
    /// Puts a hidden window back on screen, at the size and in the state it had (and the place, but on Wayland, where
    /// the desktop places windows), in front and with the keyboard, with the windows hidden with it. One that is on
    /// screen comes to the front, as with <see cref="Raise"/>.
    /// </summary>
    public void Show() => Request(ref _wantVisible, true);

    /// <summary>
    /// Brings the window to the front and asks for the keyboard. The system may only flash it: Windows lets an app
    /// take the foreground only while it has it or just had input. A hidden window stays hidden: <see cref="Show"/>.
    /// </summary>
    public void Raise()
    {
        if (IsVisible)
        {
            _system?.Raise(this);
        }
    }

    internal void WakeAll()
    {
        if (_system == null)
        {
            Ui?.ThreadWake?.Invoke(); // a page in a browser: the one window its host has
        }
        else
        {
            _system.Wake();
        }
    }

    private void Request<T>(ref T? wanted, T value)
        where T : struct
    {
        wanted = value;
        if (IsOpen)
        {
            _system?.Apply(this);
        }
    }

    /// <summary>Carries out what was asked since the last batch, on the app thread.</summary>
    internal void ApplyRequests()
    {
        if (Controls is not { } controls)
        {
            return;
        }

        if (_wantBounds is { } bounds)
        {
            controls.SetBounds(bounds);
        }

        if (_wantTopMost is { } topMost && topMost != controls.TopMost)
        {
            controls.SetTopMost(topMost);
        }

        (_wantBounds, _wantTopMost) = (null, null);
        if (_wantVisible is { } visible)
        {
            _wantVisible = null;
            _system?.SetVisible(this, visible);
        }

        // Asking the system for a state shows the window: a hidden one takes it as it's shown.
        if (_wantState is { } state && controls.IsVisible)
        {
            _wantState = null;
            if (state != controls.State)
            {
                controls.SetState(state);
            }
        }
    }

    /// <summary>What changed since the app last heard (nothing the first time: that is how it opened).</summary>
    internal WindowChanges Changes()
    {
        WindowBounds bounds = Bounds;
        float scale = Scale;
        if (!_heard.Known || bounds != _heard.Bounds || scale != _heard.Scale)
        {
            // Its screen's name is a string made by the system: asked for only when the window moved or was scaled,
            // as it must have to be on another screen, so an event that changes neither allocates nothing.
            _screenName = Screen.Name ?? "";
        }

        var look = new WindowLook(
            State, bounds, IsActive, _screenName, scale, TopMost, Capabilities, IsResizing, IsBlurred, IsVisible,
            Known: true);
        WindowLook heard = _heard;
        _heard = look;
        if (!heard.Known)
        {
            // The first look tells of nothing but blur the app hasn't drawn with: a system can say it has it late.
            return BlurChanged ? WindowChanges.Blurred : WindowChanges.None;
        }

        bool resized = (look.Bounds.Width, look.Bounds.Height) != (heard.Bounds.Width, heard.Bounds.Height);
        bool moved = (look.Bounds.X, look.Bounds.Y) != (heard.Bounds.X, heard.Bounds.Y);
        WindowChanges changes = WindowChanges.None;
        changes |= look.State != heard.State ? WindowChanges.State : WindowChanges.None;
        changes |= resized ? WindowChanges.Size : WindowChanges.None;
        changes |= moved ? WindowChanges.Position : WindowChanges.None;
        changes |= look.IsActive != heard.IsActive ? WindowChanges.Active : WindowChanges.None;
        changes |= look.ScreenName != heard.ScreenName ? WindowChanges.Screen : WindowChanges.None;
        changes |= look.Scale != heard.Scale ? WindowChanges.Scale : WindowChanges.None;
        changes |= look.TopMost != heard.TopMost ? WindowChanges.TopMost : WindowChanges.None;
        changes |= look.Capabilities != heard.Capabilities ? WindowChanges.Capabilities : WindowChanges.None;
        changes |= look.IsResizing != heard.IsResizing ? WindowChanges.Resizing : WindowChanges.None;
        changes |= look.IsBlurred != heard.IsBlurred ? WindowChanges.Blurred : WindowChanges.None;
        changes |= look.IsVisible != heard.IsVisible ? WindowChanges.Visible : WindowChanges.None;
        return changes;
    }

    private readonly record struct WindowLook(
        WindowState State,
        WindowBounds Bounds,
        bool IsActive,
        string ScreenName,
        float Scale,
        bool TopMost,
        WindowCapabilities Capabilities,
        bool IsResizing,
        bool IsBlurred,
        bool IsVisible,
        bool Known);
}
