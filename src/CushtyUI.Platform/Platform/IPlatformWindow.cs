namespace CushtyUI.Platform;

/// <summary>
/// A desktop window, whichever window system made it (SDL, or the platform's own of CushtyUI). Made, pumped and
/// disposed on the process main thread; <see cref="Wake"/>, <see cref="WakePlain"/>, <see cref="BeforePresent"/> and
/// <see cref="AfterPresent"/> are the render thread's too. It exposes only platform-neutral types.
/// </summary>
internal interface IPlatformWindow : IDisposable, ITextInputHost, IWindowControls
{
    /// <summary>The window's id: <see cref="PlatformEvent.WindowId"/> of its events.</summary>
    uint Id { get; }

    /// <summary>What draws the windows, for the start line: "windows", "wayland", "x11", "cocoa".</summary>
    string VideoDriver { get; }

    /// <summary>Who draws the title bar and frame.</summary>
    WindowFrame Frame { get; }

    /// <summary>
    /// Physical px of transparent margin round the window on each side, where the app draws its shadow (0 when the
    /// system draws the frame, or the window is maximized). <see cref="PixelSize"/> and pointer positions are the
    /// window's, inside it.
    /// </summary>
    int Inset { get; }

    /// <summary>Physical pixels per logical pixel (includes the user's display scaling setting).</summary>
    float Scale { get; }

    /// <summary>The window's size in physical pixels, without <see cref="Inset"/>.</summary>
    (int Width, int Height) PixelSize { get; }

    /// <summary>The window's top-left in screen coordinates (0, 0 where the platform doesn't say).</summary>
    (int X, int Y) Position { get; }

    /// <summary>An id of the display the window is on, which changes when it moves to another.</summary>
    uint DisplayId { get; }

    /// <summary>The name of the display the window is on.</summary>
    string DisplayName { get; }

    /// <summary>The refresh rate of the display the window is on, or 0 if unknown.</summary>
    float RefreshRate { get; }

    /// <summary>The window's native handle on Windows (any frame), 0 elsewhere.</summary>
    nint NativeHandle { get; }

    /// <summary>Whether the window may be drawn to only once it's shown (Wayland).</summary>
    bool DrawsOnlyOnceShown { get; }

    /// <summary>Whether the window is on screen.</summary>
    bool IsShown { get; }

    /// <summary>Native file dialogs over this window.</summary>
    IFileDialogHost FileDialogs { get; }

    /// <summary>Shows the window: the first time as it was asked to open, later as it was when hidden.</summary>
    void Show();

    /// <summary>
    /// Takes the window off the screen, to be shown again. Only while nothing draws into it: a frame that lands on a
    /// hidden window ends the app's connection on Wayland.
    /// </summary>
    void Hide();

    bool IWindowControls.IsVisible => IsShown;

    /// <summary>
    /// The system took the window off the screen by itself, with the screen it was held to: it is to be hidden, and
    /// shown again once it <see cref="HasScreen"/>.
    /// </summary>
    bool WasTakenDown => false;

    /// <summary>Whether it can be shown now: false for a layer of the desktop with no screen to be on.</summary>
    bool HasScreen => true;

    /// <summary>Asks the window manager to raise the window and give it focus.</summary>
    void Raise();

    /// <summary>
    /// Makes this window a child of <paramref name="parent"/> (kept above it), and with <paramref name="modal"/>
    /// blocks the parent's input while it is open.
    /// </summary>
    void SetParent(IPlatformWindow? parent, bool modal);

    /// <summary>The smallest size the window may be given, in logical px.</summary>
    void SetMinimumSize(int width, int height);

    /// <summary>The largest size the user may resize the window to, in logical px (0 for no limit on a side).</summary>
    void SetMaximumSize(int width, int height)
    {
    }

    /// <summary>The display the window is on: its name, scale and refresh rate; bounds where the system says.</summary>
    ScreenInfo IWindowControls.Screen => new(DisplayName, Scale, RefreshRate, null, null);

    /// <summary>The window's icon, straight-alpha RGBA rows top to bottom: false where it can't be set.</summary>
    bool SetIcon(int width, int height, ReadOnlySpan<byte> rgba);

    /// <summary>Returns the OS handles needed to create a GPU surface. Call on the main thread.</summary>
    NativeSurface GetNativeSurface();

    /// <summary>
    /// Thread-safe and allocation-free: queues a <see cref="PlatformEventKind.PresentationChanged"/> event, waking the
    /// main thread's wait.
    /// </summary>
    void Wake();

    /// <summary>
    /// Thread-safe and allocation-free: queues a <see cref="PlatformEventKind.Wake"/> event, waking the main thread's
    /// wait with nothing else to do.
    /// </summary>
    void WakePlain();

    /// <summary>Called by the render thread just before it presents a frame of this many pixels.</summary>
    void BeforePresent(int pixelWidth, int pixelHeight);

    /// <summary>Called on the render thread once a frame has been presented.</summary>
    void AfterPresent();
}
