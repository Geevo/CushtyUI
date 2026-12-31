namespace CushtyUI.Platform;

/// <summary>
/// Makes a window part of the desktop rather than one of its windows: a panel, a dock, a wallpaper, an on-screen
/// notice (<c>new WindowOptions { Layer = new LayerOptions { ... } }</c>). It has no frame, isn't in the task switcher
/// and stays at the screen's edges it is held to. Wayland desktops with the layer-shell protocol: KDE Plasma, COSMIC,
/// Sway, Hyprland, niri and others, not GNOME. Elsewhere the window opens as an ordinary one, which
/// <c>Window.IsLayer</c> says.
/// </summary>
public sealed record LayerOptions
{
    /// <summary>What it is above and below: <see cref="DesktopLayer.Top"/>, over the windows, by default.</summary>
    public DesktopLayer Layer { get; init; } = DesktopLayer.Top;

    /// <summary>
    /// The screen's edges it is held to; none for the middle of the screen. Held to two opposite edges with no size
    /// given between them (a <c>Width</c> of 0 with <see cref="LayerEdges.Left"/> and <see cref="LayerEdges.Right"/>),
    /// it reaches from one to the other.
    /// </summary>
    public LayerEdges Edges { get; init; }

    /// <summary>
    /// How much of the screen, in logical px from the edge it is held to, other windows are kept off: a panel's height
    /// for one that maximised windows stop at. At 0 it is itself kept off the room others reserve, and at -1 it goes
    /// under or over that room to the screen's edge, as a wallpaper does.
    /// </summary>
    public int ReservedSpace { get; init; }

    /// <summary>
    /// The gap between it and the edges it is held to, in logical px: one for them all (<c>Margin = 8</c>) or each its
    /// own (<c>new LayerMargin(Left: 300, Top: 4)</c>, a menu under a panel's button). One for a side it isn't
    /// held to does nothing.
    /// </summary>
    public LayerMargin Margin { get; init; }

    /// <summary>When it has the keyboard: never by default, so a click on a panel leaves it with the window in use.
    /// </summary>
    public LayerKeyboard Keyboard { get; init; }

    /// <summary>
    /// What it is called to the desktop, whose rules can go by it ("panel", "launcher"); null for the app's id.
    /// </summary>
    public string? Name { get; init; }
}

/// <summary>
/// The gaps between a <see cref="LayerOptions"/> window and the screen's edges, in logical px. Left and right are the
/// screen's, in a language written right to left too, as <see cref="LayerEdges"/> are.
/// </summary>
public readonly record struct LayerMargin(int Left = 0, int Top = 0, int Right = 0, int Bottom = 0)
{
    /// <summary>The same on every side: <c>Margin = 8</c>.</summary>
    public static implicit operator LayerMargin(int all) => new(all, all, all, all);
}

/// <summary>What a <see cref="LayerOptions"/> window is above and below, from the furthest back.</summary>
public enum DesktopLayer : byte
{
    /// <summary>Behind everything: a wallpaper.</summary>
    Background,
    /// <summary>Over the wallpaper and under the windows: icons on the desktop.</summary>
    Bottom,
    /// <summary>Over the windows, and under one that fills the screen on most desktops: a panel, a dock.</summary>
    Top,
    /// <summary>Over everything: a notice, a volume display.</summary>
    Overlay,
}

/// <summary>The screen's edges a <see cref="LayerOptions"/> window is held to.</summary>
[Flags]
public enum LayerEdges : byte
{
    /// <summary>None: the middle of the screen.</summary>
    None = 0,
    /// <summary>The top edge.</summary>
    Top = 1,
    /// <summary>The bottom edge.</summary>
    Bottom = 2,
    /// <summary>The left edge, in a language written right to left too.</summary>
    Left = 4,
    /// <summary>The right edge, in a language written right to left too.</summary>
    Right = 8,
}

/// <summary>When a <see cref="LayerOptions"/> window has the keyboard.</summary>
public enum LayerKeyboard : byte
{
    /// <summary>Never: it takes the pointer alone.</summary>
    Never,
    /// <summary>
    /// All the while it is shown on the top layers, and no window has it meanwhile: a launcher, for as long as it is
    /// open.
    /// </summary>
    Always,
    /// <summary>
    /// As a window does, once it is clicked: a panel with a search field. Never on a desktop whose layer-shell is older
    /// than version 4.
    /// </summary>
    WhenClicked,
}

/// <summary>
/// A window's <see cref="LayerOptions"/> as the platform is given them, with the ways its size is the screen's to say.
/// </summary>
internal sealed record LayerRequest(LayerOptions Options, bool StretchesAcross, bool StretchesDown)
{
    /// <summary>
    /// The request for a window of this size as its options give it, 0 for none given: only one held to both edges of
    /// a direction can leave its size there to the screen, and asking otherwise ends the app's connection.
    /// </summary>
    public static LayerRequest? For(LayerOptions? options, bool widthGiven, bool heightGiven)
    {
        const LayerEdges Across = LayerEdges.Left | LayerEdges.Right, Down = LayerEdges.Top | LayerEdges.Bottom;
        return options == null ? null : new LayerRequest(
            options,
            StretchesAcross: !widthGiven && (options.Edges & Across) == Across,
            StretchesDown: !heightGiven && (options.Edges & Down) == Down);
    }
}
