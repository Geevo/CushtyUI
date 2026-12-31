using CushtyUI.Platform;

namespace CushtyUI.Hosting;

/// <summary>
/// A window's menu bar (<c>MenuBar()</c> with its <c>MenuTitle</c>s) read from its semantic tree, for a system menu
/// bar to show: its titles, and a menu's items, which the app describes only while the menu is open. So a menu is
/// read by opening it as a click on its title would, reading it and closing it again, all before the window is next
/// drawn, so nothing is seen of it; and an item is chosen the same way, opened to and activated. A menu is known by
/// its path: its title's place in the bar, then the place of each item it is under. A tray icon's menu
/// (<c>TrayIcon</c>) is read the same way, by the icon's id as the root: the empty path is the menu itself.
/// </summary>
internal sealed class MenuHarvest(ISemanticTree tree, ISemanticActions actions, Role holder = Role.MenuBar)
{
    /// <summary>The titles of the first menu bar in the window whose root is <paramref name="root"/>.</summary>
    public List<string> Titles(int root)
    {
        List<string> titles = [];
        IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
        int bar = FindBar(nodes, root);
        if (bar < 0)
        {
            return titles;
        }

        foreach (int title in ItemsUnder(nodes, bar))
        {
            titles.Add(nodes[title].Name);
        }

        return titles;
    }

    /// <summary>The items of the menu at <paramref name="path"/>; none if it can't be opened.</summary>
    public List<SystemMenuItem> Items(int root, IReadOnlyList<int> path)
    {
        List<int> opened = [];
        List<SystemMenuItem> items = [];
        if (Open(root, path, opened) is ({ } nodes, int menu))
        {
            foreach (int item in ItemsUnder(nodes, menu))
            {
                SemanticNode node = nodes[item];
                SystemMenuKind kind = KindOf(node.Role);
                items.Add(new SystemMenuItem(node.Name, node.Shortcut,
                    !node.Is(SemanticState.Disabled) && kind != SystemMenuKind.Heading,
                    node.Is(SemanticState.Checked), node.Is(SemanticState.Expandable), kind, node.AfterSeparator));
            }
        }

        Close(opened);
        return items;
    }

    /// <summary>
    /// Does what the item at <paramref name="item"/> of the menu at <paramref name="path"/> does, if it is still
    /// called <paramref name="name"/>; then closes what is still open. False if it wasn't there.
    /// </summary>
    public bool Choose(int root, IReadOnlyList<int> path, int item, string name)
    {
        List<int> opened = [];
        bool chosen = false;
        if (Open(root, path, opened) is ({ } nodes, int menu))
        {
            List<int> items = ItemsUnder(nodes, menu);
            if (item < items.Count && nodes[items[item]].Name == name)
            {
                chosen = actions.Activate(nodes[items[item]].VisualId);
            }
        }

        Close(opened);
        return chosen;
    }

    private static SystemMenuKind KindOf(Role role) => role switch
    {
        Role.CheckMenuItem => SystemMenuKind.Check,
        Role.RadioMenuItem => SystemMenuKind.Radio,
        Role.Heading => SystemMenuKind.Heading,
        _ => SystemMenuKind.Item,
    };

    // Opens each menu on the path, as clicks on its title and items would: the tree then, and where the last menu
    // is in it; null where one isn't there. What it opened is added to opened, to close.
    private (IReadOnlyList<SemanticNode> Nodes, int Menu)? Open(int root, IReadOnlyList<int> path, List<int> opened)
    {
        IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
        int bar = FindBar(nodes, root);
        if (bar < 0)
        {
            return null;
        }

        if (path.Count == 0)
        {
            return (nodes, bar);
        }

        List<int> openers = ItemsUnder(nodes, bar);
        for (int level = 0; level < path.Count; level++)
        {
            if (path[level] >= openers.Count)
            {
                return null;
            }

            int opener = openers[path[level]];
            int visualId = nodes[opener].VisualId;
            if (!nodes[opener].Is(SemanticState.Expanded))
            {
                if (!actions.Activate(visualId))
                {
                    return null;
                }

                opened.Add(visualId);
                nodes = tree.GetSemantics();
                opener = IndexOf(nodes, visualId);
                if (opener < 0)
                {
                    return null;
                }
            }

            int menu = MenuIn(nodes, opener);
            if (menu < 0)
            {
                return null;
            }

            if (level == path.Count - 1)
            {
                return (nodes, menu);
            }

            openers = ItemsUnder(nodes, menu);
        }

        return null;
    }

    // Closes what was opened, the innermost first, each as a click on it would, where it is still open.
    private void Close(List<int> opened)
    {
        for (int index = opened.Count - 1; index >= 0; index--)
        {
            IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
            int opener = IndexOf(nodes, opened[index]);
            if (opener >= 0 && nodes[opener].Is(SemanticState.Expanded))
            {
                actions.Activate(opened[index]);
            }
        }
    }

    private static int IndexOf(IReadOnlyList<SemanticNode> nodes, int visualId)
    {
        for (int index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].VisualId == visualId)
            {
                return index;
            }
        }

        return -1;
    }

    // The end (exclusive) of a node's subtree: the tree is in pre-order, each subtree after its node.
    private static int EndOf(IReadOnlyList<SemanticNode> nodes, int index)
    {
        int end = index + 1;
        while (end < nodes.Count && nodes[end].Depth > nodes[index].Depth)
        {
            end++;
        }

        return end;
    }

    // The first bar (or tray icon) in the window at root, or in the whole tree where root is -1.
    private int FindBar(IReadOnlyList<SemanticNode> nodes, int root)
    {
        int at = root < 0 ? 0 : IndexOf(nodes, root);
        if (at < 0)
        {
            return -1;
        }

        int end = root < 0 ? nodes.Count : EndOf(nodes, at);
        for (int index = at; index < end; index++)
        {
            if (nodes[index].Role == holder)
            {
                return index;
            }
        }

        return -1;
    }

    // The first menu inside an open title or item.
    private static int MenuIn(IReadOnlyList<SemanticNode> nodes, int opener)
    {
        int end = EndOf(nodes, opener);
        for (int index = opener + 1; index < end; index++)
        {
            if (nodes[index].Role == Role.Menu)
            {
                return index;
            }
        }

        return -1;
    }

    // The entries of a bar or a menu, in order: those inside it and not inside one of them (a submenu's own).
    private static List<int> ItemsUnder(IReadOnlyList<SemanticNode> nodes, int container)
    {
        List<int> items = [];
        int end = EndOf(nodes, container);
        int index = container + 1;
        while (index < end)
        {
            Role role = nodes[index].Role;
            if (role is Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem or Role.Heading)
            {
                items.Add(index);
                index = EndOf(nodes, index);
            }
            else if (role == Role.Menu)
            {
                index = EndOf(nodes, index);
            }
            else
            {
                index++;
            }
        }

        return items;
    }
}
