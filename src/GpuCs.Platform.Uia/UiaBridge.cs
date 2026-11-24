using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using GpuCs.UI;

namespace GpuCs.Platform.Uia;

/// <summary>
/// Exposes an app's semantic tree to Windows' assistive technologies (Narrator, NVDA, Inspect, UI Automation clients) as UI
/// Automation providers: one per window, answered from <c>WM_GETOBJECT</c>, with each element a fragment of its window's tree
/// that has the patterns its role calls for (Invoke, Toggle, Value, RangeValue, SelectionItem, ExpandCollapse).
/// <para>
/// Threads: UI Automation calls a provider from threads of its own, so providers read an immutable snapshot of the tree that
/// the app thread builds after a commit, and actions are queued for the app thread, which runs them in <see cref="Pump"/>.
/// With no client attached the bridge costs nothing per frame: nothing is built until the first <c>WM_GETOBJECT</c>, and
/// <see cref="AfterCommit"/> returns at once while no client is listening.
/// </para>
/// </summary>
public sealed partial class UiaBridge : IDisposable
{
    private readonly ISemanticTree _tree;
    private readonly ISemanticActions _actions;
    private readonly Func<nint, int> _frameOf;
    private readonly Action _wake;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly Dictionary<int, UiaElement> _elements = [];
    private readonly Dictionary<int, nint> _windowOfRoot = [];
    private Snapshot _snapshot = Snapshot.Empty;
    private long _version = long.MinValue;
    private int _focused = -1;
    private bool _active;

    private UiaBridge(ISemanticTree tree, ISemanticActions actions, Func<nint, int> frameOf, Action wake)
    {
        (_tree, _actions, _frameOf, _wake) = (tree, actions, frameOf, wake);
    }

    /// <summary>
    /// A bridge for an app's windows. <paramref name="frameOf"/> gives the visual id of a window's root in the tree
    /// (-1 for a window that isn't one of ours); <paramref name="wake"/> is called from another thread when the app thread
    /// should call <see cref="Pump"/>. Null off Windows or with <c>GPUCS_ACCESSIBILITY=0</c>.
    /// </summary>
    public static UiaBridge? Start(ISemanticTree tree, ISemanticActions? actions, Func<nint, int> frameOf, Action wake)
    {
        if (!OperatingSystem.IsWindows() || actions == null) return null;
        if (Environment.GetEnvironmentVariable("GPUCS_ACCESSIBILITY") == "0") return null;
        return new UiaBridge(tree, actions, frameOf, wake);
    }

    /// <summary>
    /// A window's <c>WM_GETOBJECT</c>: true with <paramref name="result"/> to return when it asked for the UI Automation
    /// provider of a window of ours. Runs on the app thread, inside the window procedure.
    /// </summary>
    public bool TryHandleGetObject(nint window, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        if ((int)lParam != UiaNative.UiaRootObjectId) return false;
        int root = _frameOf(window);
        if (root < 0 && !Refresh(force: true)) return false;
        if (root < 0) root = _frameOf(window);
        if (root < 0) return false;
        if (!_active) { _active = true; Refresh(force: true); }
        // Written on the window's thread, read on UI Automation's: under the same lock as the elements.
        lock (_elements) _windowOfRoot[root] = window;
        result = UiaNative.UiaReturnRawElementProvider(window, wParam, lParam, ElementFor(root, window));
        return true;
    }

    // The provider of an element: one object for each, kept so that UI Automation sees the same one again.
    private UiaElement ElementFor(int visualId, nint window = 0)
    {
        lock (_elements)
        {
            if (!_elements.TryGetValue(visualId, out UiaElement? e))
            {
                bool root = window != 0 || _windowOfRoot.ContainsKey(visualId);
                e = root ? new UiaRootElement(this, visualId) : new UiaElement(this, visualId);
                _elements[visualId] = e;
            }
            return e;
        }
    }

    /// <summary>Runs what clients asked for, on the app thread.</summary>
    public void Pump()
    {
        while (_queue.TryDequeue(out Action? action)) action();
    }

    /// <summary>After a commit: describes the tree again when it changed, and announces a focus move to listening clients.</summary>
    public void AfterCommit()
    {
        if (!_active) return;
        Refresh(force: false);
    }

    // Presented bounds move without the version changing (scrolling, motion), so a client reading where an element is, or
    // whether it is on screen, would otherwise read where it was: after a commit the snapshot is also rebuilt when it is
    // older than this.
    private static readonly long MaxAge = System.Diagnostics.Stopwatch.Frequency / 10; // 100 ms
    private long _built;

    private bool Refresh(bool force)
    {
        long version = _tree.SemanticVersion, now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force && version == _version && now - _built < MaxAge) return true;
        _version = version;
        _built = now;
        IReadOnlyList<SemanticNode> nodes = _tree.GetSemantics();
        Volatile.Write(ref _snapshot, new Snapshot(nodes));
        int focused = _tree.FocusedVisualId;
        if (focused != _focused)
        {
            _focused = focused;
            if (focused >= 0 && _active && UiaNative.UiaClientsAreListening())
            {
                try { UiaNative.UiaRaiseAutomationEvent(ElementFor(focused), UiaNative.EventFocusChanged); }
                catch (COMException) { /* the element went away */ }
            }
        }
        return nodes.Count > 0;
    }

    // Queues work for the app thread.
    internal void Post(Action action)
    {
        _queue.Enqueue(action);
        _wake();
    }

    internal Snapshot Current => Volatile.Read(ref _snapshot);
    internal ISemanticActions Actions => _actions;
    internal UiaElement Element(int visualId) => ElementFor(visualId);
    internal bool WindowOf(int root, out nint window)
    {
        lock (_elements) return _windowOfRoot.TryGetValue(root, out window);
    }

    public void Dispose()
    {
        _active = false;
        lock (_elements) _elements.Clear();
    }

    /// <summary>An immutable description of the tree, with its links, for threads that aren't the app's.</summary>
    internal sealed class Snapshot
    {
        public static readonly Snapshot Empty = new([]);
        public readonly SemanticNode[] Nodes;
        public readonly int[] First, Last, Next, Previous;
        public readonly Dictionary<int, int> Index = [];

        public Snapshot(IReadOnlyList<SemanticNode> nodes)
        {
            Nodes = [.. nodes];
            int n = Nodes.Length;
            First = new int[n]; Last = new int[n]; Next = new int[n]; Previous = new int[n];
            Array.Fill(First, -1); Array.Fill(Last, -1); Array.Fill(Next, -1); Array.Fill(Previous, -1);
            for (int i = 0; i < n; i++)
            {
                Index[Nodes[i].VisualId] = i;
                int p = Nodes[i].Parent;
                if (p < 0 || p >= n) continue;
                if (First[p] < 0) First[p] = i;
                else { Next[Last[p]] = i; Previous[i] = Last[p]; }
                Last[p] = i;
            }
        }

        public bool TryGet(int visualId, out int index) => Index.TryGetValue(visualId, out index);

        public int RootOf(int index)
        {
            while (Nodes[index].Parent >= 0 && Nodes[index].Parent < Nodes.Length) index = Nodes[index].Parent;
            return index;
        }
    }
}

/// <summary>One element of the semantic tree as a UI Automation fragment with the patterns its role has.</summary>
[GeneratedComClass]
internal partial class UiaElement : IRawElementProviderSimple, IRawElementProviderFragment, IInvokeProvider, IToggleProvider,
    IValueProvider, IRangeValueProvider, ISelectionItemProvider, IExpandCollapseProvider
{
    protected readonly UiaBridge Bridge;
    protected readonly int Id;

    public UiaElement(UiaBridge bridge, int visualId) => (Bridge, Id) = (bridge, visualId);

    private static COMException Gone() => new("The element is gone.", unchecked((int)0x80040201)); // UIA_E_ELEMENTNOTAVAILABLE

    protected SemanticNode Node(out UiaBridge.Snapshot snapshot, out int index)
    {
        snapshot = Bridge.Current;
        if (!snapshot.TryGet(Id, out index)) throw Gone();
        return snapshot.Nodes[index];
    }

    protected SemanticNode Node() => Node(out _, out _);

    // ---- IRawElementProviderSimple ----
    public int GetProviderOptions() => UiaNative.ProviderOptionsServerSide;

    public virtual IRawElementProviderSimple? GetHostRawElementProvider() => null;

    public object? GetPatternProvider(int patternId)
    {
        Role role = Node().Role;
        return Supports(role, patternId) ? this : null;
    }

    private static bool Supports(Role role, int pattern) => pattern switch
    {
        UiaNative.PatternInvoke => role is Role.Button or Role.MenuItem or Role.Link,
        UiaNative.PatternToggle => role is Role.Checkbox or Role.Switch or Role.CheckMenuItem,
        UiaNative.PatternValue => role is Role.TextField or Role.PasswordText or Role.ComboBox or Role.SpinButton,
        UiaNative.PatternRangeValue => role is Role.Slider or Role.ProgressBar or Role.SpinButton or Role.Separator,
        UiaNative.PatternSelectionItem => role is Role.Option or Role.Tab or Role.RadioButton or Role.TableRow or Role.ListItem,
        UiaNative.PatternExpandCollapse => role is Role.ComboBox or Role.TreeItem or Role.MenuItem,
        _ => false,
    };

    public ComVariant GetPropertyValue(int propertyId)
    {
        SemanticNode n = Node();
        switch (propertyId)
        {
            case 30003: return ComVariant.Create(ControlType(n.Role));                       // ControlType
            case 30005: return ComVariant.Create(NameOf(n));                                 // Name
            case 30008: return ComVariant.Create(n.Is(SemanticState.Focused));               // HasKeyboardFocus
            case 30009: return ComVariant.Create(n.Is(SemanticState.Focusable));             // IsKeyboardFocusable
            case 30010: return ComVariant.Create(!n.Is(SemanticState.Disabled));             // IsEnabled
            case 30011: return ComVariant.Create(n.Key is int k ? "key-" + k.ToString(CultureInfo.InvariantCulture) : "id-" + (n.VisualId & 0xFFFFFF).ToString(CultureInfo.InvariantCulture));
            case 30012: return ComVariant.Create("GpuCs");                                   // ClassName
            case 30013: return n.Description.Length > 0 ? ComVariant.Create(n.Description) : default; // HelpText
            case 30016: return ComVariant.Create(true);                                      // IsControlElement
            case 30017: return ComVariant.Create(true);                                      // IsContentElement
            case 30019: return ComVariant.Create(n.Role == Role.PasswordText);               // IsPassword
            case 30022: return ComVariant.Create(!n.Is(SemanticState.Visible));              // IsOffscreen
            case 30024: return ComVariant.Create("GpuCs");                                   // FrameworkId
            case 30002: return ComVariant.Create(Environment.ProcessId);                     // ProcessId
            case 30004: return ComVariant.Create(n.Role.ToString().ToLowerInvariant());      // LocalizedControlType
            default: return default;                                                         // not supported
        }
    }

    // A table row is named from its cells, as Windows' own lists and grids name their rows; a menu bar with no name is the
    // "Menu bar". Everything else has its own.
    private string NameOf(SemanticNode n)
    {
        if (n.Name.Length > 0) return n.Name;
        if (n.Role == Role.MenuBar) return "Menu bar";
        if (n.Role != Role.TableRow) return "";
        UiaBridge.Snapshot s = Bridge.Current;
        if (!s.TryGet(n.VisualId, out int row)) return "";
        var text = new System.Text.StringBuilder();
        for (int c = s.First[row]; c >= 0; c = s.Next[c])
        {
            string cell = s.Nodes[c].Name;
            if (cell.Length == 0) continue;
            if (text.Length > 0) text.Append(", ");
            text.Append(cell);
        }
        return text.ToString();
    }

    private static int ControlType(Role role) => role switch
    {
        Role.Window or Role.Dialog or Role.Alert => 50032,
        Role.Popup => 50033,
        Role.Text or Role.Heading or Role.Notification or Role.Tooltip => role == Role.Tooltip ? 50022 : 50020,
        Role.Button or Role.Switch => 50000,
        Role.Checkbox or Role.CheckMenuItem => role == Role.Checkbox ? 50002 : 50011,
        Role.Slider => 50015,
        Role.TextField or Role.PasswordText => 50004,
        Role.List or Role.ListBox => 50008,
        Role.Option or Role.ListItem => 50007,
        Role.ScrollView or Role.TabPanel => 50033,
        Role.Menu => 50009,
        Role.MenuItem => 50011,
        Role.MenuBar => 50010,
        Role.Image => 50006,
        Role.Link => 50005,
        Role.RadioButton => 50013,
        Role.RadioGroup or Role.Group => 50026,
        Role.ComboBox => 50003,
        Role.TabList => 50018,
        Role.Tab => 50019,
        Role.ProgressBar => 50012,
        Role.Separator => 50015,
        Role.Tree => 50023,
        Role.TreeItem => 50024,
        Role.Table => 50036,
        Role.TableRow => 50029,
        Role.TableCell => 50020,
        Role.ColumnHeader => 50035,
        Role.SpinButton => 50016,
        Role.Status => 50017,
        Role.ToolBar => 50021,
        _ => 50025,
    };

    // ---- IRawElementProviderFragment ----
    public IRawElementProviderFragment? Navigate(int direction)
    {
        Node(out UiaBridge.Snapshot s, out int i);
        int target = direction switch
        {
            0 => s.Nodes[i].Parent,   // Parent
            1 => s.Next[i],           // NextSibling
            2 => s.Previous[i],       // PreviousSibling
            3 => s.First[i],          // FirstChild
            4 => s.Last[i],           // LastChild
            _ => -1,
        };
        if (target < 0 || target >= s.Nodes.Length) return null;
        return Bridge.Element(s.Nodes[target].VisualId);
    }

    public nint GetRuntimeId() => UiaNative.IntArray([3 /* UiaAppendRuntimeId */, Id]);

    public UiaRect GetBoundingRectangle()
    {
        SemanticNode n = Node(out UiaBridge.Snapshot s, out int i);
        int root = s.Nodes[s.RootOf(i)].VisualId;
        if (!Bridge.WindowOf(root, out nint window)) return default;
        return Screen(window, n.Bounds);
    }

    // A window-relative rectangle in logical px as a screen one in physical px.
    private static unsafe UiaRect Screen(nint window, RectF b)
    {
        UiaWin.Point origin = default;
        UiaWin.ClientToScreen(window, &origin);
        double scale = UiaWin.GetDpiForWindow(window) / 96.0;
        return new UiaRect { Left = origin.X + b.X * scale, Top = origin.Y + b.Y * scale, Width = b.Width * scale, Height = b.Height * scale };
    }

    public nint GetEmbeddedFragmentRoots() => 0;

    public void SetFocus() { int id = Id; Bridge.Post(() => Bridge.Actions.Focus(id)); }

    public virtual IRawElementProviderFragmentRoot? GetFragmentRoot()
    {
        Node(out UiaBridge.Snapshot s, out int i);
        return Bridge.Element(s.Nodes[s.RootOf(i)].VisualId) as IRawElementProviderFragmentRoot;
    }

    // ---- patterns ----
    public void Invoke() { int id = Id; Bridge.Post(() => Bridge.Actions.Activate(id)); }

    public void Toggle() { int id = Id; Bridge.Post(() => Bridge.Actions.Activate(id)); }

    public int GetToggleState()
    {
        SemanticNode n = Node();
        return n.Is(SemanticState.Mixed) ? 2 : n.Is(SemanticState.Checked) ? 1 : 0;
    }

    void IValueProvider.SetValue(string value)
    {
        int id = Id;
        SemanticNode n = Node();
        if (n.Role is Role.TextField) Bridge.Post(() => Bridge.Actions.SetText(id, value));
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) Bridge.Post(() => Bridge.Actions.SetValue(id, d));
    }

    public string GetValue() => Node().Value ?? "";

    // A text field's text, or a spin button's, can be set; other values (a combo box's, a password's) are read only.
    bool IValueProvider.GetIsReadOnly() => Node() is { Role: not (Role.TextField or Role.SpinButton) } || Node().Is(SemanticState.Disabled);

    // A slider or splitter can be moved, a progress bar can't.
    bool IRangeValueProvider.GetIsReadOnly() => Node() is { Role: Role.ProgressBar } || Node().Is(SemanticState.Disabled);

    void IRangeValueProvider.SetValue(double value) { int id = Id; Bridge.Post(() => Bridge.Actions.SetValue(id, value)); }

    double IRangeValueProvider.GetValue()
    {
        SemanticNode n = Node();
        return double.TryParse(n.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
    }

    public double GetMaximum() => Node().Max;
    public double GetMinimum() => Node().Min;
    public double GetLargeChange() => Math.Max(Node().Step, (Node().Max - Node().Min) / 10);
    public double GetSmallChange() => Node().Step;

    public void Select() { if (!GetIsSelected()) { int id = Id; Bridge.Post(() => Bridge.Actions.Activate(id)); } }
    public void AddToSelection() => Select();
    public void RemoveFromSelection() { }

    public bool GetIsSelected()
    {
        SemanticNode n = Node();
        return n.Is(SemanticState.Selected) || n.Role == Role.RadioButton && n.Is(SemanticState.Checked);
    }

    public IRawElementProviderSimple? GetSelectionContainer()
    {
        Node(out UiaBridge.Snapshot s, out int i);
        int p = s.Nodes[i].Parent;
        return p < 0 ? null : Bridge.Element(s.Nodes[p].VisualId);
    }

    public void Expand() { int id = Id; Bridge.Post(() => Bridge.Actions.Expand(id, true)); }
    public void Collapse() { int id = Id; Bridge.Post(() => Bridge.Actions.Expand(id, false)); }

    public int GetExpandCollapseState()
    {
        SemanticNode n = Node();
        return n.Is(SemanticState.Expanded) ? 1 : n.Is(SemanticState.Expandable) ? 0 : 3;
    }
}

/// <summary>A window's root: also the fragment root, hosted by the window's own provider (its title bar, borders and menu).</summary>
[GeneratedComClass]
internal sealed partial class UiaRootElement : UiaElement, IRawElementProviderFragmentRoot
{
    public UiaRootElement(UiaBridge bridge, int visualId) : base(bridge, visualId) { }

    public override IRawElementProviderSimple? GetHostRawElementProvider()
    {
        if (!Bridge.WindowOf(Id, out nint window)) return null;
        return UiaNative.UiaHostProviderFromHwnd(window, out IRawElementProviderSimple? host) == 0 ? host : null;
    }

    public override IRawElementProviderFragmentRoot? GetFragmentRoot() => this;

    public IRawElementProviderFragment? ElementProviderFromPoint(double x, double y)
    {
        UiaBridge.Snapshot s = Bridge.Current;
        if (!Bridge.WindowOf(Id, out nint window) || !s.TryGet(Id, out int root)) return null;
        // The deepest visible element whose box holds the point, later siblings (drawn on top) first.
        int best = -1;
        for (int i = 0; i < s.Nodes.Length; i++)
        {
            SemanticNode n = s.Nodes[i];
            if (s.RootOf(i) != root || !n.Is(SemanticState.Visible)) continue;
            UiaRect r = ScreenRect(window, n.Bounds);
            if (x >= r.Left && x < r.Left + r.Width && y >= r.Top && y < r.Top + r.Height && (best < 0 || n.Depth >= s.Nodes[best].Depth)) best = i;
        }
        return best < 0 ? null : Bridge.Element(s.Nodes[best].VisualId);
    }

    private static unsafe UiaRect ScreenRect(nint window, RectF b)
    {
        UiaWin.Point origin = default;
        UiaWin.ClientToScreen(window, &origin);
        double scale = UiaWin.GetDpiForWindow(window) / 96.0;
        return new UiaRect { Left = origin.X + b.X * scale, Top = origin.Y + b.Y * scale, Width = b.Width * scale, Height = b.Height * scale };
    }

    public IRawElementProviderFragment? GetFocus()
    {
        int focused = Bridge.Current.Nodes.Length == 0 ? -1 : FocusedId();
        return focused < 0 ? null : Bridge.Element(focused);
    }

    private int FocusedId()
    {
        UiaBridge.Snapshot s = Bridge.Current;
        for (int i = 0; i < s.Nodes.Length; i++)
            if (s.Nodes[i].Is(SemanticState.Focused)) return s.Nodes[i].VisualId;
        return -1;
    }
}

internal static unsafe partial class UiaWin
{
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ClientToScreen(nint window, Point* point);
    [LibraryImport("user32.dll")] public static partial uint GetDpiForWindow(nint window);
}
