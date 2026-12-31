using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI.Hosting.Tray;

/// <summary>
/// One icon in the tray: an element of a window, by its visual id there. Its menu is read from the window's semantic
/// tree when the system asks for it, and what is chosen is done on the app's thread once the system's menu has let go
/// of it, both as a script's click on the item would.
/// </summary>
internal sealed class TrayEntry(AppWindow window, int visualId, Action<Action> later) : ISystemMenu
{
    private MenuHarvest? Menus => window.App is { SemanticTree: { } tree, SemanticActions: { } actions }
        ? new MenuHarvest(tree, actions, Role.TrayIcon)
        : null;

    /// <summary>The window whose page describes it.</summary>
    public AppWindow Window => window;

    /// <summary>The element's visual id in its window.</summary>
    public int VisualId => visualId;

    /// <summary>What it looks like now.</summary>
    public required TrayLook Look { get; set; }

    /// <summary>The system hasn't been told what it looks like.</summary>
    public bool Changed { get; set; } = true;

    /// <summary>Its picture was still loading when the system was told: it is told again once that has loaded.
    /// </summary>
    public bool IsLoading { get; set; }

    /// <summary>Whether its picture is still loading now.</summary>
    public bool PictureIsLoading => Look.Picture is { State: ImageState.Loading };

    /// <summary>What the system shows for it, once it does.</summary>
    public IDisposable? Shown { get; set; }

    public IReadOnlyList<SystemMenuItem> Items(IReadOnlyList<int> path) => Menus?.Items(visualId, path) ?? [];

    public void Choose(IReadOnlyList<int> path, int item, string name)
    {
        int[] at = [.. path];
        later(() => Menus?.Choose(visualId, at, item, name));
    }

    /// <summary>Does what a click on the icon does.</summary>
    public void Click() => later(() => window.App.SemanticActions?.Activate(visualId));
}
