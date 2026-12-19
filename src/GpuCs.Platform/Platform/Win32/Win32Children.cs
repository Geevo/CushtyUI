namespace GpuCs.Platform.Win32;

/// <summary>
/// What a window does for the views of the system's in it (a web page): the keyboard while one has it, and the
/// pointer, the cursor and drags over those drawn into the window's own layers, which have no window to take them.
/// Each member is asked from the window's procedure; false leaves the message to the window.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal abstract class Win32Children
{
    /// <summary>
    /// A message to the window, seen first: true if it went to a view (the focus moving into one, a pointer over one,
    /// the cursor shown over one), with what the procedure returns.
    /// </summary>
    public abstract bool Handle(uint message, nint wParam, nint lParam, out nint result);

    /// <summary>The cursor, set if the pointer is over such a view.</summary>
    public abstract bool ShowCursor();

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
