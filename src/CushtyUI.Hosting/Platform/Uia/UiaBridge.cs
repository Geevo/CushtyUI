using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace CushtyUI.Platform.Uia;

/// <summary>
/// Exposes an app's semantic tree to Windows' assistive technologies (Narrator, NVDA, Inspect, UI Automation clients)
/// as UI Automation providers: one per window, answered from <c>WM_GETOBJECT</c>, with each element a fragment of its
/// window's tree that has the patterns its role calls for (Invoke, Toggle, Value, RangeValue, SelectionItem,
/// ExpandCollapse).
/// <para>
/// Threads: UI Automation calls a provider from threads of its own, so providers read an immutable snapshot of the tree
/// that the app thread builds after a commit, and actions are queued for the app thread, which runs them in
/// <see cref="Pump"/>. With no client attached the bridge costs nothing per frame: nothing is built until the first
/// <c>WM_GETOBJECT</c>, and <see cref="AfterCommit"/> returns at once while no client is listening.
/// </para>
/// </summary>
internal sealed partial class UiaBridge : IDisposable
{
    private readonly ISemanticTree _tree;
    private readonly Func<nint, int> _frameOf;
    private readonly Action _wake;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly Dictionary<int, UiaElement> _elements = [];
    private readonly Dictionary<int, nint> _windowOfRoot = [];
    private Snapshot _snapshot = Snapshot.Empty;
    private long _version = long.MinValue;
    private int _focused = -1;
    private bool _active;

    internal UiaBridge(ISemanticTree tree, ISemanticActions actions, Func<nint, int> frameOf, Action wake)
    {
        (_tree, Actions, _frameOf, _wake) = (tree, actions, frameOf, wake);
    }

    /// <summary>
    /// A bridge for an app's windows. <paramref name="frameOf"/> gives the visual id of a window's root in the tree
    /// (-1 for a window that isn't one of ours); <paramref name="wake"/> is called from another thread when the app
    /// thread should call <see cref="Pump"/>. Null off Windows or with <c>CUSHTY_ACCESSIBILITY=0</c>.
    /// </summary>
    public static UiaBridge? Start(ISemanticTree tree, ISemanticActions? actions, Func<nint, int> frameOf, Action wake)
    {
        if (!OperatingSystem.IsWindows() || actions == null)
        {
            return null;
        }

        if (Environment.GetEnvironmentVariable("CUSHTY_ACCESSIBILITY") == "0")
        {
            return null;
        }

        return new UiaBridge(tree, actions, frameOf, wake);
    }

    /// <summary>
    /// A window's <c>WM_GETOBJECT</c>: true with <paramref name="result"/> to return when it asked for the UI
    /// Automation provider of a window of ours. Runs on the app thread, inside the window procedure.
    /// </summary>
    public bool TryHandleGetObject(nint window, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        if ((int)lParam != UiaNative.UiaRootObjectId)
        {
            return false;
        }

        int root = _frameOf(window);
        if (root < 0 && !Refresh(force: true))
        {
            return false;
        }

        if (root < 0)
        {
            root = _frameOf(window);
        }

        if (root < 0)
        {
            return false;
        }

        if (!_active)
        {
            _active = true;
            Refresh(force: true);
        }

        // Written on the window's thread, read on UI Automation's: under the same lock as the elements.
        lock (_elements)
        {
            _windowOfRoot[root] = window;
        }

        result = UiaNative.UiaReturnRawElementProvider(window, wParam, lParam, ElementFor(root, window));
        return true;
    }

    // The provider of an element: one object for each, kept so that UI Automation sees the same one again. A window's
    // root (a node with no parent, or one a window has said is its own) is a fragment root, even when it was first
    // asked for through another element, a focus query, say, before its window had said so.
    private UiaElement ElementFor(int visualId, nint window = 0)
    {
        lock (_elements)
        {
            bool root = window != 0 || _windowOfRoot.ContainsKey(visualId) || IsRoot(visualId);
            bool found = _elements.TryGetValue(visualId, out UiaElement? element);
            if (!found || (root && element is not UiaRootElement))
            {
                element = root ? new UiaRootElement(this, visualId) : new UiaElement(this, visualId);
                _elements[visualId] = element;
            }

            return element!;
        }
    }

    private bool IsRoot(int visualId)
    {
        Snapshot snapshot = Current;
        return snapshot.TryGet(visualId, out int index) && snapshot.Nodes[index].Parent < 0;
    }

    /// <summary>Runs what clients asked for, on the app thread.</summary>
    public void Pump()
    {
        while (_queue.TryDequeue(out Action? action))
        {
            action();
        }
    }

    /// <summary>
    /// After a commit: describes the tree again when it changed, and announces a focus move to listening clients.
    /// </summary>
    public void AfterCommit()
    {
        if (!_active)
        {
            return;
        }

        Refresh(force: false);
    }

    // Presented bounds move without the version changing (scrolling, motion), so a client reading where an element
    // is, or whether it is on screen, would otherwise read where it was: after a commit the snapshot is also rebuilt
    // when it is older than this.
    private static readonly long MaxAge = System.Diagnostics.Stopwatch.Frequency / 10; // 100 ms
    private long _built;

    internal bool Refresh(bool force)
    {
        long version = _tree.SemanticVersion;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force && version == _version && now - _built < MaxAge)
        {
            return true;
        }

        _version = version;
        _built = now;
        IReadOnlyList<SemanticNode> nodes = _tree.GetSemantics();
        var snapshot = new Snapshot(nodes);
        Volatile.Write(ref _snapshot, snapshot);
        ForgetGone(snapshot);
        int focused = _tree.FocusedVisualId;
        if (focused != _focused)
        {
            _focused = focused;
            if (focused >= 0 && _active && UiaNative.UiaClientsAreListening())
            {
                try
                {
                    UiaNative.UiaRaiseAutomationEvent(ElementFor(focused), UiaNative.EventFocusChanged);
                }
                catch (COMException) { /* the element went away */ }
            }
        }

        return nodes.Count > 0;
    }

    // The providers of elements no longer in the tree are let go: an element's id isn't given to another, so one
    // gone stays gone, and a client still holding its provider is told so (Gone) as it reads it.
    private readonly List<int> _gone = [];

    private void ForgetGone(Snapshot snapshot)
    {
        lock (_elements)
        {
            _gone.Clear();
            foreach (int visualId in _elements.Keys)
            {
                if (!snapshot.TryGet(visualId, out _))
                {
                    _gone.Add(visualId);
                }
            }

            foreach (int visualId in _gone)
            {
                _elements.Remove(visualId);
                _windowOfRoot.Remove(visualId);
            }
        }
    }

    /// <summary>How many elements' providers the bridge holds.</summary>
    internal int ProviderCount
    {
        get
        {
            lock (_elements)
            {
                return _elements.Count;
            }
        }
    }

    // Queues work for the app thread.
    internal void Post(Action action)
    {
        _queue.Enqueue(action);
        _wake();
    }

    internal Snapshot Current => Volatile.Read(ref _snapshot);
    internal ISemanticActions Actions { get; }
    internal UiaElement Element(int visualId) => ElementFor(visualId);

    internal bool WindowOf(int root, out nint window)
    {
        lock (_elements)
        {
            return _windowOfRoot.TryGetValue(root, out window);
        }
    }

    public void Dispose()
    {
        _active = false;
        lock (_elements)
        {
            _elements.Clear();
        }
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
            int count = Nodes.Length;
            First = new int[count];
            Last = new int[count];
            Next = new int[count];
            Previous = new int[count];
            Array.Fill(First, -1);
            Array.Fill(Last, -1);
            Array.Fill(Next, -1);
            Array.Fill(Previous, -1);
            for (int i = 0; i < count; i++)
            {
                Index[Nodes[i].VisualId] = i;
                int parent = Nodes[i].Parent;
                if (parent < 0 || parent >= count)
                {
                    continue;
                }

                if (First[parent] < 0)
                {
                    First[parent] = i;
                }
                else
                {
                    Next[Last[parent]] = i;
                    Previous[i] = Last[parent];
                }

                Last[parent] = i;
            }
        }

        public bool TryGet(int visualId, out int index) => Index.TryGetValue(visualId, out index);

        public int RootOf(int index)
        {
            while (Nodes[index].Parent >= 0 && Nodes[index].Parent < Nodes.Length)
            {
                index = Nodes[index].Parent;
            }

            return index;
        }
    }
}

/// <summary>One element of the semantic tree as a UI Automation fragment with the patterns its role has.</summary>
[GeneratedComClass]
internal partial class UiaElement : IRawElementProviderSimple, IRawElementProviderFragment, IInvokeProvider,
    IToggleProvider, IValueProvider, IRangeValueProvider, ISelectionItemProvider, IExpandCollapseProvider
{
    protected readonly UiaBridge Bridge;
    protected readonly int Id;

    public UiaElement(UiaBridge bridge, int visualId)
    {
        (Bridge, Id) = (bridge, visualId);
    }

    private const int ElementNotAvailable = unchecked((int)0x80040201); // UIA_E_ELEMENTNOTAVAILABLE

    private static COMException Gone() => new("The element is gone.", ElementNotAvailable);

    protected SemanticNode Node(out UiaBridge.Snapshot snapshot, out int index)
    {
        snapshot = Bridge.Current;
        if (!snapshot.TryGet(Id, out index))
        {
            throw Gone();
        }

        return snapshot.Nodes[index];
    }

    protected SemanticNode Node() => Node(out _, out _);

    // ---- IRawElementProviderSimple ----
    public int GetProviderOptions() => UiaNative.ProviderOptionsServerSide;

    public virtual IRawElementProviderSimple? GetHostRawElementProvider() => null;

    public object? GetPatternProvider(int patternId)
    {
        SemanticNode node = Node();
        return Supports(node.Role, patternId) || Expands(node, patternId) ? this : null;
    }

    // Anything the tree says expands (an expander's header, a button the app marks Expanded) can say whether it is.
    private static bool Expands(SemanticNode node, int pattern)
        => pattern == UiaNative.PatternExpandCollapse && node.Is(SemanticState.Expandable);

    private static bool Supports(Role role, int pattern) => pattern switch
    {
        UiaNative.PatternInvoke => role is Role.Button or Role.MenuItem or Role.Link,
        UiaNative.PatternToggle => role is Role.Checkbox or Role.Switch or Role.CheckMenuItem,
        UiaNative.PatternValue => role is Role.TextField or Role.PasswordText or Role.ComboBox or Role.SpinButton,
        UiaNative.PatternRangeValue => role is Role.Slider or Role.ProgressBar or Role.SpinButton or Role.Separator,
        UiaNative.PatternSelectionItem
            => role is Role.Option or Role.Tab or Role.RadioButton or Role.RadioMenuItem or Role.TableRow
                or Role.ListItem,
        UiaNative.PatternExpandCollapse => role is Role.ComboBox or Role.TreeItem or Role.MenuItem,
        _ => false,
    };

    // The Windows locale id of the language an element's words are in, its own or the app's; 0 for one Windows
    // doesn't know (a pseudo language), which a screen reader reads in its own voice.
    private static int CultureOf(SemanticNode node) =>
        UiaNative.LocaleNameToLCID(node.Language ?? AppLanguage.Shown, 0);

    public ComVariant GetPropertyValue(int propertyId)
    {
        SemanticNode node = Node();
        return propertyId switch
        {
            30003 => ComVariant.Create(ControlType(node.Role)), // ControlType
            30005 => ComVariant.Create(NameOf(node)), // Name
            30008 => ComVariant.Create(node.Is(SemanticState.Focused)), // HasKeyboardFocus
            30009 => ComVariant.Create(node.Is(SemanticState.Focusable)), // IsKeyboardFocusable
            30010 => ComVariant.Create(!node.Is(SemanticState.Disabled)), // IsEnabled
            30011 => ComVariant.Create(AutomationId(node)), // AutomationId
            30012 => ComVariant.Create("CushtyUI"), // ClassName
            30013 => node.Description.Length > 0 ? ComVariant.Create(node.Description) : default, // HelpText
            30015 => ComVariant.Create(CultureOf(node)), // Culture: the language its words are in, as an LCID
            30016 => ComVariant.Create(true), // IsControlElement
            30017 => ComVariant.Create(true), // IsContentElement
            30019 => ComVariant.Create(node.Role == Role.PasswordText), // IsPassword
            30022 => ComVariant.Create(!node.Is(SemanticState.Visible)), // IsOffscreen
            30024 => ComVariant.Create("CushtyUI"), // FrameworkId
            30002 => ComVariant.Create(Environment.ProcessId), // ProcessId
            30004 => ComVariant.Create(node.Role.ToString().ToLowerInvariant()), // LocalizedControlType
            30157 => Landmark(node.Role) is > 0 and int kind ? ComVariant.Create(kind) : default, // LandmarkType
            30158 => Landmark(node.Role) == CustomLandmark // LocalizedLandmarkType, for one UIA has no number for
                ? ComVariant.Create(node.Role == Role.Region ? "region" : "complementary")
                : default,
            30101 => AriaRole(node.Role) is { } aria ? ComVariant.Create(aria) : default, // AriaRole
            30173 => node.Role == Role.Heading && node.Level is > 0 and < 10
                ? ComVariant.Create(HeadingLevelNone + node.Level) // HeadingLevel: HeadingLevel1 is 80051
                : default,
            _ => default, // not supported
        };
    }

    // UIA's HeadingLevel_None; HeadingLevel1 to 9 follow it.
    private const int HeadingLevelNone = 80050;

    // An element's key when it has one, else its visual id.
    private static string AutomationId(SemanticNode node)
    {
        if (node.Key is int key)
        {
            return "key-" + key.ToString(CultureInfo.InvariantCulture);
        }

        return "id-" + node.VisualId.ToString(CultureInfo.InvariantCulture);
    }

    // A table row is named from its cells, as Windows' own lists and grids name their rows; a menu bar with no name is
    // the "Menu bar". Everything else has its own.
    private string NameOf(SemanticNode node)
    {
        if (node.Name.Length > 0)
        {
            return node.Name;
        }

        if (node.Role == Role.MenuBar)
        {
            return "Menu bar";
        }

        if (node.Role != Role.TableRow)
        {
            return "";
        }

        UiaBridge.Snapshot snapshot = Bridge.Current;
        if (!snapshot.TryGet(node.VisualId, out int row))
        {
            return "";
        }

        var text = new System.Text.StringBuilder();
        for (int child = snapshot.First[row]; child >= 0; child = snapshot.Next[child])
        {
            string cell = snapshot.Nodes[child].Name;
            if (cell.Length == 0)
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(", ");
            }

            text.Append(cell);
        }

        return text.ToString();
    }

    private const int CustomLandmark = 80000;

    // UIA's landmark type ids: main and navigation have their own, region and complementary are custom, named by
    // LocalizedLandmarkType.
    private static int Landmark(Role role) => role switch
    {
        Role.Main => 80002,
        Role.Navigation => 80003,
        Role.Region or Role.Complementary => CustomLandmark,
        _ => 0,
    };

    // The ARIA role of what UIA has no control type for, which Narrator reads ("article", "log").
    private static string? AriaRole(Role role) => role switch
    {
        Role.Main => "main",
        Role.Navigation => "navigation",
        Role.Region => "region",
        Role.Complementary => "complementary",
        Role.Article => "article",
        Role.Log => "log",
        _ => null,
    };

    private static int ControlType(Role role) => role switch
    {
        Role.Window or Role.Dialog or Role.Alert => 50032,
        Role.Popup => 50033,
        Role.Tooltip => 50022,
        Role.Text or Role.Heading or Role.Notification => 50020,
        Role.Button or Role.Switch => 50000,
        Role.Checkbox => 50002,
        Role.CheckMenuItem or Role.RadioMenuItem => 50011,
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
        Role.RadioGroup or Role.Group or Role.BlockQuote => 50026,
        Role.Main or Role.Navigation or Role.Region or Role.Complementary or Role.Article or Role.Log => 50026,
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
        Role.Document => 50030,
        _ => 50025,
    };

    // ---- IRawElementProviderFragment ----
    public IRawElementProviderFragment? Navigate(int direction)
    {
        Node(out UiaBridge.Snapshot snapshot, out int index);
        int target = direction switch
        {
            0 => snapshot.Nodes[index].Parent,   // Parent
            1 => snapshot.Next[index],           // NextSibling
            2 => snapshot.Previous[index],       // PreviousSibling
            3 => snapshot.First[index],          // FirstChild
            4 => snapshot.Last[index],           // LastChild
            _ => -1,
        };
        if (target < 0 || target >= snapshot.Nodes.Length)
        {
            return null;
        }

        return Bridge.Element(snapshot.Nodes[target].VisualId);
    }

    public nint GetRuntimeId() => UiaNative.IntArray([3 /* UiaAppendRuntimeId */, Id]);

    public UiaRect GetBoundingRectangle()
    {
        SemanticNode node = Node(out UiaBridge.Snapshot snapshot, out int index);
        int root = snapshot.Nodes[snapshot.RootOf(index)].VisualId;
        if (!Bridge.WindowOf(root, out nint window))
        {
            return default;
        }

        return UiaWin.OnScreen(window, node.Bounds);
    }

    public nint GetEmbeddedFragmentRoots() => 0;

    public void SetFocus()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.Focus(id));
    }

    public virtual IRawElementProviderFragmentRoot? GetFragmentRoot()
    {
        Node(out UiaBridge.Snapshot snapshot, out int index);
        return Bridge.Element(snapshot.Nodes[snapshot.RootOf(index)].VisualId) as IRawElementProviderFragmentRoot;
    }

    // ---- patterns ----
    public void Invoke()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.Activate(id));
    }

    public void Toggle()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.Activate(id));
    }

    public int GetToggleState()
    {
        // ToggleState: Off 0, On 1, Indeterminate 2.
        SemanticNode node = Node();
        if (node.Is(SemanticState.Mixed))
        {
            return 2;
        }

        return node.Is(SemanticState.Checked) ? 1 : 0;
    }

    void IValueProvider.SetValue(string value)
    {
        int id = Id;
        SemanticNode node = Node();
        if (node.Role is Role.TextField)
        {
            Bridge.Post(() => Bridge.Actions.SetText(id, value));
        }
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            Bridge.Post(() => Bridge.Actions.SetValue(id, number));
        }
    }

    public string GetValue() => Node().Value ?? "";

    // A text field's text, or a spin button's, can be set; other values (a combo box's, a password's) are read only.
    bool IValueProvider.GetIsReadOnly()
        => Node() is { Role: not (Role.TextField or Role.SpinButton) }
            || Node().Is(SemanticState.Disabled)
            || Node().Is(SemanticState.ReadOnly);

    // A slider or splitter can be moved, a progress bar can't.
    bool IRangeValueProvider.GetIsReadOnly()
        => Node() is { Role: Role.ProgressBar }
            || Node().Is(SemanticState.Disabled)
            || Node().Is(SemanticState.ReadOnly);

    void IRangeValueProvider.SetValue(double value)
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.SetValue(id, value));
    }

    // The value as a number when the tree gives one (a slider's text may be "62 %"), else its text read as one.
    double IRangeValueProvider.GetValue()
    {
        SemanticNode node = Node();
        if (!double.IsNaN(node.Number))
        {
            return node.Number;
        }

        bool parsed = double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
        return parsed ? number : 0;
    }

    public double GetMaximum() => Node().Max;

    public double GetMinimum() => Node().Min;

    public double GetLargeChange() => Math.Max(Node().Step, (Node().Max - Node().Min) / 10);

    public double GetSmallChange() => Node().Step;

    public void Select()
    {
        if (!GetIsSelected())
        {
            int id = Id;
            Bridge.Post(() => Bridge.Actions.Activate(id));
        }
    }

    // A table's row joins the rows selected, the rest kept; an item whose list selects one only is selected alone.
    public void AddToSelection()
    {
        int id = Id;
        bool selected = GetIsSelected();
        Bridge.Post(() =>
        {
            if (!Bridge.Actions.SelectItem(id, true) && !selected)
            {
                Bridge.Actions.Activate(id);
            }
        });
    }

    // A table's row leaves the selection; a list that selects one item keeps it.
    public void RemoveFromSelection()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.SelectItem(id, false));
    }

    public bool GetIsSelected()
    {
        SemanticNode node = Node();
        return node.Is(SemanticState.Selected)
            || (node.Role is Role.RadioButton or Role.RadioMenuItem && node.Is(SemanticState.Checked));
    }

    public IRawElementProviderSimple? GetSelectionContainer()
    {
        Node(out UiaBridge.Snapshot snapshot, out int index);
        int parent = snapshot.Nodes[index].Parent;
        return parent < 0 ? null : Bridge.Element(snapshot.Nodes[parent].VisualId);
    }

    public void Expand()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.Expand(id, true));
    }

    public void Collapse()
    {
        int id = Id;
        Bridge.Post(() => Bridge.Actions.Expand(id, false));
    }

    public int GetExpandCollapseState()
    {
        // ExpandCollapseState: Collapsed 0, Expanded 1, LeafNode 3.
        SemanticNode node = Node();
        if (node.Is(SemanticState.Expanded))
        {
            return 1;
        }

        return node.Is(SemanticState.Expandable) ? 0 : 3;
    }
}

/// <summary>
/// A window's root: also the fragment root, hosted by the window's own provider (its title bar, borders and menu).
/// </summary>
[GeneratedComClass]
internal sealed partial class UiaRootElement(UiaBridge bridge, int visualId)
    : UiaElement(bridge, visualId), IRawElementProviderFragmentRoot
{
    public override IRawElementProviderSimple? GetHostRawElementProvider()
    {
        if (!Bridge.WindowOf(Id, out nint window))
        {
            return null;
        }

        return UiaNative.UiaHostProviderFromHwnd(window, out IRawElementProviderSimple? host) == 0 ? host : null;
    }

    public override IRawElementProviderFragmentRoot? GetFragmentRoot() => this;

    public IRawElementProviderFragment? ElementProviderFromPoint(double x, double y)
    {
        UiaBridge.Snapshot snapshot = Bridge.Current;
        if (!Bridge.WindowOf(Id, out nint window) || !snapshot.TryGet(Id, out int root))
        {
            return null;
        }

        // The deepest visible element whose box holds the point, later siblings (drawn on top) first.
        int best = -1;
        for (int i = 0; i < snapshot.Nodes.Length; i++)
        {
            SemanticNode node = snapshot.Nodes[i];
            if (snapshot.RootOf(i) != root || !node.Is(SemanticState.Visible))
            {
                continue;
            }

            UiaRect rect = UiaWin.OnScreen(window, node.Bounds);
            bool holdsPoint = x >= rect.Left && x < rect.Left + rect.Width
                && y >= rect.Top && y < rect.Top + rect.Height;
            if (holdsPoint && (best < 0 || node.Depth >= snapshot.Nodes[best].Depth))
            {
                best = i;
            }
        }

        return best < 0 ? null : Bridge.Element(snapshot.Nodes[best].VisualId);
    }

    public IRawElementProviderFragment? GetFocus()
    {
        int focused = Bridge.Current.Nodes.Length == 0 ? -1 : FocusedId();
        return focused < 0 ? null : Bridge.Element(focused);
    }

    private int FocusedId()
    {
        UiaBridge.Snapshot snapshot = Bridge.Current;
        for (int i = 0; i < snapshot.Nodes.Length; i++)
        {
            if (snapshot.Nodes[i].Is(SemanticState.Focused))
            {
                return snapshot.Nodes[i].VisualId;
            }
        }

        return -1;
    }
}

internal static unsafe partial class UiaWin
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X, Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClientToScreen(nint window, Point* point);

    /// <summary>A rectangle in a window, in logical px, as one of the screen in physical px.</summary>
    public static UiaRect OnScreen(nint window, RectF bounds)
    {
        Point origin = default;
        ClientToScreen(window, &origin);
        double scale = GetDpiForWindow(window) / 96.0;
        return new UiaRect
        {
            Left = origin.X + (bounds.X * scale),
            Top = origin.Y + (bounds.Y * scale),
            Width = bounds.Width * scale,
            Height = bounds.Height * scale,
        };
    }

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint window);
}
