using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Every window's semantic tree as one, for accessibility: each window is a root (a frame named by its title). The
/// main window's visual ids are its own, so an app with one window reads exactly as its own tree; another window's
/// elements are each given an id of their own as they're first seen, from a count that only goes up, so an id a screen
/// reader kept from a window since closed reaches no other. Actions go to the window an id belongs to.
/// </summary>
internal sealed class WindowSemantics : ISemanticTree, ISemanticActions, IWindowFrames
{
    // Where the other windows' ids start: above any the main window's tree makes.
    private const int FirstShared = 1 << 24;
    private readonly List<AppWindow> _windows = [];

    // Each id given to an element of a window past the main one: its window and its id there.
    private readonly Dictionary<int, (AppWindow Window, int Local)> _shared = [];
    private AppWindow? _main;
    private int _nextShared = FirstShared;
    private long _structure;

    public void Add(AppWindow window)
    {
        if (_main == null && _windows.Count == 0)
        {
            _main = window;
        }
        else
        {
            window.SharedIds = [];
        }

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
        if (window.SharedIds is { } ids)
        {
            foreach (int id in ids.Values)
            {
                _shared.Remove(id);
            }

            ids.Clear();
        }

        if (window == _main)
        {
            _main = null;
        }

        _structure++;
    }

    // The id in the combined tree of the element with this id in the window's own tree.
    private int Combined(AppWindow window, int local)
    {
        if (window.SharedIds is not { } ids)
        {
            return local;
        }

        if (!ids.TryGetValue(local, out int id))
        {
            if (_nextShared == int.MaxValue)
            {
                throw new InvalidOperationException("Every accessible id has been given out.");
            }

            id = _nextShared++;
            ids.Add(local, id);
            _shared.Add(id, (window, local));
        }

        return id;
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

            IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
            int at = all.Count;
            bool focusHere = active == null || active == window; // only the active window's focus is the focus
            foreach (SemanticNode node in nodes)
            {
                bool root = node.Parent < 0;
                all.Add(node with
                {
                    VisualId = Combined(window, node.VisualId),
                    Parent = root ? -1 : node.Parent + at,
                    Name = root && node.Name.Length == 0 ? window.Title : node.Name,
                    State = focusHere ? node.State : node.State & ~SemanticState.Focused,
                    LabelledBy = node.LabelledBy == 0 ? 0 : Combined(window, node.LabelledBy),
                    DescribedBy = node.DescribedBy == 0 ? 0 : Combined(window, node.DescribedBy),
                });
            }

            if (nodes.Count > 0)
            {
                window.FrameId = Combined(window, nodes[0].VisualId);
            }
        }

        return all;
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
            return id < 0 ? -1 : Combined(window, id);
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

    private ISemanticActions? ActionsFor(int visualId, out int local)
    {
        if (_shared.TryGetValue(visualId, out (AppWindow Window, int Local) found))
        {
            local = found.Local;
            return found.Window.App.SemanticActions;
        }

        local = visualId;
        bool main = _main != null && visualId > 0 && visualId < FirstShared;
        return main ? _main!.App.SemanticActions : null;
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
    public bool ScrollIntoView(int visualId) => ActionsFor(visualId, out int id)?.ScrollIntoView(id) ?? false;
}
