using System.Globalization;
using System.Runtime.InteropServices;
using GpuCs.Hosting;
using GpuCs.UI;

namespace GpuCs.Platform.Cocoa;

/// <summary>
/// Exposes an app's semantic tree to VoiceOver and other macOS assistive apps as NSAccessibility elements: each
/// window's view is a group named as the window, and each element under it an object of gpu-cs's own class with the
/// role, name, value, state, frame and actions its role calls for.
/// <para>
/// AppKit asks on the main thread, the app's, so the bridge reads the tree there; what a client does (press, set a
/// value, move focus) is queued and run in <see cref="Pump"/> between batches, as the app's own input is. With no
/// client asking, the bridge costs nothing per frame: nothing is described until AppKit first asks, and
/// <see cref="AfterCommit"/> returns at once until then.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
internal sealed unsafe partial class CocoaAccessibilityBridge : ICocoaAccessibility, IDisposable
{
    private static CocoaAccessibilityBridge? s_bridge;
    private static nint s_elementClass;

    private readonly ISemanticTree _tree;
    private readonly ISemanticActions _actions;
    private readonly IReadOnlyList<DesktopWindow>? _windows;
    private readonly Action _wake;
    private readonly Queue<Action> _queue = new();
    private readonly Dictionary<int, nint> _elements = [];
    private readonly Dictionary<nint, int> _ids = [];
    private readonly List<int> _gone = [];
    private Snapshot _snapshot = Snapshot.Empty;
    private long _version = long.MinValue;
    private long _built;
    private int _focused = -1;
    private string? _focusedValue;
    private int _focusedCaret = -1, _focusedAnchor = -1;
    private bool _active;

    // Presented bounds move without the version changing (scrolling, motion): after a commit the snapshot is rebuilt
    // when it is older than this, so a frame read is where the element is.
    private static readonly long MaxAge = System.Diagnostics.Stopwatch.Frequency / 10; // 100 ms

    internal CocoaAccessibilityBridge(
        ISemanticTree tree, ISemanticActions actions, IReadOnlyList<DesktopWindow>? windows, Action wake)
    {
        (_tree, _actions, _windows, _wake) = (tree, actions, windows, wake);
    }

    /// <summary>
    /// The bridge for an app's windows, answering for every view; null with <c>GPUCS_ACCESSIBILITY=0</c>.
    /// </summary>
    internal static CocoaAccessibilityBridge? Start(DesktopWindows windows, Action wake)
    {
        if (Environment.GetEnvironmentVariable("GPUCS_ACCESSIBILITY") == "0")
        {
            return null;
        }

        var bridge = new CocoaAccessibilityBridge(windows.Semantics, windows.Semantics, windows.Open, wake);
        bridge.Attach();
        CocoaWindow.Accessibility = bridge;
        return bridge;
    }

    /// <summary>Makes this the bridge the element objects answer from (one at a time in a process).</summary>
    internal void Attach()
    {
        s_bridge = this;
        ElementClass();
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
    /// After a commit, once a client has asked: describes the tree again when it changed, and tells clients of a
    /// focus move and of a change to the focused element's value or selection.
    /// </summary>
    public void AfterCommit()
    {
        if (!_active)
        {
            return;
        }

        nint pool = Objc.PoolPush();
        Refresh(force: false, notify: true);
        Objc.PoolPop(pool);
    }

    public void Dispose()
    {
        if (CocoaWindow.Accessibility == this)
        {
            CocoaWindow.Accessibility = null;
        }

        foreach (nint element in _elements.Values)
        {
            nint released = element;
            Objc.Release(ref released);
        }

        _elements.Clear();
        _ids.Clear();
        if (s_bridge == this)
        {
            s_bridge = null;
        }
    }

    // ---- The tree ------------------------------------------------------------------------------------------------

    internal Snapshot Current
    {
        get
        {
            if (!_active)
            {
                _active = true;
                Refresh(force: true, notify: false);
            }

            return _snapshot;
        }
    }

    internal void Refresh(bool force, bool notify)
    {
        long version = _tree.SemanticVersion;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!force && version == _version && now - _built < MaxAge)
        {
            return;
        }

        bool changed = version != _version;
        _version = version;
        _built = now;
        _snapshot = new Snapshot(_tree.GetSemantics());
        ForgetGone(notify);
        if (!notify)
        {
            _focused = _tree.FocusedVisualId;
            RememberFocused();
            return;
        }

        int focused = _tree.FocusedVisualId;
        if (focused != _focused)
        {
            _focused = focused;
            RememberFocused();
            if (focused >= 0)
            {
                Post(ElementFor(focused), "AXFocusedUIElementChanged");
            }
        }
        else if (focused >= 0 && _snapshot.TryGet(focused, out int index))
        {
            SemanticNode node = _snapshot.Nodes[index];
            if (node.Value != _focusedValue)
            {
                Post(ElementFor(focused), "AXValueChanged");
            }

            if (node.Caret != _focusedCaret || node.Anchor != _focusedAnchor)
            {
                Post(ElementFor(focused), "AXSelectedTextChanged");
            }

            RememberFocused();
        }

        if (changed)
        {
            foreach (DesktopWindow open in _windows ?? [])
            {
                if (open.Window is CocoaWindow window)
                {
                    Post(window.View, "AXLayoutChanged");
                }
            }
        }
    }

    private void RememberFocused()
    {
        if (_focused >= 0 && _snapshot.TryGet(_focused, out int index))
        {
            SemanticNode node = _snapshot.Nodes[index];
            (_focusedValue, _focusedCaret, _focusedAnchor) = (node.Value, node.Caret, node.Anchor);
        }
        else
        {
            (_focusedValue, _focusedCaret, _focusedAnchor) = (null, -1, -1);
        }
    }

    // The objects of elements no longer in the tree are let go, and a client still holding one is told it's gone.
    private void ForgetGone(bool notify)
    {
        _gone.Clear();
        foreach (int visualId in _elements.Keys)
        {
            if (!_snapshot.TryGet(visualId, out _))
            {
                _gone.Add(visualId);
            }
        }

        foreach (int visualId in _gone)
        {
            nint element = _elements[visualId];
            if (notify)
            {
                Post(element, "AXUIElementDestroyed");
            }

            _elements.Remove(visualId);
            _ids.Remove(element);
            Objc.Release(ref element);
        }
    }

    /// <summary>An element's object, made once and kept while it's in the tree, so a client sees it again.</summary>
    internal nint ElementFor(int visualId)
    {
        if (_elements.TryGetValue(visualId, out nint element))
        {
            return element;
        }

        element = Objc.Send(Objc.Send(ElementClass(), Sels.Alloc), Sels.Init);
        _elements[visualId] = element;
        _ids[element] = visualId;
        return element;
    }

    /// <summary>How many element objects are kept.</summary>
    internal int ElementCount => _elements.Count;

    private void Enqueue(Action action)
    {
        _queue.Enqueue(action);
        _wake();
    }

    private static void Post(nint element, string notification)
    {
        if (element != 0)
        {
            Native.PostNotification(element, Objc.String(notification));
        }
    }

    // ---- What a window's view answers ------------------------------------------------------------------------------

    // The window a root of the tree is, and the root a window is.
    private CocoaWindow? WindowOfRoot(int rootVisualId)
    {
        foreach (DesktopWindow open in _windows ?? [])
        {
            if (open.Handle.FrameId == rootVisualId && open.Window is CocoaWindow window)
            {
                return window;
            }
        }

        return null;
    }

    private int RootOf(CocoaWindow window)
    {
        Snapshot snapshot = Current;
        foreach (DesktopWindow open in _windows ?? [])
        {
            if (open.Window == window && snapshot.TryGet(open.Handle.FrameId, out int index))
            {
                return index;
            }
        }

        return -1;
    }

    public nint Children(CocoaWindow window)
    {
        int root = RootOf(window);
        return root < 0 ? 0 : ChildrenOf(root);
    }

    public nint Focused(CocoaWindow window)
    {
        int root = RootOf(window);
        Snapshot snapshot = Current;
        int focused = _tree.FocusedVisualId;
        if (root < 0 || !snapshot.TryGet(focused, out int index) || snapshot.RootOf(index) != root)
        {
            return 0;
        }

        return ElementFor(focused);
    }

    public nint HitTest(CocoaWindow window, double x, double y)
    {
        int root = RootOf(window);
        return root < 0 ? 0 : HitTest(root, (float)x, (float)y);
    }

    public string Label(CocoaWindow window)
    {
        int root = RootOf(window);
        return root < 0 ? "" : _snapshot.Nodes[root].Name;
    }

    /// <summary>The deepest element shown at a point in a window (logical px), the last painted where they overlap.
    /// </summary>
    internal nint HitTest(int root, float x, float y)
    {
        Snapshot snapshot = Current;
        int depth = snapshot.Nodes[root].Depth;
        int hit = -1;
        for (int index = root + 1; index < snapshot.Nodes.Length && snapshot.Nodes[index].Depth > depth; index++)
        {
            SemanticNode node = snapshot.Nodes[index];
            if (node.Is(SemanticState.Visible) && Exposed(node.Role) && node.Bounds.Contains(x, y))
            {
                hit = index;
            }
        }

        return hit < 0 ? 0 : ElementFor(snapshot.Nodes[hit].VisualId);
    }

    // An NSArray of an element's children, autoreleased.
    private nint ChildrenOf(int index)
    {
        Snapshot snapshot = _snapshot;
        int count = 0;
        for (int child = snapshot.First[index]; child >= 0; child = snapshot.Next[child])
        {
            if (Listed(snapshot.Nodes[child]))
            {
                count++;
            }
        }

        if (count == 0)
        {
            return Objc.Send(Objc.Class("NSArray"), Objc.Sel("array"));
        }

        nint[] objects = new nint[count];
        int at = 0;
        for (int child = snapshot.First[index]; child >= 0; child = snapshot.Next[child])
        {
            if (Listed(snapshot.Nodes[child]))
            {
                objects[at++] = ElementFor(snapshot.Nodes[child].VisualId);
            }
        }

        fixed (nint* first = objects)
        {
            return Objc.Send(Objc.Class("NSArray"), Sels.ArrayWithObjects, (nint)first, count);
        }
    }

    // Decorations and unknown elements aren't shown to a client.
    private static bool Exposed(Role role) => role is not (Role.None or Role.Decoration);

    // A window's menu bar is the Mac's (CocoaMenuBar), where VoiceOver reads it: not again in the window.
    private static bool Listed(SemanticNode node) => !(node.Role == Role.MenuBar && UiContext.SystemMenuBar);

    internal sealed class Snapshot
    {
        public static readonly Snapshot Empty = new([]);
        public readonly SemanticNode[] Nodes;
        public readonly int[] First, Next;
        private readonly int[] _last;
        private readonly Dictionary<int, int> _index = [];

        public Snapshot(IReadOnlyList<SemanticNode> nodes)
        {
            Nodes = [.. nodes];
            int count = Nodes.Length;
            First = new int[count];
            Next = new int[count];
            _last = new int[count];
            Array.Fill(First, -1);
            Array.Fill(Next, -1);
            Array.Fill(_last, -1);
            for (int i = 0; i < count; i++)
            {
                _index[Nodes[i].VisualId] = i;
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
                    Next[_last[parent]] = i;
                }

                _last[parent] = i;
            }
        }

        public bool TryGet(int visualId, out int index) => _index.TryGetValue(visualId, out index);

        public int RootOf(int index)
        {
            while (Nodes[index].Parent >= 0 && Nodes[index].Parent < Nodes.Length)
            {
                index = Nodes[index].Parent;
            }

            return index;
        }
    }

    // ---- AppKit's functions ----------------------------------------------------------------------------------------

    private static class Native
    {
        private static readonly delegate* unmanaged<nint, nint, void> PostFunction =
            (delegate* unmanaged<nint, nint, void>)Export("NSAccessibilityPostNotification");

        private static readonly delegate* unmanaged<nint, nint, nint> RoleDescriptionFunction =
            (delegate* unmanaged<nint, nint, nint>)Export("NSAccessibilityRoleDescription");

        private static nint Export(string name)
        {
            Objc.Load();
            return NativeLibrary.GetExport(Objc.AppKit, name);
        }

        public static void PostNotification(nint element, nint name) => PostFunction(element, name);

        public static nint RoleDescription(nint role, nint subrole) => RoleDescriptionFunction(role, subrole);
    }

    internal static string AutomationId(SemanticNode node) => node.Key is int key
        ? "key-" + key.ToString(CultureInfo.InvariantCulture)
        : "id-" + node.VisualId.ToString(CultureInfo.InvariantCulture);
}
