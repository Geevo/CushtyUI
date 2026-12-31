namespace CushtyUI;

/// <summary>
/// What a window does for the tray icons its page describes: tells the host of each that came, changed or went. Made
/// by the first <c>TrayIcon</c>, so an app that never describes one keeps none of it: every call to it is through
/// this, on a type it never makes.
/// </summary>
internal abstract class TrayWork<TMsg>
    where TMsg : struct
{
    /// <summary>The tree's update numbered <paramref name="update"/> has a tray icon at <paramref name="node"/>.
    /// </summary>
    public abstract void Described(int node, uint update);

    /// <summary>
    /// Tells the window's host which icons came, went or look different, or whose menu reads differently, since it was
    /// last told. The app's thread, once the tree is up to date.
    /// </summary>
    public abstract void Tell(ElementTree<TMsg> tree, UiContext window);
}

/// <summary>What the menu items in a tray icon are the parts of: the system's own menu does the rest.</summary>
internal sealed class TrayMenuState : ControlState;
