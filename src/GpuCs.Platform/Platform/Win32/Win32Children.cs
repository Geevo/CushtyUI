namespace GpuCs.Platform.Win32;

/// <summary>
/// What a window does for the views of the system's in it (a web page): the keyboard while one has it, and the
/// pointer, the cursor and drags over those drawn into the window's own layers, which have no window to take them.
/// Each member is asked from the window's procedure; false or nothing leaves the message to the window.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal abstract class Win32Children
{
    /// <summary>Whether a view's window has the keyboard.</summary>
    public abstract bool HasKeyboard { get; }

    /// <summary>The window itself took the keyboard.</summary>
    public abstract void WindowFocused();

    /// <summary>The keyboard went from the window to <paramref name="window"/>: true if that's a view's.</summary>
    public abstract bool KeyboardWentTo(nint window);

    /// <summary>The window is activated or deactivated while a view has the keyboard.</summary>
    public abstract nint Activate(nint wParam);

    /// <summary>A press on the window's own content, which takes the keyboard back from a view.</summary>
    public abstract void PressedOutside();

    /// <summary>A pointer or touch message: true if it went to a view drawn in the window.</summary>
    public abstract bool TakeInput(uint message, nint wParam, nint lParam);

    /// <summary>The cursor, set if the pointer is over such a view.</summary>
    public abstract bool ShowCursor();

    /// <summary>A drag came in, at a point on the screen: true if over a view, which said what it would do.</summary>
    public abstract unsafe bool DragEnter(nint data, uint keys, long point, uint* effect);

    public abstract unsafe bool DragOver(uint keys, long point, uint* effect);

    public abstract bool DragLeave();

    public abstract unsafe bool Drop(nint data, uint keys, long point, uint* effect);
}

/// <summary>A view drawn into the window's layers, given the input that falls on it.</summary>
internal interface IComposedView
{
    /// <summary>Whether the window's pixel at <paramref name="x"/>, <paramref name="y"/> shows the view.</summary>
    bool Shows(int x, int y);

    /// <summary>
    /// A mouse message for it, as the engine takes them (its kind the message's number), at a pixel of the window.
    /// </summary>
    void SendMouse(int kind, int keys, int data, int x, int y);

    /// <summary>A touch for it, at a pixel of the window: down, moved or up.</summary>
    void SendTouch(int kind, uint id, int x, int y, uint time);

    /// <summary>The cursor the page asks for, or 0.</summary>
    nint Cursor { get; }

    /// <summary>A press on it: it takes the keyboard.</summary>
    void Pressed();

    /// <summary>A drag over it, at a pixel of the window: what it would do with a drop (DROPEFFECT).</summary>
    uint Drag(DragStep step, nint data, uint keys, int x, int y);
}

/// <summary>Where a drag is.</summary>
internal enum DragStep : byte
{
    Enter,
    Over,
    Leave,
    Drop,
}
