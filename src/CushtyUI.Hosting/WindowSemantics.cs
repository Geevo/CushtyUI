namespace CushtyUI.Hosting;

/// <summary>
/// Every window's semantic tree as one, for accessibility: each window is a root (a frame named by its title). An
/// element of any window is given an id as it's first seen, from a count that only goes up, and keeps it while it
/// lives; a tree's own visual ids are used again for other elements once theirs are gone, so an id a screen reader
/// kept for an element since gone, or for one in a window since closed, reaches no other. Actions go to the element
/// an id was given to.
/// </summary>
internal sealed class WindowSemantics : ISemanticTree, ISemanticActions, IWindowFrames
{
    private readonly List<AppWindow> _windows = [];

    // Each id given: the element's window, its visual id there and which element at that id it is.
    private readonly Dictionary<int, (AppWindow Window, int Local, uint Made)> _given = [];
    private readonly List<(int Local, uint Made)> _gone = [];
    private int _nextId = 1;
    private long _structure;

    public void Add(AppWindow window)
    {
        _windows.Add(window);
        _structure++;
    }

    public void Remove(AppWindow window)
    {
        if (!_windows.Remove(window))
        {
            return;
        }

        // Its ids are forgotten, and never given again.
        foreach (int id in window.AccessibleIds.Values)
        {
            _given.Remove(id);
        }

        window.AccessibleIds.Clear();
        _structure++;
    }

    // The id in the combined tree of the element now at this visual id in the window's own tree.
    private int Combined(AppWindow window, ISemanticTree tree, int local)
    {
        uint made = tree.Identity(local);
        if (!window.AccessibleIds.TryGetValue((local, made), out int id))
        {
            if (_nextId == int.MaxValue)
            {
                throw new InvalidOperationException("Every accessible id has been given out.");
            }

            id = _nextId++;
            window.AccessibleIds.Add((local, made), id);
            _given.Add(id, (window, local, made));
        }

        return id;
    }

    // The window's ids for elements no longer in its tree are forgotten.
    private void ForgetGone(AppWindow window, ISemanticTree tree)
    {
        _gone.Clear();
        foreach ((int Local, uint Made) element in window.AccessibleIds.Keys)
        {
            if (tree.Identity(element.Local) != element.Made)
            {
                _gone.Add(element);
            }
        }

        foreach ((int Local, uint Made) element in _gone)
        {
            _given.Remove(window.AccessibleIds[element]);
            window.AccessibleIds.Remove(element);
        }
    }

    private AppWindow? Active
    {
        get
        {
            foreach (AppWindow window in _windows)
            {
                if (window.IsActive)
                {
                    return window;
                }
            }

            return null;
        }
    }

    public IReadOnlyList<SemanticNode> GetSemantics()
    {
        var all = new List<SemanticNode>();
        AppWindow? active = Active;
        foreach (AppWindow window in _windows)
        {
            if (window.App.SemanticTree is not { } tree)
            {
                continue;
            }

            ForgetGone(window, tree);
            IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
            int at = all.Count;
            bool focusHere = active == null || active == window; // only the active window's focus is the focus
            int[]? moved = PlacesPastTrays(nodes);
            foreach (SemanticNode node in nodes)
            {
                if (node.InTray)
                {
                    continue; // the system's own menu, which it reads out itself
                }

                bool root = node.Parent < 0;
                int parent = moved == null || root ? node.Parent : moved[node.Parent];
                all.Add(node with
                {
                    VisualId = Combined(window, tree, node.VisualId),
                    Parent = root ? -1 : parent + at,
                    Name = root && node.Name.Length == 0 ? window.Title : node.Name,
                    State = focusHere ? node.State : node.State & ~SemanticState.Focused,
                    LabelledBy = node.LabelledBy == 0 ? 0 : Combined(window, tree, node.LabelledBy),
                    DescribedBy = node.DescribedBy == 0 ? 0 : Combined(window, tree, node.DescribedBy),
                });
            }

            if (nodes.Count > 0)
            {
                window.FrameId = Combined(window, tree, nodes[0].VisualId);
            }
        }

        return all;
    }

    // Where each of a window's elements comes once those in the tray are left out; null with none there.
    private static int[]? PlacesPastTrays(IReadOnlyList<SemanticNode> nodes)
    {
        if (!nodes.Any(node => node.InTray))
        {
            return null;
        }

        int[] places = new int[nodes.Count];
        int place = 0;
        for (int index = 0; index < nodes.Count; index++)
        {
            places[index] = place;
            place += nodes[index].InTray ? 0 : 1;
        }

        return places;
    }

    public int FocusedVisualId
    {
        get
        {
            AppWindow? window = Active ?? (_windows.Count > 0 ? _windows[0] : null);
            if (window?.App.SemanticTree is not { } tree)
            {
                return -1;
            }

            int id = tree.FocusedVisualId;
            return id < 0 ? -1 : Combined(window, tree, id);
        }
    }

    public long SemanticVersion
    {
        get
        {
            long structure = _structure;
            foreach (AppWindow window in _windows)
            {
                // A prime spreads each window's part of the version; being active counts too.
                long version = window.App.SemanticTree?.SemanticVersion ?? 0;
                structure = (structure * 1_000_003) + version + (window.IsActive ? 7 : 0);
            }

            return structure;
        }
    }

    public int ActiveFrame => Active?.FrameId ?? -1;

    public (int X, int Y) FrameOrigin(int frameVisualId)
    {
        foreach (AppWindow window in _windows)
        {
            if (window.FrameId == frameVisualId)
            {
                return window.Origin;
            }
        }

        return default;
    }

    // The actions of the window whose element an id was given to, while that element lives.
    private ISemanticActions? ActionsFor(int visualId, out int local)
    {
        local = -1;
        if (!_given.TryGetValue(visualId, out (AppWindow Window, int Local, uint Made) given))
        {
            return null;
        }

        if (given.Window.App.SemanticTree is not { } tree || tree.Identity(given.Local) != given.Made)
        {
            return null;
        }

        local = given.Local;
        return given.Window.App.SemanticActions;
    }

    public bool Focus(int visualId) => ActionsFor(visualId, out int id)?.Focus(id) ?? false;
    public bool Activate(int visualId) => ActionsFor(visualId, out int id)?.Activate(id) ?? false;
    public bool SetValue(int visualId, double value) => ActionsFor(visualId, out int id)?.SetValue(id, value) ?? false;
    public bool SetText(int visualId, string text) => ActionsFor(visualId, out int id)?.SetText(id, text) ?? false;
    public bool ReplaceText(int visualId, int start, int end, string text)
        => ActionsFor(visualId, out int id)?.ReplaceText(id, start, end, text) ?? false;
    public bool Select(int visualId, int anchor, int caret)
        => ActionsFor(visualId, out int id)?.Select(id, anchor, caret) ?? false;
    public bool Step(int visualId, int steps) => ActionsFor(visualId, out int id)?.Step(id, steps) ?? false;
    public bool Expand(int visualId, bool expand) => ActionsFor(visualId, out int id)?.Expand(id, expand) ?? false;
    public bool SelectItem(int visualId, bool selected)
        => ActionsFor(visualId, out int id)?.SelectItem(id, selected) ?? false;
    public bool ScrollIntoView(int visualId) => ActionsFor(visualId, out int id)?.ScrollIntoView(id) ?? false;
}
