namespace GpuCs.UI;

/// <summary>
/// What an element is to a window the app draws its own frame for (<c>WindowFrame.Custom</c>): the bar that moves
/// the window, or one of its caption buttons. The host does what the system's frame would with them.
/// </summary>
public enum WindowPart : byte
{
    None,
    /// <summary>
    /// Dragging it moves the window, a double click maximizes or restores it, a right click opens the window menu.
    /// </summary>
    TitleBar,
    /// <summary>A click minimizes the window.</summary>
    Minimize,
    /// <summary>A click maximizes the window, or restores it when maximized.</summary>
    Maximize,
    /// <summary>
    /// A click closes the window, as the system's close button does (the app's <c>OnCloseRequested</c> decides).
    /// </summary>
    Close,
    /// <summary>
    /// The app's icon at the start of the title bar, as Breeze puts it (KWin's ButtonsOnLeft M): a click opens the
    /// window menu below it.
    /// </summary>
    Menu,
    /// <summary>A press resizes the window from its top-left corner (<c>.WindowResize(edge)</c>), and so on.</summary>
    ResizeTopLeft,
    ResizeTop,
    ResizeTopRight,
    ResizeRight,
    ResizeBottomRight,
    ResizeBottom,
    ResizeBottomLeft,
    ResizeLeft,
}
