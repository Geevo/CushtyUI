namespace CushtyUI.Platform;

/// <summary>Who draws a window's title bar and frame.</summary>
public enum WindowFrame : byte
{
    /// <summary>The system's title bar and frame.</summary>
    System,
    /// <summary>
    /// None from the system: the app draws its title bar (<c>ui.TitleBar()</c> and <c>ui.WindowButtons()</c>). The
    /// window still moves, resizes from its edges, maximises on a double click of the bar and shows the system's
    /// window menu on a right click, as one with a system frame does.
    /// </summary>
    Custom,
    /// <summary>
    /// A bare rectangle: no frame, no shadow, no rounded corners, no resizing from the edges and no snapping. What the
    /// app draws is all there is; it moves the window with <c>.WindowDrag()</c>, resizes it with
    /// <c>.WindowResize(edge)</c> and opens the window menu with <c>ShowWindowMenu()</c>, where it wants them.
    /// </summary>
    None,
}

/// <summary>
/// Whether a window is shown at the size it was given, minimised, maximised or over the whole screen.
/// </summary>
public enum WindowState : byte
{
    /// <summary>At its own size and place, neither minimised nor filling the screen.</summary>
    Normal,
    /// <summary>Put away to the task bar or dock.</summary>
    Minimized,
    /// <summary>Filling the screen but for the task bar, with its frame.</summary>
    Maximized,
    /// <summary>
    /// Over the whole of its screen, with no frame: a borderless window, not the display's exclusive mode.
    /// </summary>
    FullScreen,
}

/// <summary>Where a window opened with no position goes.</summary>
public enum WindowStart : byte
{
    /// <summary>
    /// Centred on a screen: on Windows the primary one, on Linux the one the pointer is on. The compositor places
    /// every window on Wayland, where this is a wish.
    /// </summary>
    CenterScreen,
    /// <summary>Centred over the window that opened it (the main window: as <see cref="CenterScreen"/>).</summary>
    CenterOwner,
    /// <summary>Where the system puts a new window (Windows cascades them).</summary>
    System,
}

/// <summary>
/// The display a window is on: its name, scale and refresh rate, and where it is in the units of
/// <see cref="WindowBounds"/>, null where the platform doesn't say where screens are (Wayland).
/// </summary>
public readonly record struct ScreenInfo(
    string Name, float Scale, float RefreshRate, WindowBounds? Bounds, WindowBounds? WorkArea);

/// <summary>
/// Where a window is and how big, in the units a window is opened with: its size in logical px, without a frame the
/// system draws, and its top-left in screen coordinates, null where the platform doesn't say where windows are
/// (Wayland). What an app saves to open the window there again next time.
/// </summary>
public readonly record struct WindowBounds(int? X, int? Y, int Width, int Height);

/// <summary>
/// What a window can be asked to do by the controls an app draws in place of the system's frame (main thread).
/// </summary>
internal interface IWindowControls
{
    bool IsMaximized { get; }

    /// <summary>
    /// Where the window goes back to when it is restored: while it is maximized, minimized or full screen, the bounds
    /// it had before; otherwise the bounds it has.
    /// </summary>
    WindowBounds RestoredBounds => default;

    /// <summary>Whether the window is on screen, minimised included, and not hidden by the app.</summary>
    bool IsVisible => true;

    /// <summary>
    /// The window is a layer of the desktop (<see cref="LayerOptions"/>): false where it was asked to be one and the
    /// system has none.
    /// </summary>
    bool IsLayer => false;

    void Minimize();
    /// <summary>Maximises the window, or restores it when it is maximised.</summary>
    void ToggleMaximize();

    /// <summary>
    /// Whether it is normal, minimised, maximised or full screen, as the system last said (where it never says a
    /// window is minimised, Wayland, it reads <see cref="WindowState.Normal"/> then).
    /// </summary>
    WindowState State => IsMaximized ? WindowState.Maximized : WindowState.Normal;

    /// <summary>Asks for another state; nothing where the platform can't (see <see cref="Capabilities"/>).</summary>
    void SetState(WindowState state)
    {
        switch (state)
        {
            case WindowState.Minimized:
                Minimize();
                break;
            case WindowState.Maximized when !IsMaximized:
            case WindowState.Normal when IsMaximized:
                ToggleMaximize();
                break;
        }
    }

    /// <summary>Where the window is and how big now; its position null where the platform doesn't say.</summary>
    WindowBounds Bounds => RestoredBounds;

    /// <summary>
    /// The window's web views, drawn by the system's engine, made as the first web view asks; null where there are
    /// none. Asked only by a web view, so an app that shows none keeps none of it.
    /// </summary>
    IWebViewHost? WebViews => null;

    /// <summary>
    /// Moves or resizes the window (a null X or Y keeps the position); on a maximised or full-screen window, the
    /// bounds it restores to. A position is ignored where windows can't be placed (Wayland).
    /// </summary>
    void SetBounds(WindowBounds bounds) { }

    /// <summary>Kept above other apps' windows (false where it can't be).</summary>
    bool TopMost => false;

    /// <summary>Asks to be kept above other apps' windows, or not; nothing where it can't.</summary>
    void SetTopMost(bool topMost) { }

    /// <summary>
    /// Hands the pointer, held after a left press in the window, to the system to resize the window from
    /// <paramref name="edge"/>, as a press on the frame's edge does. False where it can't.
    /// </summary>
    bool BeginResize(FrameEdge edge) => false;

    /// <summary>The display the window is mostly on.</summary>
    ScreenInfo Screen => default;

    /// <summary>
    /// The system would blur the desktop behind the window now, were it asked to: false where it never does, and
    /// while the user has transparency off.
    /// </summary>
    bool CanBlurDesktop => false;

    /// <summary>
    /// Has the system blur the desktop behind the window, where its frames leave it clear, or stop. Asked only of a
    /// window opened to have it.
    /// </summary>
    void SetDesktopBlur(bool blurred) { }

    /// <summary>
    /// Asks the user to look at the window without taking the keyboard from what they are doing: its task bar button
    /// flashes or its entry is marked, until it is activated. Nothing where it can't.
    /// </summary>
    void RequestAttention() { }

    /// <summary>
    /// What lets an app that this one starts take the keyboard, for the last input this app had; null where the
    /// desktop has no such thing, or gives none.
    /// </summary>
    string? GetActivationToken() => null;

    /// <summary>The user is resizing the window by its frame now (false where the platform doesn't say).</summary>
    bool IsResizing => false;

    /// <summary>
    /// What the app answered to the last close request: <paramref name="closing"/> false when it kept the window
    /// open. The session ending waits on the answer where the platform lets it.
    /// </summary>
    void AnswerClose(bool closing) { }

    /// <summary>
    /// Which caption buttons the window has, where the system draws them: without a minimise or maximise button the
    /// system offers neither, in its menu too. Nothing where it can't.
    /// </summary>
    void SetButtons(bool minimize, bool maximize) { }
    /// <summary>
    /// Hands the pointer to the system to move the window, while the left button is held after a press in the window.
    /// The system moves the window until the button is released (snapping to edges where it does); the app gets no
    /// release. False where it can't.
    /// </summary>
    bool BeginMove();
    /// <summary>
    /// The system's window menu (move, size, keep above, close) at a point in the window, logical px.
    /// </summary>
    bool ShowWindowMenu(float x, float y);
    /// <summary>
    /// Where the app's maximise button is, in the window's logical px, or an empty rectangle for none. Windows 11 shows
    /// its snap layouts while the pointer rests on a window's maximise button, so the window answers that the point is
    /// one; the app still gets the pointer there as its own (hover, press, click). Nothing elsewhere.
    /// </summary>
    void SetMaximizeButton(RectF rect) { }

    /// <summary>Renames the window, as the title bar, the task switcher and the window list show it.</summary>
    void SetTitle(string title) { }

    /// <summary>
    /// Hands the pointer, held after a left press in the window, to the system to drag <paramref name="data"/> out to
    /// another app, as a file manager drags files. The system draws the drag until the button is released; the app
    /// gets no release, and <paramref name="ended"/> is called, on any thread, with what the target did. False where
    /// the platform can't, and then <paramref name="ended"/> is never called.
    /// </summary>
    bool BeginDragOut(DragOutData data, Action<DragOutResult> ended) => false;

    /// <summary>
    /// <see cref="BeginDragOut"/> can work in this window, so a page can offer a drag out, or skip preparing files
    /// for one, before it asks: false where the platform has no drag source.
    /// </summary>
    bool CanDragOut => false;

    /// <summary>
    /// What the system lets the window do, where it says (a Wayland compositor's <c>wm_capabilities</c>); all of it
    /// elsewhere. <c>ui.WindowButtons()</c> draws no minimise or maximise button the window can't use.
    /// </summary>
    WindowCapabilities Capabilities => WindowCapabilities.All;

    /// <summary>
    /// The window is used from a distance with a remote (a TV): its arrows move the focus to the nearest control
    /// their way, the focus ring is wider, and Escape (its Back button) with nothing open to close leaves.
    /// </summary>
    bool Remote => false;
}

/// <summary>
/// What the system lets a window do (on Wayland, the compositor's <c>xdg_toplevel.wm_capabilities</c> too). A page
/// offers a control only where its flag is set: a request without one does nothing.
/// </summary>
[Flags]
public enum WindowCapabilities : ushort
{
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>The system's window menu on a right click of the title bar.</summary>
    WindowMenu = 1,
    /// <summary>The window can be maximised.</summary>
    Maximize = 2,
    /// <summary>The window can fill the whole screen, with no frame.</summary>
    FullScreen = 4,
    /// <summary>The window can be minimised.</summary>
    Minimize = 8,
    /// <summary>The window can be placed, and says where it is (not on Wayland).</summary>
    Position = 16,
    /// <summary>The window can be kept above other apps' windows.</summary>
    TopMost = 32,
    /// <summary>A resize from an edge the app draws can be handed to the system (<c>BeginWindowResize</c>).</summary>
    Resize = 64,
    /// <summary>The window can ask for the user's attention (<c>RequestAttention</c>).</summary>
    Attention = 128,
    /// <summary>The window can be hidden and shown again (not on Android, nor in a browser).</summary>
    Hide = 256,
    /// <summary>Everything.</summary>
    All = WindowMenu | Maximize | FullScreen | Minimize | Position | TopMost | Resize | Attention | Hide,
}

/// <summary>What changed about a window since the app last heard (<c>OnWindowChanged</c>).</summary>
[Flags]
public enum WindowChanges : ushort
{
    /// <summary>Nothing.</summary>
    None = 0,
    /// <summary>Normal, minimised, maximised or full screen.</summary>
    State = 1,
    /// <summary>Its size in logical px.</summary>
    Size = 2,
    /// <summary>Where it is on the screen (never on Wayland).</summary>
    Position = 4,
    /// <summary>It got or lost the keyboard.</summary>
    Active = 8,
    /// <summary>It moved to another screen.</summary>
    Screen = 16,
    /// <summary>
    /// Its scale (physical px per logical px) changed: it moved to a screen with another, or the user changed it. The
    /// views render again at the new scale and the logical size is kept; an app reloads images drawn for the old one.
    /// </summary>
    Scale = 32,
    /// <summary>Kept above other apps' windows, or no longer.</summary>
    TopMost = 64,
    /// <summary>What the platform lets it do.</summary>
    Capabilities = 128,
    /// <summary>
    /// The user started or stopped resizing it by its frame (<c>Window.IsResizing</c> says which): an app can hold
    /// off costly work until the size settles.
    /// </summary>
    Resizing = 256,
    /// <summary>The blurred desktop shows through it, or no longer (<c>Window.IsBlurred</c>).</summary>
    Blurred = 512,
    /// <summary>It was hidden or shown (<c>Window.IsVisible</c>).</summary>
    Visible = 1024,
}

/// <summary>Why a window is being asked to close (<c>OnCloseRequested</c>).</summary>
public enum CloseReason : byte
{
    /// <summary>The user: its close button, Alt+F4, the task bar's or the window menu's Close.</summary>
    User,
    /// <summary>The app, with <c>Window.RequestClose()</c>: asked as the user would be.</summary>
    App,
    /// <summary>The computer is shutting down or restarting: save now, as the system waits only a little.</summary>
    Shutdown,
    /// <summary>The user is signing out (Windows).</summary>
    LogOff,
    /// <summary>
    /// The user quits the whole app and not only this window (macOS: Quit in the Dock's or the app's menu, ⌘Q). An app
    /// that hides its window when it's closed ends on this one, and one with unsaved changes asks as for
    /// <see cref="User"/>.
    /// </summary>
    Quit,
}
