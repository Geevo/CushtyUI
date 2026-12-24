using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// What a window does for the native views its pages show (web pages): the control each element showing one is, where
/// each goes after layout and scrolling, and the window moving. Made by the first element to show one, so an app that
/// never does keeps none of it: every call to it is through these, on a type it never makes.
/// </summary>
internal abstract class NativeViewWork<TMsg>
    where TMsg : struct
{
    /// <summary>Whether any element shows a native view, or showed one till the last update.</summary>
    public abstract bool HasViews { get; }

    /// <summary>
    /// The control of the element that shows <paramref name="view"/>, the same each render; it
    /// <paramref name="sends"/> the element's message when the view changes.
    /// </summary>
    public abstract ControlState ControlOf(INativeView view, bool sends);

    /// <summary>
    /// Places each native view where its element is now, its scrollers as last presented, and hides those whose
    /// element went, all of them while <paramref name="window"/> is minimized; then the keyboard to the one the focus
    /// is on.
    /// </summary>
    public abstract void Place(UiContext window);

    /// <summary>
    /// Hands <paramref name="input"/> to the view drawn from frames it's for: the pointer's to the one under it or
    /// pressed in, the keyboard's to the one with the keyboard. Returns whether the view took it whole (the wheel, a
    /// key or typing); a press or move goes on to the tree too, which focuses and hovers the element.
    /// </summary>
    public abstract bool Input(UiContext window, in PlatformEvent input);

}
