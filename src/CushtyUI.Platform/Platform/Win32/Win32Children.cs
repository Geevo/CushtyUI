namespace CushtyUI.Platform.Win32;

/// <summary>A view of the system's in a window (a web page).</summary>
internal interface IChildView
{
    /// <summary>The window moved on the screen.</summary>
    void WindowMoved();
}

/// <summary>A view drawn into the window's layers, given the input that falls on it.</summary>
internal interface IComposedView : IChildView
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
