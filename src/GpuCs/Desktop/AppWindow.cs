namespace GpuCs.Desktop;

/// <summary>How a window opened with <see cref="UiContext.OpenWindow"/> looks and behaves.</summary>
public sealed record WindowOptions
{
    public string Title { get; init; } = "gpu-cs";
    /// <summary>Size in logical pixels.</summary>
    public int Width { get; init; } = 480;
    public int Height { get; init; } = 360;
    public bool Resizable { get; init; } = true;
    /// <summary>
    /// Who draws the frame: the system (title bar, borders, caption buttons), or the app
    /// (<see cref="WindowFrame.Custom"/>), with <c>ui.TitleBar()</c> and <c>ui.WindowButtons()</c>. A custom frame
    /// still resizes from its edges.
    /// </summary>
    public GpuCs.Platform.WindowFrame Frame { get; init; }
    /// <summary>The smallest size the user can resize it to, in logical pixels; 0 for no limit.</summary>
    public int MinWidth { get; init; }
    public int MinHeight { get; init; }
    /// <summary>
    /// Opens the window maximized; <see cref="Width"/> and <see cref="Height"/> are then the size it restores to.
    /// </summary>
    public bool Maximized { get; init; }
    /// <summary>
    /// Where the window's top-left goes, in screen coordinates (<see cref="UiContext.RestoredBounds"/> gives them to
    /// save); null for where the system puts it. Ignored on Wayland, where the compositor places every window.
    /// </summary>
    public int? X { get; init; }
    public int? Y { get; init; }
    /// <summary>
    /// A dialog: the window that opened it takes no input (pointer, keys, drops, assistive actions) until it
    /// closes, and a click there raises the dialog instead. The platform is asked to keep it on top.
    /// </summary>
    public bool Modal { get; init; }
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
}

/// <summary>
/// A window of the app. The first is opened by the host; others with <see cref="UiContext.OpenWindow"/>. Each
/// has its own <see cref="DesktopApp"/>, <see cref="UiContext"/> and render thread; all of them run their
/// app callbacks on the one app thread, so windows can call each other directly.
/// </summary>
public sealed class AppWindow
{
    private readonly IWindowSystem? _system;

    internal AppWindow(DesktopApp app, WindowOptions options, AppWindow? parent, IWindowSystem? system)
    {
        App = app;
        Options = options;
        Title = options.Title;
        Parent = parent;
        _system = system;
    }

    public DesktopApp App { get; }
    public WindowOptions Options { get; }
    /// <summary>
    /// What the window is called now: <see cref="WindowOptions.Title"/>, or what the page names it with
    /// <c>ui.WindowTitle(text)</c>. Screen readers name the window by it too.
    /// </summary>
    public string Title { get; internal set; } = "";

    /// <summary>The window that opened this one; null for the main window.</summary>
    public AppWindow? Parent { get; }
    public bool IsMain => Parent == null;

    /// <summary>
    /// From <see cref="UiContext.OpenWindow"/> until it is closed (by the app, the user or its parent closing).
    /// </summary>
    public bool IsOpen { get; internal set; }

    /// <summary>The window's context, once it has opened (after the batch that asked for it).</summary>
    public UiContext? Ui { get; internal set; }

    /// <summary>Modal children open now: while above zero this window takes no input.</summary>
    public int ModalChildren { get; internal set; }

    /// <summary>The modal child to raise when this blocked window is clicked.</summary>
    internal AppWindow? ModalChild;

    /// <summary>Has keyboard focus (as the platform last said).</summary>
    public bool IsActive { get; internal set; }

    // Accessibility: the id in the app's combined tree of each of this window's elements, by its visual id here and
    // which element at that id it is (WindowSemantics); FrameId is its root's id there.
    internal readonly Dictionary<(int Local, uint Made), int> AccessibleIds = [];
    internal int FrameId = -1;
    internal (int X, int Y) Origin;

    /// <summary>
    /// Closes the window after the current batch of events (its children too). Closing the main window quits.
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

    /// <summary>Brings the window to the front and asks for keyboard focus (the desktop may only flash it).</summary>
    public void Raise()
    {
        if (IsOpen)
        {
            _system?.Raise(this);
        }
    }
    internal void WakeAll() => _system?.Wake();
}
