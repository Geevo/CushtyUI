using GpuCs.Platform;

namespace GpuCs.UI;

// Windows of the system's own drawn in an element's place (a web page): each update says which elements show one, and
// each layout and scroll after places them, cut where the clips above leave them and where popups are drawn over them.
// The focus going to such an element hands the view the keyboard, and the view hands it back at its ends.
public sealed partial class ElementTree<TMsg> : INativeViewSite
{
    private readonly List<(int Node, INativeView View, TMsg Changed, bool HasChanged)> _nativeViews = [];
    private readonly List<INativeView> _placedViews = [];
    private readonly List<INativeView> _stillPlaced = [];
    private readonly List<RectF> _covers = [];
    private INativeView? _focusedView;
    private bool _focusBackward; // the last Tab went backward: a view the focus comes to starts at its end

    /// <summary>Whether any element shows a native view, as of the last update.</summary>
    public bool HasNativeViews => _nativeViews.Count > 0 || _placedViews.Count > 0;

    // The element made of the render's item shows a view: kept with its node.
    private void NoteNativeView(int item, int index)
    {
        for (int slot = 0; slot < _render.NativeViewCount; slot++)
        {
            (int described, INativeView view, TMsg changed, bool hasChanged) = _render.NativeViewAt(slot);
            if (described == item)
            {
                _nativeViews.Add((index, view, changed, hasChanged));
            }
        }
    }

    /// <summary>
    /// Places each native view where its element is now, its scrollers as last presented, and hides those whose
    /// element went; all of them hidden while <paramref name="shown"/> is false (the window minimized).
    /// </summary>
    public void PlaceNativeViews(bool shown)
    {
        if (!HasNativeViews)
        {
            return;
        }

        _stillPlaced.Clear();
        foreach ((int node, INativeView view, _, _) in _nativeViews)
        {
            if (!_nodes[node].Alive || !_nodes[node].HasRect)
            {
                continue;
            }

            RectF visible = _onScreen.ShownOf(node, out RectF bounds);
            CoversOver(node, visible);
            bool showing = shown && visible.Width >= 1 && visible.Height >= 1;
            if (!_placedViews.Contains(view))
            {
                view.UseSite(this);
            }

            view.Place(bounds, visible, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_covers), showing);
            _stillPlaced.Add(view);
        }

        foreach (INativeView placed in _placedViews)
        {
            if (!_stillPlaced.Contains(placed))
            {
                placed.Place(default, default, default, visible: false);
                if (ReferenceEquals(placed, _focusedView))
                {
                    _focusedView = null;
                }
            }
        }

        _placedViews.Clear();
        _placedViews.AddRange(_stillPlaced);
    }

    // The popups drawn over the element, and the elements pinned over it from outside it, where they meet what's shown:
    // their rectangles are cut out of the view so they show. A dialog's scrim isn't: the view stays under it, undimmed.
    private void CoversOver(int node, RectF visible)
    {
        _covers.Clear();
        int own = -1; // the popup the element is in: those after it are over it
        for (int i = 0; i < _popups.Open.Count; i++)
        {
            if (_nodes.IsInside(node, _popups.Open[i]))
            {
                own = i;
            }
        }

        for (int i = own + 1; i < _popups.Open.Count; i++)
        {
            int popup = _popups.Open[i];
            ref Node over = ref _nodes[popup];
            if (!over.Alive || !over.HasRect || _nodes.IsInside(node, popup))
            {
                continue;
            }

            if (over.Scrim)
            {
                for (int child = over.FirstChild; child >= 0; child = _nodes[child].NextSibling)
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
        for (int child = _nodes[root].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node at = ref _nodes[child];
            if (child == node)
            {
                passed = true;
                continue;
            }

            if (!at.Alive || at.Overlay)
            {
                continue;
            }

            bool holdsView = _nodes.IsInside(node, child);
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
        if (!_nodes[over].HasRect)
        {
            return;
        }

        RectF meets = _nodes[over].Rect.Intersect(visible);
        if (meets.Width > 0 && meets.Height > 0)
        {
            _covers.Add(meets);
        }
    }

    bool INativeViewSite.IsShortcut(int key, KeyModifiers modifiers) =>
        TryShortcut(key, modifiers, out _, out _) || _render.TryShortcut(key, modifiers, out _);

    /// <summary>Tells each native view placed that the window moved on the screen.</summary>
    public void NativeViewsMoved()
    {
        foreach (INativeView placed in _placedViews)
        {
            placed.WindowMoved();
        }
    }

    /// <summary>
    /// Hands the keyboard to the native view the focus is on, or takes it back from the one it left. Call after the
    /// focus may have moved.
    /// </summary>
    public void SyncNativeViewFocus()
    {
        if (!HasNativeViews && _focusedView == null)
        {
            return;
        }

        INativeView? focused = null;
        int at = _focus.Node;
        if (at >= 0 && _nodes[at].Alive)
        {
            foreach ((int node, INativeView view, _, _) in _nativeViews)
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
        focused?.TakeFocus(!_focusBackward);
        _focusBackward = false;
    }

    /// <summary>
    /// Takes what each native view has to say: focus that went into one (a click in it) or left it at an end (Tab),
    /// and the messages owed for what changed in them, queued as the tree's own. True if the page should render again.
    /// </summary>
    public bool TakeNativeViewNews(double now)
    {
        bool changed = false;
        foreach ((int node, INativeView view, TMsg message, bool hasMessage) in _nativeViews)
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
                    QueueMessage(message);
                }
            }

            if ((news & NativeViewNews.Focused) != 0 && _focus.Node != node && _nodes[node].Alive)
            {
                Now = now;
                _focusedView = view; // it has the keyboard already
                QuietFocus(node);
                changed = true;
            }

            if ((news & (NativeViewNews.LeftForward | NativeViewNews.LeftBackward)) != 0 && _focus.Node == node)
            {
                bool backward = (news & NativeViewNews.LeftBackward) != 0;
                _focusedView = null; // it gave the keyboard up itself
                PointerLed = false;
                FocusNext(backward, now);
                changed = true;
            }
        }

        return changed;
    }
}
