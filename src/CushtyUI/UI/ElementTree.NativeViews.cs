using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

// Windows of the system's own drawn in an element's place (a web page). Each such element is a control whose state is
// the view's: the tree tells it of each update and of the focus coming and going, and runs its timer when the view
// has news, as for any control. Each layout and scroll after places the views, cut where the clips above leave them
// and where popups are drawn over them. All of it is made by the first element to show one: an app that never does
// keeps none of it.
internal sealed partial class ElementTree<TMsg>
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
        private bool _underModal; // a dialog is open over the view the covers are of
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
            _window = window;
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
                control.Bounds = bounds;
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
                if (control.UnderModal != _underModal)
                {
                    Modal(control, _underModal);
                }
            }

            SyncFocus();
        }

        // A dialog opened over the view, or closed: under one it has no pointer (it leaves now, not at the next move)
        // and no keys, till a real move after it closes.
        private void Modal(NativeViewControl control, bool under)
        {
            control.UnderModal = under;
            control.View.UnderModal(under);
            if (!under)
            {
                return;
            }

            if (_held == control)
            {
                _held = null;
                _buttons = 0;
            }

            if (_under == control)
            {
                Leave(new PlatformEvent { Kind = PlatformEventKind.PointerLeave });
            }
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
            _underModal = false;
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

                _underModal |= over.Modal;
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
            ElementTree<TMsg> tree = _tree!;
            if (!tree._nodes[over].HasRect)
            {
                return;
            }

            // Where it's drawn: a popup anchored in a scroller moves as it scrolls.
            tree._onScreen.ShownOf(over, out RectF drawn);
            RectF meets = drawn.Intersect(visible);
            if (meets.Width > 0 && meets.Height > 0)
            {
                _covers.Add(meets);
            }
        }

        private NativeViewControl? _under; // the view the pointer is over
        private NativeViewControl? _held;  // the view a button went down in, which has the pointer till all are up
        private NativeViewControl? _dropOver; // the view something from another app is dragged over
        private int _buttons;

        public override bool Input(UiContext window, in PlatformEvent input)
        {
            switch (input.Kind)
            {
                case PlatformEventKind.PointerMove or PlatformEventKind.PointerDown or PlatformEventKind.PointerUp
                    or PlatformEventKind.Wheel:
                    return Pointer(window, in input);
                case PlatformEventKind.PointerLeave or PlatformEventKind.Deactivated:
                    Leave(in input);
                    return false;
                case PlatformEventKind.KeyDown or PlatformEventKind.KeyUp or PlatformEventKind.TextInput
                    or PlatformEventKind.TextEditing:
                    return Keyboard(in input);
                case PlatformEventKind.DropPosition:
                    return DropOver(window, in input);
                case PlatformEventKind.DropFile or PlatformEventKind.DropText or PlatformEventKind.DropComplete:
                    return Dropped(in input);
                default:
                    return false;
            }
        }

        private bool Pointer(UiContext window, in PlatformEvent input)
        {
            NativeViewControl? over = _held ?? Over(window.HitTest(input.X, input.Y));
            if (over is { UnderModal: true })
            {
                over = null; // the dialog over it has the pointer
            }

            if (over != _under)
            {
                Leave(in input);
                _under = over;
            }

            if (over?.View is not INativeViewInput taker)
            {
                return false;
            }

            int button = 1 << (int)input.Button;
            if (input.Kind == PlatformEventKind.PointerDown)
            {
                _held = over;
                _buttons |= button;
            }
            else if (input.Kind == PlatformEventKind.PointerUp)
            {
                _buttons &= ~button;
                _held = _buttons == 0 ? null : _held;
            }

            taker.Pointer(in input, input.X - over.Bounds.X, input.Y - over.Bounds.Y);
            return input.Kind == PlatformEventKind.Wheel;
        }

        // The pointer left the view it was over (or the window, or the window lost the focus, which ends a press).
        private void Leave(in PlatformEvent input)
        {
            if (input.Kind == PlatformEventKind.Deactivated)
            {
                _held = null;
                _buttons = 0;
            }

            if (_under?.View is INativeViewInput taker && _held == null)
            {
                PlatformEvent left = input;
                left.Kind = PlatformEventKind.PointerLeave;
                taker.Pointer(in left, 0, 0);
                _under = null;
            }
        }

        private bool Keyboard(in PlatformEvent input)
        {
            foreach (NativeViewControl control in _shown)
            {
                if (!control.HasKeyboard || control.UnderModal || control.View is not INativeViewInput taker)
                {
                    continue;
                }

                if (input.Kind == PlatformEventKind.KeyDown && IsShortcut(input.Key, input.Modifiers))
                {
                    return false; // the window's own, as over any element
                }

                if (input.Kind is PlatformEventKind.KeyDown or PlatformEventKind.KeyUp)
                {
                    taker.Key(in input);
                }
                else
                {
                    taker.Text(in input);
                }

                return true;
            }

            return false;
        }

        // Files or text from another app dragged over a view are the page's to take, not the tree's.
        private bool DropOver(UiContext window, in PlatformEvent input)
        {
            NativeViewControl? over = Over(window.HitTest(input.X, input.Y));
            if (over != _dropOver && _dropOver?.View is INativeViewInput left)
            {
                PlatformEvent leave = input;
                leave.Kind = PlatformEventKind.PointerLeave;
                left.Pointer(in leave, 0, 0);
            }

            _dropOver = over;
            if (over?.View is not INativeViewInput taker)
            {
                return false;
            }

            taker.Pointer(in input, input.X - over.Bounds.X, input.Y - over.Bounds.Y);
            return true;
        }

        private bool Dropped(in PlatformEvent input)
        {
            if (_dropOver?.View is not INativeViewInput taker)
            {
                return false;
            }

            taker.Pointer(in input, 0, 0);
            if (input.Kind == PlatformEventKind.DropComplete)
            {
                _dropOver = null;
            }

            return true;
        }

        // The view drawn in the element hit, if it's one drawn from frames that takes input.
        private NativeViewControl? Over(int hit)
        {
            if (_tree is not { } tree || hit < 0)
            {
                return null;
            }

            int node = tree._nodes.OfVisual(hit);
            foreach (NativeViewControl control in _shown)
            {
                if (control.At == node && control.Placed && control.Seen == tree._generation
                    && control.View is INativeViewInput)
                {
                    return control;
                }
            }

            return null;
        }

        // The window's input method, on while a field in the page with the keyboard takes text: turned on as the
        // view's timer runs (after the event that moved the focus, which turns it off for an element that isn't a
        // field), off as it loses the keyboard.
        private UiContext? _window;
        private bool _textOn;
        private RectF _caret;

        private void SyncText(NativeViewControl control)
        {
            if (_window?.TextInput is not { } input || control.View is not INativeViewInput taker)
            {
                return;
            }

            bool takes = taker.TakesText(out RectF caret) && control.HasKeyboard;
            if (takes != _textOn)
            {
                _textOn = takes;
                _caret = default;
                if (takes)
                {
                    input.StartTextInput();
                }
                else
                {
                    input.StopTextInput();
                }
            }

            caret = new RectF(caret.X + control.Bounds.X, caret.Y + control.Bounds.Y, caret.Width, caret.Height);
            if (takes && caret != _caret)
            {
                _caret = caret;
                input.SetTextInputArea(caret, 0);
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
                    control.HasNews(); // its fields' text input, once this event is done
                }
                else
                {
                    control.View.GiveUpFocus();
                    SyncText(control);
                }
            }
        }

        /// <summary>
        /// What the view had to say, as its timer runs: focus that went into it (a click in it) or left it at an end
        /// (Tab), and its message for what changed in it.
        /// </summary>
        public NativeViewNews TakeNews(NativeViewControl control, double now)
        {
            SyncText(control);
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
                tree.QuietFocus(node, reveal: false);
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
        public RectF Bounds;     // its element's box as last placed, logical px
        public bool UnderModal;  // a dialog is open over it: it takes no input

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
