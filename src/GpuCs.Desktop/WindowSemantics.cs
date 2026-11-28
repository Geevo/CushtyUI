using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Every window's semantic tree as one, for accessibility: each window is a root (a frame named by its title),
/// and its visual ids are offset by <c>slot &lt;&lt; 24</c> so they stay unique. The main window has slot 0, so an
/// app with one window reads exactly as its own tree. Actions go to the window an id belongs to. A closed window's slot
/// is used again only once every other one has been, so an id a screen reader kept from it reaches no other window.
/// </summary>
internal sealed class WindowSemantics : ISemanticTree, ISemanticActions, IWindowFrames
{
    private const int SlotShift = 24, LocalMask = (1 << SlotShift) - 1;
    private const int Slots = 1 << (31 - SlotShift); // as many as fit in a positive id
    private readonly List<AppWindow> _windows = [];
    private long _structure;
    private int _nextSlot;

    public void Add(AppWindow window)
    {
        for (int tried = 0; tried < Slots; tried++)
        {
            int slot = (_nextSlot + tried) % Slots;
            if (!SlotTaken(slot))
            {
                window.Slot = slot;
                _nextSlot = (slot + 1) % Slots;
                _windows.Add(window);
                _structure++;
                return;
            }
        }

        throw new InvalidOperationException($"No more than {Slots} windows can be open at once.");
    }

    public void Remove(AppWindow window)
    {
        if (_windows.Remove(window))
        {
            _structure++;
        }
    }

    private bool SlotTaken(int slot)
    {
        foreach (AppWindow window in _windows)
        {
            if (window.Slot == slot)
            {
                return true;
            }
        }

        return false;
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
            int offset = window.Slot << SlotShift;
            bool focusHere = active == null || active == window; // only the active window's focus is the focus
            foreach (SemanticNode node in nodes)
            {
                bool root = node.Parent < 0;
                all.Add(node with
                {
                    VisualId = node.VisualId + offset,
                    Parent = root ? -1 : node.Parent + at,
                    Name = root && node.Name.Length == 0 ? window.Title : node.Name,
                    State = focusHere ? node.State : node.State & ~SemanticState.Focused,
                    LabelledBy = node.LabelledBy == 0 ? 0 : node.LabelledBy + offset,
                    DescribedBy = node.DescribedBy == 0 ? 0 : node.DescribedBy + offset,
                });
            }

            if (nodes.Count > 0)
            {
                window.FrameId = nodes[0].VisualId + offset;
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
            return id < 0 ? -1 : id + (window.Slot << SlotShift);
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
        local = visualId & LocalMask;
        int slot = visualId >> SlotShift;
        foreach (AppWindow window in _windows)
        {
            if (window.Slot == slot)
            {
                return window.App.SemanticActions;
            }
        }

        return null;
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
