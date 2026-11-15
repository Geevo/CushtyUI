using GpuCs.UI;

namespace GpuCs.Desktop;

/// <summary>
/// Every window's semantic tree as one, for accessibility: each window is a root (a frame named by its title),
/// and its visual ids are offset by <c>slot &lt;&lt; 24</c> so they stay unique. The main window has slot 0, so an
/// app with one window reads exactly as its own tree. Actions go to the window an id belongs to.
/// </summary>
internal sealed class WindowSemantics : ISemanticTree, ISemanticActions, IWindowFrames
{
    private const int SlotShift = 24, LocalMask = (1 << SlotShift) - 1;
    private readonly List<AppWindow> _windows = [];
    private long _structure;

    public void Add(AppWindow window)
    {
        int slot = 0;
        while (SlotTaken(slot)) slot++;
        window.Slot = slot;
        _windows.Add(window);
        _structure++;
    }

    public void Remove(AppWindow window)
    {
        if (_windows.Remove(window)) _structure++;
    }

    private bool SlotTaken(int slot)
    {
        foreach (AppWindow w in _windows)
            if (w.Slot == slot) return true;
        return false;
    }

    private AppWindow? Active
    {
        get
        {
            foreach (AppWindow w in _windows)
                if (w.IsActive) return w;
            return null;
        }
    }

    public IReadOnlyList<SemanticNode> GetSemantics()
    {
        var all = new List<SemanticNode>();
        AppWindow? active = Active;
        foreach (AppWindow w in _windows)
        {
            if (w.App.SemanticTree is not { } tree) continue;
            IReadOnlyList<SemanticNode> nodes = tree.GetSemantics();
            int at = all.Count, offset = w.Slot << SlotShift;
            bool focusHere = active == null || active == w; // only the active window's focus is the focus
            foreach (SemanticNode n in nodes)
            {
                bool root = n.Parent < 0;
                all.Add(n with
                {
                    VisualId = n.VisualId + offset,
                    Parent = root ? -1 : n.Parent + at,
                    Name = root && n.Name.Length == 0 ? w.Title : n.Name,
                    State = focusHere ? n.State : n.State & ~SemanticState.Focused,
                    LabelledBy = n.LabelledBy == 0 ? 0 : n.LabelledBy + offset,
                    DescribedBy = n.DescribedBy == 0 ? 0 : n.DescribedBy + offset,
                });
            }
            if (nodes.Count > 0) w.FrameId = nodes[0].VisualId + offset;
        }
        return all;
    }

    public int FocusedVisualId
    {
        get
        {
            AppWindow? w = Active ?? (_windows.Count > 0 ? _windows[0] : null);
            if (w?.App.SemanticTree is not { } tree) return -1;
            int id = tree.FocusedVisualId;
            return id < 0 ? -1 : id + (w.Slot << SlotShift);
        }
    }

    public long SemanticVersion
    {
        get
        {
            long v = _structure;
            foreach (AppWindow w in _windows)
                v = v * 1_000_003 + (w.App.SemanticTree?.SemanticVersion ?? 0) + (w.IsActive ? 7 : 0);
            return v;
        }
    }

    public int ActiveFrame => Active?.FrameId ?? -1;

    public (int X, int Y) FrameOrigin(int frameVisualId)
    {
        foreach (AppWindow w in _windows)
            if (w.FrameId == frameVisualId) return w.Origin;
        return default;
    }

    private ISemanticActions? ActionsFor(int visualId, out int local)
    {
        local = visualId & LocalMask;
        int slot = visualId >> SlotShift;
        foreach (AppWindow w in _windows)
            if (w.Slot == slot) return w.App.SemanticActions;
        return null;
    }

    public bool Focus(int visualId) => ActionsFor(visualId, out int id)?.Focus(id) ?? false;
    public bool Activate(int visualId) => ActionsFor(visualId, out int id)?.Activate(id) ?? false;
    public bool SetValue(int visualId, double value) => ActionsFor(visualId, out int id)?.SetValue(id, value) ?? false;
    public bool SetText(int visualId, string text) => ActionsFor(visualId, out int id)?.SetText(id, text) ?? false;
    public bool ReplaceText(int visualId, int start, int end, string text) => ActionsFor(visualId, out int id)?.ReplaceText(id, start, end, text) ?? false;
    public bool Select(int visualId, int anchor, int caret) => ActionsFor(visualId, out int id)?.Select(id, anchor, caret) ?? false;
    public bool Step(int visualId, int steps) => ActionsFor(visualId, out int id)?.Step(id, steps) ?? false;
    public bool Expand(int visualId, bool expand) => ActionsFor(visualId, out int id)?.Expand(id, expand) ?? false;
}
