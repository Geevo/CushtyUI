using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Windows of the system's own drawn in an element's place (a web page). Each such element is a control whose state is
// the view's: the tree tells it of each update and of the focus coming and going, and runs its timer when the view
// has news, as for any control. Each layout and scroll after places the views, cut where the clips above leave them
// and where popups are drawn over them. All of it is made by the first element to show one: an app that never does
// keeps none of it.
public sealed partial class ElementTree<TMsg>
{
    private bool _focusBackward; // the last Tab went backward: a view the focus comes to starts at its end

    /// <summary>The tree's native views, made by the first element to show one; null till then.</summary>
    internal NativeViewWork<TMsg>? NativeViews => _render.NativeViewWork;

    /// <summary>What the tree does for its native views, for <see cref="Ui{TMsg}.NativeView"/> to make.</summary>
    internal static NativeViewWork<TMsg> MakeNativeViewWork() => new NativeViewPlaces();

    private sealed class NativeViewPlaces : NativeViewWork<TMsg>
    {
        private readonly List<NativeViewControl> _shown = []; // each view an element shows, or showed till now
        private readonly List<RectF> _covers = [];
        private ElementTree<TMsg>? _tree;

        public override bool HasViews => _shown.Count > 0;

        public override ControlState ControlOf(INativeView view, bool sends)
        {
            foreach (NativeViewControl shown in _shown)
            {
                if (ReferenceEquals(shown.View, view))
                {
                    shown.Sends = sends;
                    return shown;
                }
            }

            var made = new NativeViewControl(this, view) { Sends = sends };
            _shown.Add(made);
            return made;
        }

        // An update shows the view in the element at node: a view drawn between the window's layers, or in the scene
        // from its frames, is a hole in the frame there, and one that no longer is (its engine failed, or it moved to
        // another node) isn't.
        public void Rendered(NativeViewControl control, ElementTree<TMsg> tree, int node)
        {
            _tree = tree;
            control.Seen = tree._generation;
            control.At = node;
            int hole = control.View.Presentation != NativeViewPresentation.Window ? node + 1 : 0;
            if (control.Hole != 0 && control.Hole != hole)
            {
                tree.Send(CompositorCommand.Hole(control.Hole, false, tree.Now));
            }

            control.Hole = hole;
            if (hole != 0)
            {
                Compositor.DrawHoles();
                tree.Send(CompositorCommand.Hole(hole, true, tree.Now));
            }
        }

        public override void Place(UiContext window)
        {
            if (_tree is not { } tree)
            {
                return;
            }

            bool shown = window.Window?.State != WindowState.Minimized;
            for (int i = _shown.Count - 1; i >= 0; i--)
            {
                NativeViewControl control = _shown[i];
                if (control.Seen != tree._generation)
                {
                    Gone(control); // the last update didn't show it: its element went, or shows the view no more
                    _shown.RemoveAt(i);
                    continue;
                }

                int node = control.At;
                if (!tree._nodes[node].Alive || !tree._nodes[node].HasRect)
                {
                    continue;
                }

                RectF visible = tree._onScreen.ShownOf(node, out RectF bounds);
                CoversOver(node, visible);
                bool showing = shown && visible.Width >= 1 && visible.Height >= 1;
                if (!control.Placed)
                {
                    control.Placed = true;
                    control.View.UseSite(control);
                    control.HasNews(); // what it had to say before it was placed
                }

                ReadOnlySpan<RectF> covers = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_covers);
                control.View.Place(node + 1, bounds, visible, covers, showing);
            }

            SyncFocus();
        }

        private void Gone(NativeViewControl control)
        {
            if (control.Hole != 0 && !HoledByAnother(control))
            {
                _tree!.Send(CompositorCommand.Hole(control.Hole, false, _tree.Now));
            }

            if (control.Placed)
            {
                control.View.Place(0, default, default, default, visible: false);
            }
        }

        // Whether a view shown now has its hole in the same visual (another view in the same element).
        private bool HoledByAnother(NativeViewControl gone)
        {
            foreach (NativeViewControl control in _shown)
            {
                if (control != gone && control.Hole == gone.Hole && control.Seen == _tree!._generation)
                {
                    return true;
                }
            }

            return false;
        }

        // The popups drawn over the element, and the elements pinned over it from outside it, where they meet what's
        // shown: their rectangles are cut out of the view so they show. A dialog's scrim isn't: the view stays under
        // it, undimmed.
        private void CoversOver(int node, RectF visible)
        {
            ElementTree<TMsg> tree = _tree!;
            _covers.Clear();
            int own = -1; // the popup the element is in: those after it are over it
            for (int i = 0; i < tree._popups.Open.Count; i++)
            {
                if (tree._nodes.IsInside(node, tree._popups.Open[i]))
                {
                    own = i;
                }
            }

            for (int i = own + 1; i < tree._popups.Open.Count; i++)
            {
                int popup = tree._popups.Open[i];
                ref Node over = ref tree._nodes[popup];
                if (!over.Alive || !over.HasRect || tree._nodes.IsInside(node, popup))
                {
                    continue;
                }

                if (over.Scrim)
                {
                    for (int child = over.FirstChild; child >= 0; child = tree._nodes[child].NextSibling)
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
            ElementTree<TMsg> tree = _tree!;
            for (int child = tree._nodes[root].FirstChild; child >= 0; child = tree._nodes[child].NextSibling)
            {
                ref Node at = ref tree._nodes[child];
                if (child == node)
                {
                    passed = true;
                    continue;
                }

                if (!at.Alive || at.Overlay)
                {
                    continue;
                }

                bool holdsView = tree._nodes.IsInside(node, child);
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
            ref Node node = ref _tree!._nodes[over];
            if (!node.HasRect)
            {
                return;
            }

            RectF meets = node.Rect.Intersect(visible);
            if (meets.Width > 0 && meets.Height > 0)
            {
                _covers.Add(meets);
            }
        }

        public bool IsShortcut(int key, KeyModifiers modifiers) =>
            _tree is { } tree
            && (tree.TryShortcut(key, modifiers, out _, out _) || tree._render.TryShortcut(key, modifiers, out _));

        /// <summary>
        /// Hands the keyboard to the native view the focus is on, and takes it back from the one it left: after the
        /// focus moved, and as the views are placed.
        /// </summary>
        public void SyncFocus()
        {
            if (_tree is not { } tree)
            {
                return;
            }

            int at = tree._focus.Node;
            foreach (NativeViewControl control in _shown)
            {
                bool focused = control.Placed && at >= 0 && at == control.At && control.Seen == tree._generation;
                if (focused == control.HasKeyboard)
                {
                    continue;
                }

                control.HasKeyboard = focused;
                if (focused)
                {
                    control.View.TakeFocus(!tree._focusBackward);
                    tree._focusBackward = false;
                }
                else
                {
                    control.View.GiveUpFocus();
                }
            }
        }

        /// <summary>
        /// What the view had to say, as its timer runs: focus that went into it (a click in it) or left it at an end
        /// (Tab), and its message for what changed in it.
        /// </summary>
        public NativeViewNews TakeNews(NativeViewControl control, double now)
        {
            NativeViewNews news = control.View.TakeNews();
            if (_tree is not { } tree || news == NativeViewNews.None || control.Seen != tree._generation)
            {
                return NativeViewNews.None;
            }

            if ((news & NativeViewNews.Drawn) != 0 && control.Hole != 0)
            {
                tree.Send(CompositorCommand.HoleDrawn(control.Hole, now));
            }

            int node = control.At;
            bool here = tree._nodes[node].Alive && tree._focus.Node == node;
            if ((news & NativeViewNews.Focused) != 0 && !here && tree._nodes[node].Alive)
            {
                control.HasKeyboard = true; // it has the keyboard already
                tree.Now = now;
                tree.QuietFocus(node);
            }

            bool left = (news & (NativeViewNews.LeftForward | NativeViewNews.LeftBackward)) != 0;
            if (left && here)
            {
                control.HasKeyboard = false; // it gave the keyboard up itself
                tree.PointerLed = false;
                tree.FocusNext((news & NativeViewNews.LeftBackward) != 0, now);
            }

            return news;
        }
    }

    // The state of an element showing a native view: the tree's hooks for it, and the view's own site in the window.
    private sealed class NativeViewControl(NativeViewPlaces places, INativeView view) : ControlState, INativeViewSite
    {
        public readonly INativeView View = view;
        public bool Sends;       // the element delivers a message when the view changes
        public bool Placed;      // given its site and placed at least once
        public bool HasKeyboard; // the view was handed the keyboard and hasn't given it back
        public uint Seen;        // the tree's update that last showed it (0: none yet)
        public int At;           // the node it's shown in, as of that update
        public int Hole;         // the visual its hole was asked for in, or 0

        protected override void OnRendered() => places.Rendered(this, (ElementTree<TMsg>)Host!, Node);

        protected override void OnFocus() => places.SyncFocus();

        protected override void OnTimer()
        {
            Due = double.PositiveInfinity;
            NativeViewNews news = places.TakeNews(this, Now);
            if (Sends && (news & NativeViewNews.Changed) != 0)
            {
                Send();
            }

            if ((news & ~NativeViewNews.Drawn) != NativeViewNews.None)
            {
                Redraw();
            }
        }

        // The view has news: its timer runs at once, on the app thread.
        public void HasNews() => Due = 0;

        bool INativeViewSite.IsShortcut(int key, KeyModifiers modifiers) => places.IsShortcut(key, modifiers);

        void INativeViewSite.HasNews() => HasNews();
    }
}
