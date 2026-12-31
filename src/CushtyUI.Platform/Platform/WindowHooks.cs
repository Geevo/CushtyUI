namespace CushtyUI.Platform;

/// <summary>
/// What the host hangs on the desktop's windows, whichever window system made them: set once by the host, called on
/// the main thread from inside a window procedure.
/// </summary>
internal static class WindowHooks
{
    /// <summary>
    /// Windows: answers a <c>WM_GETOBJECT</c> (a UI Automation client asking for the window's provider): true with the
    /// result to return, or false for the window's own answer.
    /// </summary>
    public delegate bool GetObjectHandler(nint window, nint wParam, nint lParam, out nint result);

    /// <inheritdoc cref="GetObjectHandler"/>
    public static GetObjectHandler? GetObject { get; set; }

    /// <summary>
    /// Windows holds the thread in a loop of its own while a window's edge is dragged to resize it, and nothing of the
    /// app's runs until the button is let go. This is called from inside that loop after each size change, once the
    /// event is queued, with the window's id, and the host handles what is pending and publishes, so the window
    /// redraws as it is resized.
    /// </summary>
    public static Action<uint>? ModalPump { get; set; }

    /// <summary>
    /// Called from Windows' size loop with the window's id and the size in pixels it is about to be given, before it is
    /// resized (the host lays out and presents at it, so the window is never shown stretched).
    /// </summary>
    public static Action<uint, int, int>? ModalSizing { get; set; }

    /// <summary>
    /// Windows holds the thread in a loop of its own while a menu it draws is open, a tray icon's. This is called from
    /// inside that loop now and then, and the host handles what is pending, so the app goes on. False once the app is
    /// quitting: the menu is to close.
    /// </summary>
    public static Func<bool>? MenuPump { get; set; }
}

/// <summary>
/// The window <see cref="WindowsFrame"/> is put in front of: what the system's frame keeps from the window is told to
/// the app through it, and Windows' size loop runs the app through it.
/// </summary>
internal interface IWindowsFrameOwner
{
    /// <summary>Inside Windows' size loop, after a size change was queued: run the app on it.</summary>
    void PumpModal();

    /// <summary>Inside Windows' size loop: the window is about to be given this client size, in pixels.</summary>
    void PumpSizing(int width, int height);

    /// <summary>The pointer is at this client pixel, over the system's part of the window.</summary>
    void PointerMove(int x, int y);

    /// <summary>The left button went down or up at this client pixel, over the system's part of the window.</summary>
    void PointerButton(int x, int y, bool down);

    /// <summary>The pointer left the system's part of the window.</summary>
    void PointerLeft();
}
