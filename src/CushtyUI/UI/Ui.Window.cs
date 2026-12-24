using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>Which end of a title bar a set of caption buttons is for.</summary>
public enum TitleBarSide : byte
{
    /// <summary>Where reading ends: the right in English.</summary>
    End,
    /// <summary>Where reading starts: the left in English.</summary>
    Start,
}

// Host-provided window state for apps that draw a custom title bar (WindowFrame.Custom).
public sealed partial class Ui<TMsg>
{
    /// <summary>
    /// The window has no frame from the system (<c>WindowFrame.Custom</c>): the app draws its own title bar.
    /// Set by the host before each pass.
    /// </summary>
    public bool CustomFrame { get; internal set; }

    /// <summary>
    /// The app's icon (<c>DesktopOptions.Icon</c>), shown where the desktop's title bars show it; null when the app
    /// gave none. Set by the host.
    /// </summary>
    public ImageSource? AppIcon { get; internal set; }

    /// <summary>The window is maximized (its caption button shows restore). Set by the host before each pass.</summary>
    public bool WindowMaximized { get; internal set; }

    /// <summary>
    /// The window is the active one, with the keyboard. Set by the host before each pass; true where the host can't
    /// tell.
    /// </summary>
    public bool WindowActive { get; internal set; } = true;

    /// <summary>
    /// A drag out of the window to another app can begin here (<c>UiContext.BeginDragOut</c>), so a page can show
    /// one only where it works. Set by the host before each pass.
    /// </summary>
    public bool CanDragOut { get; internal set; }

    /// <summary>
    /// What the system lets this window do (a Wayland compositor's <c>wm_capabilities</c>), all of it where the system
    /// doesn't say. Set by the host before each pass.
    /// </summary>
    public WindowCapabilities WindowCapabilities { get; internal set; } = WindowCapabilities.All;

    /// <summary>
    /// How the desktop draws its windows' frames: KWin's Breeze under Plasma, libadwaita's elsewhere
    /// (<see cref="FrameStyle.Current"/>). Set by the host.
    /// </summary>
    public FrameStyle FrameStyle { get; internal set; } = FrameStyle.Current;

    /// <summary>The height of a custom title bar, in logical px: the desktop's own title bar's.</summary>
    public float TitleBarHeight => FrameStyle.TitleBarHeight;
}
