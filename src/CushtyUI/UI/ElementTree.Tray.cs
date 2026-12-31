using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

// Icons in the system's tray. Each is an element with its menu's items in it, out of the window: the tree notes which
// an update describes and tells the host of those that came, went or changed. Reading what they look like allocates
// nothing until something differs.
internal sealed partial class ElementTree<TMsg>
{
    /// <summary>The tree's tray icons, made by the first <c>TrayIcon</c>; null till then.</summary>
    internal TrayWork<TMsg>? Trays => _render.TrayWork;

    /// <summary>What the tree does for its tray icons, for <c>Ui.TrayIcon</c> to make.</summary>
    internal static TrayWork<TMsg> MakeTrayWork() => new TrayIcons();

    // What an icon and its menu look like, as a number that changes when either does. A submenu's own items are left
    // out: the page describes them only while it is open.
    private int LookOfTray(int node)
    {
        var hash = new HashCode();
        hash.Add(_pictures[node].PathId);
        ImageSource? picture = _images[node];
        hash.Add(picture?.Id ?? 0);
        hash.Add(picture?.State ?? ImageState.Loading);
        hash.Add(_nodes[node].HasClick);
        HashName(node, ref hash);
        HashItems(node, ref hash);
        return hash.ToHashCode();
    }

    private void HashItems(int node, ref HashCode hash)
    {
        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Overlay)
            {
                continue;
            }

            Role role = _nodes[child].Role;
            hash.Add(role);
            if (IsMenuEntry(role))
            {
                HashName(child, ref hash);
                hash.Add(_nodes[child].Disabled);
                hash.Add(_nodes[child].Shortcut);
                hash.Add(StateOf(child) & (SemanticState.Checked | SemanticState.Expandable));
            }
            else if (role != Role.Decoration)
            {
                HashItems(child, ref hash);
            }
        }
    }

    private void HashName(int node, ref HashCode hash)
    {
        if (_labels[node] is { } label)
        {
            hash.Add(string.GetHashCode(label));
        }
        else if (_labelLengths[node] > 0)
        {
            hash.Add(string.GetHashCode(_labelChars[node].AsSpan(0, _labelLengths[node])));
        }
        else
        {
            HashText(node, ref hash);
        }
    }

    // What a system menu shows a line for.
    private static bool IsMenuEntry(Role role) =>
        role is Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem or Role.Heading;

    private sealed class TrayIcons : TrayWork<TMsg>
    {
        // An icon the host was told of: its node, which element that was, and what it looked like.
        private record struct Shown(int Node, uint Made, int Look);

        private readonly List<Shown> _shown = [];
        private readonly List<int> _described = []; // by the last update
        private uint _update;

        public override void Described(int node, uint update)
        {
            if (_update != update)
            {
                _update = update;
                _described.Clear();
            }

            _described.Add(node);
        }

        public override void Tell(ElementTree<TMsg> tree, UiContext window)
        {
            if (window is not { Windows: { } windows, Window: { } owner })
            {
                return;
            }

            if (_update != tree._generation)
            {
                _described.Clear(); // the last update had none
            }

            // Those that went first: a new icon may be at the node of one of them.
            for (int index = _shown.Count - 1; index >= 0; index--)
            {
                Shown icon = _shown[index];
                if (!_described.Contains(icon.Node) || tree._nodes[icon.Node].Made != icon.Made)
                {
                    windows.HideTray(owner, icon.Node + 1);
                    _shown.RemoveAt(index);
                }
            }

            foreach (int node in _described)
            {
                int look = tree.LookOfTray(node);
                int index = IndexOf(node);
                if (index >= 0 && _shown[index].Look == look)
                {
                    continue;
                }

                var icon = new Shown(node, tree._nodes[node].Made, look);
                if (index < 0)
                {
                    _shown.Add(icon);
                }
                else
                {
                    _shown[index] = icon;
                }

                windows.ShowTray(owner, node + 1, new TrayLook(
                    tree.LabelOf(node) ?? "", tree._pictures[node].IconPath, tree._images[node],
                    tree._nodes[node].HasClick));
            }
        }

        private int IndexOf(int node)
        {
            for (int index = 0; index < _shown.Count; index++)
            {
                if (_shown[index].Node == node)
                {
                    return index;
                }
            }

            return -1;
        }
    }
}
