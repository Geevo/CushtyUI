using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Windows of the system's own drawn in an element's place (a web page): each update says which elements show one, and
// each layout and scroll after places them, cut where the clips above leave them and where popups are drawn over them.
// The focus going to such an element hands the view the keyboard, and the view hands it back at its ends. All of it is
// made by the first element to show one: an app that never does keeps none of it.
public sealed partial class ElementTree<TMsg>
{
    private bool _focusBackward; // the last Tab went backward: a view the focus comes to starts at its end

    /// <summary>The tree's native views, made by the first element to show one; null till then.</summary>
    internal NativeViewWork<TMsg>? NativeViews => _render.NativeViewWork;

    /// <summary>What the tree does for its native views, for <see cref="Ui{TMsg}.NativeView"/> to make.</summary>
    internal static NativeViewWork<TMsg> MakeNativeViewWork() => new NativeViewPlaces();

    private sealed class NativeViewPlaces : NativeViewWork<TMsg>, INativeViewSite
    {
        private readonly List<(int Item, INativeView View, TMsg Changed, bool HasChanged)> _described = [];
        private readonly List<(int Node, INativeView View, TMsg Changed, bool HasChanged)> _views = [];
        private readonly List<INativeView> _placedViews = [];
        private readonly List<INativeView> _stillPlaced = [];
        private readonly List<RectF> _covers = [];
        private List<int> _holes = [], _holesNow = []; // the visuals the system draws: as of the last update, and this
        private bool _updated; // an update noted its views, and the holes it no longer has aren't dropped yet
        private INativeView? _focusedView;
        private ElementTree<TMsg> _tree = null!;

        public override void UseTree(ElementTree<TMsg> tree) => _tree = tree;

        /// <summary>Whether any element shows a native view, as of the last update.</summary>
        public override bool HasViews => _views.Count > 0 || _placedViews.Count > 0 || _holes.Count > 0;

        // The element made of the render's item shows a view: kept with its node.
        public override void Describe(int item, INativeView view, TMsg changed, bool hasChanged) =>
            _described.Add((item, view, changed, hasChanged));

        public override void BeginPass() => _described.Clear();

        public override void BeginUpdate()
        {
            _views.Clear();
            _holesNow.Clear();
            _updated = true;
        }

        public override void Note(int item, int index)
        {
            foreach ((int described, INativeView view, TMsg changed, bool hasChanged) in _described)
            {
                if (described == item)
                {
                    _views.Add((index, view, changed, hasChanged));
                    if (view.Presentation == NativeViewPresentation.Layered)
                    {
                        // Drawn by the system between the window's layers: the scene says where.
                        Compositor.DrawHoles();
                        _tree.Send(CompositorCommand.Hole(index + 1, true, _tree.Now));
                        _holesNow.Add(index + 1);
                    }
                }
            }
        }

        public override void Place(UiContext window)
        {
            if (!HasViews)
            {
                return;
            }

            DropHoles();
            Place(window.Window?.State != WindowState.Minimized);
            SyncFocus();
        }

        // An element that showed a view the system draws and shows none now (its engine failed, or it's another
        // element) is drawn as any other again.
        private void DropHoles()
        {
            if (!_updated)
            {
                return;
            }

            _updated = false;
            foreach (int visual in _holes)
            {
                if (!_holesNow.Contains(visual))
                {
                    _tree.Send(CompositorCommand.Hole(visual, false, _tree.Now));
                }
            }

            (_holes, _holesNow) = (_holesNow, _holes);
        }

        // Each where its element is, hidden while the window is minimized (not shown).
        private void Place(bool shown)
        {
            _stillPlaced.Clear();
            foreach ((int node, INativeView view, _, _) in _views)
            {
                if (!_tree._nodes[node].Alive || !_tree._nodes[node].HasRect)
                {
                    continue;
                }

                RectF visible = _tree._onScreen.ShownOf(node, out RectF bounds);
                CoversOver(node, visible);
                bool showing = shown && visible.Width >= 1 && visible.Height >= 1;
                if (!_placedViews.Contains(view))
                {
                    view.UseSite(this);
                }

                ReadOnlySpan<RectF> covers = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_covers);
                view.Place(node + 1, bounds, visible, covers, showing);
                _stillPlaced.Add(view);
            }

            foreach (INativeView placed in _placedViews)
            {
                if (!_stillPlaced.Contains(placed))
                {
                    placed.Place(0, default, default, default, visible: false);
                    if (ReferenceEquals(placed, _focusedView))
                    {
                        _focusedView = null;
                    }
                }
            }

            _placedViews.Clear();
            _placedViews.AddRange(_stillPlaced);
        }

        // The popups drawn over the element, and the elements pinned over it from outside it, where they meet what's
        // shown: their rectangles are cut out of the view so they show. A dialog's scrim isn't: the view stays under
        // it, undimmed.
        private void CoversOver(int node, RectF visible)
        {
            _covers.Clear();
            int own = -1; // the popup the element is in: those after it are over it
            for (int i = 0; i < _tree._popups.Open.Count; i++)
            {
                if (_tree._nodes.IsInside(node, _tree._popups.Open[i]))
                {
                    own = i;
                }
            }

            for (int i = own + 1; i < _tree._popups.Open.Count; i++)
            {
                int popup = _tree._popups.Open[i];
                ref Node over = ref _tree._nodes[popup];
                if (!over.Alive || !over.HasRect || _tree._nodes.IsInside(node, popup))
                {
                    continue;
                }

                if (over.Scrim)
                {
                    for (int child = over.FirstChild; child >= 0; child = _tree._nodes[child].NextSibling)
                    {
                        AddCover(child, visible);
                    }

                    continue;
                }

                AddCover(popup, visible);
            }

            if (own < 0)
            {
                bool passed = false;
                AddPinnedCovers(0, node, visible, ref passed);
            }
        }

        // Elements placed over the others (Pin) outside the view's element and drawn after it, in the order the tree
        // draws: those before it are under it.
        private void AddPinnedCovers(int root, int node, RectF visible, ref bool passed)
        {
            for (int child = _tree._nodes[root].FirstChild; child >= 0; child = _tree._nodes[child].NextSibling)
            {
                ref Node at = ref _tree._nodes[child];
                if (child == node)
                {
                    passed = true;
                    continue;
                }

                if (!at.Alive || at.Overlay)
                {
                    continue;
                }

                bool holdsView = _tree._nodes.IsInside(node, child);
                if (at.Layout.Absolute && !holdsView)
                {
                    if (passed)
                    {
                        AddCover(child, visible);
                    }

                    continue;
                }

                AddPinnedCovers(child, node, visible, ref passed);
            }
        }

        private void AddCover(int over, RectF visible)
        {
            if (!_tree._nodes[over].HasRect)
            {
                return;
            }

            RectF meets = _tree._nodes[over].Rect.Intersect(visible);
            if (meets.Width > 0 && meets.Height > 0)
            {
                _covers.Add(meets);
            }
        }

        bool INativeViewSite.IsShortcut(int key, KeyModifiers modifiers) =>
            _tree.TryShortcut(key, modifiers, out _, out _) || _tree._render.TryShortcut(key, modifiers, out _);

        public override void WindowChanged(WindowChanges changes)
        {
            if ((changes & WindowChanges.Position) == 0)
            {
                return;
            }

            foreach (INativeView placed in _placedViews)
            {
                placed.WindowMoved();
            }
        }

        /// <summary>
        /// Hands the keyboard to the native view the focus is on, or takes it back from the one it left. Call after the
        /// focus may have moved.
        /// </summary>
        public override void SyncFocus()
        {
            if (!HasViews && _focusedView == null)
            {
                return;
            }

            INativeView? focused = null;
            int at = _tree._focus.Node;
            if (at >= 0 && _tree._nodes[at].Alive)
            {
                foreach ((int node, INativeView view, _, _) in _views)
                {
                    if (node == at)
                    {
                        focused = view;
                        break;
                    }
                }
            }

            if (ReferenceEquals(focused, _focusedView))
            {
                return;
            }

            _focusedView?.GiveUpFocus();
            _focusedView = focused;
            focused?.TakeFocus(!_tree._focusBackward);
            _tree._focusBackward = false;
        }

        /// <summary>
        /// Takes what each native view has to say: focus that went into one (a click in it) or left it at an end
        /// (Tab), and the messages owed for what changed in them, queued as the tree's own. True if the page should
        /// render again.
        /// </summary>
        public override bool TakeNews(double now)
        {
            bool changed = false;
            foreach ((int node, INativeView view, TMsg message, bool hasMessage) in _views)
            {
                NativeViewNews news = view.TakeNews();
                if (news == NativeViewNews.None)
                {
                    continue;
                }

                if ((news & NativeViewNews.Changed) != 0)
                {
                    changed = true;
                    if (hasMessage)
                    {
                        _tree.QueueMessage(message);
                    }
                }

                if ((news & NativeViewNews.Focused) != 0 && _tree._focus.Node != node && _tree._nodes[node].Alive)
                {
                    _tree.Now = now;
                    _focusedView = view; // it has the keyboard already
                    _tree.QuietFocus(node);
                    changed = true;
                }

                bool left = (news & (NativeViewNews.LeftForward | NativeViewNews.LeftBackward)) != 0;
                if (left && _tree._focus.Node == node)
                {
                    bool backward = (news & NativeViewNews.LeftBackward) != 0;
                    _focusedView = null; // it gave the keyboard up itself
                    _tree.PointerLed = false;
                    _tree.FocusNext(backward, now);
                    changed = true;
                }
            }

            return changed;
        }
    }
}
