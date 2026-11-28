namespace GpuCs.Platform;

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
}

/// <summary>
/// Where a window is and how big, in the units a window is opened with: its size in logical px, without a frame the
/// system draws, and its top-left in screen coordinates, null where the platform doesn't say where windows are
/// (Wayland). What an app saves to open the window there again next time.
/// </summary>
public readonly record struct WindowBounds(int? X, int? Y, int Width, int Height);

/// <summary>
/// What a window can be asked to do by the controls an app draws in place of the system's frame (main thread).
/// </summary>
public interface IWindowControls
{
    bool IsMaximized { get; }

    /// <summary>
    /// Where the window goes back to when it is restored: while it is maximized, minimized or full screen, the bounds
    /// it had before; otherwise the bounds it has.
    /// </summary>
    WindowBounds RestoredBounds => default;

    void Minimize();
    /// <summary>Maximises the window, or restores it when it is maximised.</summary>
    void ToggleMaximize();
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
}

/// <summary>What the system lets a window do (a Wayland compositor's <c>xdg_toplevel.wm_capabilities</c>).</summary>
[Flags]
public enum WindowCapabilities : byte
{
    None = 0,
    /// <summary>The system's window menu on a right click of the title bar.</summary>
    WindowMenu = 1,
    Maximize = 2,
    Fullscreen = 4,
    Minimize = 8,
    All = WindowMenu | Maximize | Fullscreen | Minimize,
}
