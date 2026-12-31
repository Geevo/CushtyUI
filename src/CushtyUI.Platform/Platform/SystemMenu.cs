namespace CushtyUI.Platform;

/// <summary>What an entry of a menu the system draws is.</summary>
internal enum SystemMenuKind : byte
{
    /// <summary>An item that does something, or opens a menu of its own.</summary>
    Item,
    /// <summary>An item with a tick or without one.</summary>
    Check,
    /// <summary>One of several, the chosen one marked.</summary>
    Radio,
    /// <summary>A heading, which can't be chosen.</summary>
    Heading,
}

/// <summary>An entry of one of the app's menus, as the system's own menus show it.</summary>
/// <param name="Name">What it says.</param>
/// <param name="Shortcut">Its keys, shown beside it; none if default.</param>
/// <param name="Enabled">Whether it can be chosen.</param>
/// <param name="Checked">Whether it has a tick.</param>
/// <param name="HasMenu">Whether it opens a menu of its own.</param>
/// <param name="AfterSeparator">Whether a line comes before it.</param>
internal readonly record struct SystemMenuItem(
    string Name, KeyChord Shortcut, bool Enabled, bool Checked, bool HasMenu,
    SystemMenuKind Kind = SystemMenuKind.Item, bool AfterSeparator = false);

/// <summary>
/// What fills the app's own menus where the system draws them, as they open, and does what is chosen from them. A menu
/// is known by its path: each item's place in the menu above it, from the menu bar's titles or a tray icon's menu.
/// </summary>
internal interface ISystemMenu
{
    /// <summary>The entries of the menu at <paramref name="path"/>, now.</summary>
    IReadOnlyList<SystemMenuItem> Items(IReadOnlyList<int> path);

    /// <summary>
    /// Does what the entry at <paramref name="item"/> of the menu at <paramref name="path"/> does, if it is still
    /// called <paramref name="name"/>.
    /// </summary>
    void Choose(IReadOnlyList<int> path, int item, string name);
}
