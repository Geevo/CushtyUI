using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// Custom controls: the handlers any element can have (OnKey, OnDrag, OnStep, OnPointerMove, OnWheel, OnDoubleClick),
// its cursor and what a screen reader reads of it. The tree fills in the app's state object, runs its hook and hands
// the host the message to deliver.
public sealed partial class ElementTree<TMsg>
{
    private int _held = -1;      // the element with OnDrag that holds the pointer
    private int _moveOwner = -1; // the element with OnPointerMove the pointer was last over
    private PointerDrag? _heldDrag; // the held element's drag and message, kept to give it up after the element is gone
    private TMsg _heldMessage = default;
    private bool _heldGivenUp;

    private bool TakesFocus(int node) => _nodes[node].HasInput && _inputs[node].TakesFocus;

    // A control of the app's own: a press on it (or in it) isn't a row's or a field's.
    private bool IsInputControl(int node) =>
        _nodes[node].HasInput && (_inputs[node].TakesFocus || _inputs[node].Drag != null);

    private int TabIndexOf(int node) => _nodes[node].HasInput ? _inputs[node].TabIndex : 0;

    // The pointer holds something that follows it: an OnDrag element, a column edge or colour square, a drag and drop.
    // An element the pointer moves as it goes (an OnDrag, a column edge, a colour square): what it changes follows
    // the pointer, so it is placed at once. A drag and drop is not one: only its preview follows the pointer.
    private bool PointerHolds => _held >= 0 || _sliding >= 0;

    /// <summary>True while an element with <c>OnDrag</c> holds the pointer.</summary>
    public bool DraggingElement => _held >= 0;

    /// <summary>The held element has <c>OnClick</c> as well: a release over it is a click.</summary>
    public bool HeldHasClick => _held >= 0 && _nodes[_held].HasClick;

    // The element's rectangle as presented, and the point in its own space (its transforms undone).
    private RectF PresentedRect(int node) =>
        Snapshot != null && Snapshot.TryGetBounds(node + 1, out RectF presented) ? presented : _nodes[node].SentRect;

    private Vector2 LocalPoint(int node, RectF rect, float x, float y)
    {
        if (Snapshot != null && Snapshot.TryMapToLocal(node + 1, x, y, out Vector2 at))
        {
            return new Vector2(at.X - rect.X, at.Y - rect.Y);
        }

        return new Vector2(x - rect.X, y - rect.Y);
    }

    private int HandlerAbove(int node, InputKind kind)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return -1;
            }

            if (!_nodes[node].HasInput)
            {
                continue;
            }

            ref InputDesc<TMsg> input = ref _inputs[node];
            bool has = kind switch
            {
                InputKind.Drag => input.Drag != null,
                InputKind.Move => input.Move != null,
                InputKind.Wheel => input.Wheel != null,
                InputKind.DoubleClick => input.HasDoubleClick,
                _ => input.TakesFocus,
            };
            if (has)
            {
                return node;
            }
        }

        return -1;
    }

    private enum InputKind : byte { Focus, Drag, Move, Wheel, DoubleClick }

    // Inside an element made with KeepsFocus: a press there leaves the focus alone.
    private bool KeepsFocusAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && _inputs[node].KeepsFocus)
            {
                return true;
            }
        }

        return false;
    }

    // Pointer --------------------------------------------------------------------------------------

    /// <summary>
    /// A press over an element with <c>OnDrag</c> (or inside one): it takes the pointer until the release, and is
    /// focused if it can be. Returns true if one took the press; <paramref name="deliver"/> and its message if its
    /// hook wants the press delivered.
    /// </summary>
    public bool ElementPointerDown(
        int hitVisualId,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        double now,
        out bool deliver,
        out TMsg message)
    {
        deliver = false;
        message = default;
        int node = HandlerAbove(NodeOf(hitVisualId), InputKind.Drag);
        if (node < 0)
        {
            return false;
        }

        _now = now;
        LastCommands = 0;
        FocusForPress(node);
        _held = node;
        _heldDrag = _inputs[node].Drag;
        _heldMessage = _inputs[node].DragMessage;
        if (_nodes[node].Paint.HasPressedPaint)
        {
            _pressed = node;
            SyncPaint(node, interaction: true);
        }

        PointerDrag drag = _inputs[node].Drag!;
        RectF rect = PresentedRect(node);
        Vector2 local = LocalPoint(node, rect, x, y);
        drag.Phase = DragPhase.Down;
        drag.Bounds = rect;
        drag.Size = new Vector2(rect.Width, rect.Height);
        drag.WindowPoint = drag.StartWindowPoint = new Vector2(x, y);
        drag.Point = drag.StartPoint = local;
        drag.Clicks = Math.Max(1, clicks);
        drag.Modifiers = modifiers;
        drag.Cancelled = false;
        deliver = drag.Fire(out bool redraw);
        if (redraw)
        {
            _renderRequested = true;
        }

        message = _inputs[node].DragMessage;
        return true;
    }

    /// <summary>While an element holds the pointer: the move. Returns true while one is held.</summary>
    public bool ElementPointerMove(float x, float y, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int node = _held;
        if (node < 0)
        {
            return false;
        }

        if (!_nodes[node].Alive || !_nodes[node].HasInput || _inputs[node].Drag is not { } drag)
        {
            GiveUpHeld();
            return false;
        }

        RectF rect = PresentedRect(node);
        drag.Phase = DragPhase.Move;
        drag.WindowPoint = new Vector2(x, y);
        drag.Point = LocalPoint(node, rect, x, y);
        deliver = drag.Fire(out bool redraw);
        if (redraw)
        {
            _renderRequested = true;
        }

        message = _inputs[node].DragMessage;
        return true;
    }

    /// <summary>
    /// The release (or, with <paramref name="cancelled"/>, Escape or the window losing the pointer) of a held element.
    /// Returns true if one was held.
    /// </summary>
    public bool ElementPointerUp(float x, float y, bool cancelled, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int node = _held;
        if (node < 0)
        {
            return false;
        }

        if (!_nodes[node].Alive || !_nodes[node].HasInput || _inputs[node].Drag is not { } drag)
        {
            GiveUpHeld();
            return true;
        }

        _held = -1;
        _heldDrag = null;
        if (_pressed == node && !_nodes[node].HasClick) // a clickable one is released by PointerUp, which clicks it
        {
            _pressed = -1;
            SyncPaint(node, interaction: true);
        }

        drag.Phase = DragPhase.Up;
        drag.Cancelled = cancelled;
        if (!cancelled)
        {
            RectF rect = PresentedRect(node);
            drag.WindowPoint = new Vector2(x, y);
            drag.Point = LocalPoint(node, rect, x, y);
        }

        deliver = drag.Fire(out bool redraw);
        if (redraw)
        {
            _renderRequested = true;
        }

        message = _inputs[node].DragMessage;
        return true;
    }

    /// <summary>
    /// The held element's drag was given up since the host last asked: its element went, was disabled or a modal
    /// opened over it, and the cancelled release is queued (<see cref="TryTakeMessage"/>). A move not yet delivered is
    /// stale then: the drag already reads as released.
    /// </summary>
    public bool TakeHeldGivenUp()
    {
        bool givenUp = _heldGivenUp;
        _heldGivenUp = false;
        return givenUp;
    }

    // The held element went, was disabled, lost its OnDrag or a modal opened over it: its drag hears a cancelled
    // release, as for Escape, rather than holding on to a press that will never be released.
    private void GiveUpHeld()
    {
        _held = -1;
        PointerDrag? drag = _heldDrag;
        _heldDrag = null;
        if (drag == null)
        {
            return;
        }

        drag.Phase = DragPhase.Up;
        drag.Cancelled = true;
        _heldGivenUp = true;
        if (drag.Fire(out bool redraw))
        {
            QueueMessage(_heldMessage);
        }

        if (redraw)
        {
            _renderRequested = true;
        }
    }

    // After an update: the held element still takes the pointer, under no modal it isn't in, or its drag is given up.
    private void CheckHeld()
    {
        if (_held < 0)
        {
            return;
        }

        int held = _held;
        int modal = TopModal();
        bool hasDrag = _nodes[held].Alive && _nodes[held].HasInput && _inputs[held].Drag != null;
        if (hasDrag && (modal < 0 || IsInside(held, modal)))
        {
            _heldDrag = _inputs[held].Drag;
            _heldMessage = _inputs[held].DragMessage;
            return;
        }

        if (_pressed == held)
        {
            _pressed = -1;
            SyncInteraction(held);
        }

        GiveUpHeld();
    }

    /// <summary>
    /// Gives up a held element's drag (Escape, the window losing the pointer); as a release with <c>Cancelled</c>.
    /// </summary>
    public bool ElementDragCancel(out bool deliver, out TMsg message) =>
        ElementPointerUp(float.NaN, float.NaN, cancelled: true, out deliver, out message);

    /// <summary>The second press of a double click over an element with <c>OnDoubleClick</c> (or inside one).</summary>
    /// <summary>
    /// What a press at <paramref name="hitVisualId"/> presses, for counting a double click: the nearest list row or
    /// element that takes clicks, double clicks or drags round it, or (-1, 0) when none does. Two quick presses make a
    /// double click only on the same one, not on two neighbouring rows; in text, which has none, a double click may
    /// go from one word or span to the next as the system counts it.
    /// </summary>
    public (int Node, long Key) PressTarget(int hitVisualId)
    {
        int hitNode = NodeOf(hitVisualId);
        for (int node = hitNode; node >= 0; node = _nodes[node].Parent)
        {
            if (IsListRow(node)
                || _nodes[node].HasClick
                || _nodes[node].Draggable
                || HandlerAbove(node, InputKind.DoubleClick) == node)
            {
                return Identity(node);
            }
        }

        return (-1, 0);

        // The node and its key: a slot taken again by another element is another target.
        (int Node, long Key) Identity(int node) => (node, _nodes[node].Key);
    }

    public bool ElementDoubleClick(int hitVisualId, out TMsg message)
    {
        int node = HandlerAbove(NodeOf(hitVisualId), InputKind.DoubleClick);
        message = node >= 0 ? _inputs[node].DoubleClick : default;
        return node >= 0;
    }

    /// <summary>
    /// A wheel over an element with <c>OnWheel</c> (or inside one). Returns true if one took it; false leaves it to
    /// scroll containers. One inside the scroller a run of wheel events is latched to (<see cref="Wheel"/>) is passed
    /// over, so a fling down a page goes past a map or a terminal that comes under the pointer.
    /// </summary>
    public bool ElementWheel(
        int hitVisualId,
        float x,
        float y,
        float dx,
        float dy,
        KeyModifiers modifiers,
        double now,
        out bool deliver,
        out TMsg message)
    {
        deliver = false;
        message = default;
        int hit = NodeOf(hitVisualId);
        int latch = -1;
        if (modifiers == KeyModifiers.None && LatchedWheel(hit, now, out int latched))
        {
            latch = latched;
        }

        for (int node = HandlerAbove(hit, InputKind.Wheel);
            node >= 0;
            node = HandlerAbove(_nodes[node].Parent, InputKind.Wheel))
        {
            if (!InsideOutOfNoPopup(hit, node))
            {
                break; // a popup's wheel isn't the page's that made it
            }

            if (latch >= 0 && node != latch && IsInside(node, latch))
            {
                continue;
            }

            WheelState wheel = _inputs[node].Wheel!;
            wheel.Delta = new Vector2(dx, dy);
            wheel.Point = LocalPoint(node, PresentedRect(node), x, y);
            wheel.Modifiers = modifiers;
            if (!wheel.Fire())
            {
                continue;
            }

            deliver = true;
            message = _inputs[node].WheelMessage;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Where the pointer is now, for elements with <c>OnPointerMove</c>: the one it left is told once, the one it is
    /// over gets the point. The messages are queued (<see cref="TryTakeMessage"/>). -1 when the pointer left the
    /// window.
    /// </summary>
    public void ElementHover(int hitVisualId, float x, float y)
    {
        int node = hitVisualId < 0 ? -1 : HandlerAbove(NodeOf(hitVisualId), InputKind.Move);
        if (_moveOwner >= 0
            && _moveOwner != node
            && _nodes[_moveOwner].Alive
            && _nodes[_moveOwner].HasInput
            && _inputs[_moveOwner].Move is { } left)
        {
            left.Inside = false;
            if (left.Fire())
            {
                QueueMessage(_inputs[_moveOwner].MoveMessage);
            }
        }

        _moveOwner = node;
        if (node < 0)
        {
            return;
        }

        PointerState over = _inputs[node].Move!;
        RectF rect = PresentedRect(node);
        over.Inside = true;
        over.WindowPoint = new Vector2(x, y);
        over.Point = LocalPoint(node, rect, x, y);
        over.Size = new Vector2(rect.Width, rect.Height);
        if (over.Fire())
        {
            QueueMessage(_inputs[node].MoveMessage);
        }
    }

    /// <summary>True if an element under the pointer (or that it just left) has <c>OnPointerMove</c>.</summary>
    public bool WantsHover(int hitVisualId) =>
        _moveOwner >= 0 || (hitVisualId > 0 && HandlerAbove(NodeOf(hitVisualId), InputKind.Move) >= 0);

    // A press focuses the nearest element that takes the focus, without the keyboard's ring.
    private void FocusForPress(int node)
    {
        int focusable = HandlerAbove(node, InputKind.Focus);
        SetFocus(focusable);
        if (focusable >= 0 && _focused == focusable)
        {
            _quietFocus = true;
            SyncPaint(focusable, interaction: true);
        }
    }

    /// <summary>
    /// The element's rectangle in the window as last presented (laid out, if not yet drawn), by its key.
    /// </summary>
    public bool TryGetBounds(string key, out RectF bounds) => TryGetBoundsOfKey(ElementIds.Of(key), out bounds);

    /// <inheritdoc cref="TryGetBounds(string, out RectF)"/>
    public bool TryGetBounds(int key, out RectF bounds) => TryGetBoundsOfKey(ElementIds.Of(key), out bounds);

    /// <summary>
    /// Whether the pointer is over the element with this key or anything inside it (a panel held open while
    /// someone reaches into it), as of the last pointer move.
    /// </summary>
    public bool PointerIsIn(string key) => HoldsKeyed(_pointerHit, ElementIds.Of(key));

    /// <inheritdoc cref="PointerIsIn(string)"/>
    public bool PointerIsIn(int key) => HoldsKeyed(_pointerHit, ElementIds.Of(key));

    /// <summary>
    /// Whether the focus is on the element with this key or anything inside it, as CSS's <c>:focus-within</c>.
    /// </summary>
    public bool FocusIsIn(string key) => HoldsKeyed(_focused, ElementIds.Of(key));

    /// <inheritdoc cref="FocusIsIn(string)"/>
    public bool FocusIsIn(int key) => HoldsKeyed(_focused, ElementIds.Of(key));

    // Whether node is an element with this key or below one.
    private bool HoldsKeyed(int node, long key)
    {
        for (; node >= 0 && _nodes[node].Alive; node = _nodes[node].Parent)
        {
            if (_nodes[node].Key == key)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The element's rectangle from the layout that just ran, by its key: what an <c>OnResize</c> message reports,
    /// where
    /// <see cref="TryGetBounds(string, out RectF)"/> still gives the frame on screen, laid out before the resize.
    /// </summary>
    public bool TryGetLaidOutBounds(string key, out RectF bounds) =>
        TryGetLaidOutBoundsOfKey(ElementIds.Of(key), out bounds);

    /// <inheritdoc cref="TryGetLaidOutBounds(string, out RectF)"/>
    public bool TryGetLaidOutBounds(int key, out RectF bounds) =>
        TryGetLaidOutBoundsOfKey(ElementIds.Of(key), out bounds);

    private bool TryGetLaidOutBoundsOfKey(long key, out RectF bounds)
    {
        for (int node = 0; node < _highWater; node++)
        {
            if (!_nodes[node].Alive || _nodes[node].Key != key)
            {
                continue;
            }

            bounds = _nodes[node].Rect;
            return true;
        }

        bounds = default;
        return false;
    }

    private bool TryGetBoundsOfKey(long key, out RectF bounds)
    {
        for (int node = 0; node < _highWater; node++)
        {
            if (!_nodes[node].Alive || _nodes[node].Key != key)
            {
                continue;
            }

            // Where it is on screen, else where it was last sent, else where it was laid out.
            if (Snapshot != null && Snapshot.TryGetBounds(node + 1, out RectF presented))
            {
                bounds = presented;
            }
            else if (_nodes[node].HasSentRect)
            {
                bounds = _nodes[node].SentRect;
            }
            else
            {
                bounds = _nodes[node].Rect;
            }

            return true;
        }

        bounds = default;
        return false;
    }

    private int NodeOfKey(long key)
    {
        for (int node = 0; node < _highWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Key == key)
            {
                return node;
            }
        }

        return -1;
    }

    // A key on a control that hands back its body to fill (a table, an expander) names the whole control, but what
    // scrolls and takes the focus is a part inside it: a table's rows, an expander's header. Any other element is
    // itself.
    private int InnerPart(int node)
    {
        if (node < 0)
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].MainPart)
            {
                return child;
            }
        }

        ControlPart inner = _nodes[node].Part switch
        {
            ControlPart.Table => ControlPart.TableBody,
            ControlPart.PasswordBox or ControlPart.NumberField or ControlPart.SearchBox => ControlPart.FieldText,
            _ => ControlPart.None,
        };
        if (inner == ControlPart.None)
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Part == inner)
            {
                return child;
            }
        }

        return node;
    }

    /// <summary>Focuses the first element with this key, as a click or Tab would (scrolling it into view). False
    /// when there is none, or it doesn't take the focus.</summary>
    public bool FocusById(string key, double now) => FocusNodeOfKey(ElementIds.Of(key), now);

    /// <summary>
    /// Focuses the first element with this int key, as <see cref="FocusById(string, double)"/> does.
    /// </summary>
    public bool FocusById(int key, double now) => FocusNodeOfKey(ElementIds.Of(key), now);

    private bool FocusNodeOfKey(long elementKey, double now)
    {
        int node = InnerPart(NodeOfKey(elementKey));
        if (node >= 0 && IsListContainer(node))
        {
            // A tree or table takes the focus on its current row; while that row is scrolled off and not realised,
            // the list holds the focus for it, as it does when a key moves there. Not scrolled: a ScrollToRow
            // beside this one decides what shows.
            int row = RowNode(node, CurrentRow(node));
            node = row >= 0 ? row : node;
        }
        else if (node < 0 || !IsFocusable(node))
        {
            return false;
        }

        _now = now;
        if (PointerLed)
        {
            QuietFocus(node);
        }
        else
        {
            SetFocus(node);
        }

        return true;
    }

    /// <summary>
    /// Scrolls every scroller the element is in, innermost first, so the element shows; false if there is none.
    /// </summary>
    public bool RevealVisual(int visualId, double now, float margin = 8)
    {
        int node = NodeOf(visualId);
        if (node < 0)
        {
            return false;
        }

        _now = now;
        RectF rect = _nodes[node].Rect;
        for (int scroller = _nodes[node].Parent; scroller >= 0; scroller = _nodes[scroller].Parent)
        {
            if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            RectF origin = _nodes[scroller].Rect;
            var withMargin = new RectF(
                rect.X - origin.X - margin,
                rect.Y - origin.Y - margin,
                rect.Width + (2 * margin),
                rect.Height + (2 * margin));
            Send(CompositorCommand.Reveal(scroller + 1, withMargin, _now));
        }

        return true;
    }

    /// <summary>Scrolls the nearest scroller around the first element with this key so the element shows.</summary>
    public bool RevealById(string key, double now)
    {
        int node = NodeOfKey(ElementIds.Of(key));
        if (node < 0)
        {
            return false;
        }

        _now = now;
        RevealInScroller(node);
        return true;
    }

    // The scroller an app means by a key: the element itself, or a table's rows.
    private int ScrollerOfKey(string key)
    {
        int node = InnerPart(NodeOfKey(ElementIds.Of(key)));
        return node >= 0 && (_nodes[node].Virtual || _nodes[node].Layout.Scroll != ScrollMode.None) ? node : -1;
    }

    /// <summary>
    /// How far the scroller keyed <paramref name="key"/> (a <c>Scroll()</c> box, a <c>Virtualize</c> list, a table by
    /// its own key) is scrolled from its start, in logical px, as last presented. False if no scroller has the key.
    /// </summary>
    public bool TryGetScrollOffset(string key, out Vector2 offset)
    {
        offset = default;
        int node = ScrollerOfKey(key);
        if (node < 0 || Snapshot == null)
        {
            return false;
        }

        Snapshot.TryGetScrollOffset(node + 1, out offset);
        offset.Y += (float)_nodes[node].VOrigin; // a long list of measured rows is laid out a band at a time
        return true;
    }

    /// <summary>
    /// How far the scroller keyed <paramref name="key"/> can go from its start, as last laid out: its content less
    /// what it shows, on each axis (a long list of measured rows' whole document). False if no scroller has the key.
    /// </summary>
    public bool TryGetScrollRange(string key, out Vector2 range)
    {
        range = default;
        int node = ScrollerOfKey(key);
        if (node < 0 || !_nodes[node].HasSentExtent)
        {
            return false;
        }

        ref Node scroller = ref _nodes[node];
        Vector2 extent = DocumentExtent(ref scroller);
        range = Vector2.Max(Vector2.Zero, extent - new Vector2(scroller.Rect.Width, scroller.Rect.Height));
        return true;
    }

    /// <summary>
    /// Puts the scroller keyed <paramref name="key"/> at <paramref name="x"/>, <paramref name="y"/> from its start at
    /// once, as far as it goes: a place kept in a history, put back. NaN leaves that axis as it is. False if no
    /// scroller has the key.
    /// </summary>
    public bool ScrollById(string key, float x, float y, double now)
    {
        int node = ScrollerOfKey(key);
        if (node < 0)
        {
            return false;
        }

        _now = now;
        ref Node scroller = ref _nodes[node];
        if (!float.IsNaN(y) && scroller.VRows is { } rows && scroller.SentDocExtent > 0)
        {
            // Past the band laid out: the row there goes to the top when the list is next laid out.
            double within = Math.Max(0, y - scroller.Layout.Padding.Top);
            int row = rows.RowAt(within, scroller.Layout.Gap);
            rows.ShowAtTop(row, (float)(within - DocumentTop(ref scroller, row)));
            y = float.NaN;
        }

        if (!float.IsNaN(y))
        {
            float max = scroller.HasSentExtent ? MathF.Max(0, scroller.SentExtent.Y - scroller.Rect.Height) : 0;
            y = Math.Clamp(y, 0, max);
        }

        if (!float.IsNaN(x))
        {
            float max = scroller.HasSentExtent ? MathF.Max(0, scroller.SentExtent.X - scroller.Rect.Width) : 0;
            x = Math.Clamp(x, 0, max);
        }

        Send(CompositorCommand.ScrollTo(node + 1, x, y, ScrollToMode.Snap, now));
        if (scroller.Virtual && !float.IsNaN(y))
        {
            scroller.ScrollY = y; // the rows there are realised in the next render
            Shifted(node);
        }

        _renderRequested = true;
        return true;
    }

    /// <summary>Scrolls a <c>Virtualize</c> list (the first element with <paramref name="listKey"/>) so row
    /// <paramref name="row"/> shows, whether or not that row is realised yet: at the nearer edge, or the middle with
    /// <paramref name="centred"/>.</summary>
    public bool RevealRow(string listKey, int row, double now, bool centred = false)
    {
        int node = InnerPart(NodeOfKey(ElementIds.Of(listKey)));
        if (node < 0 || !_nodes[node].Virtual || row < 0 || row >= _nodes[node].VCount)
        {
            return false;
        }

        RevealRowOf(node, row, now, centred);
        return true;
    }

    private void RevealRowOf(int list, int row, double now, bool centred = false)
    {
        // The first and last rows take the list's padding with them: revealing the newest message of a chat goes to
        // the very end, where the list keeps to the end as messages come, not a padding's width short of it.
        ref Node node = ref _nodes[list];
        if (node.VRows is { } rows && node.SentDocExtent > 0)
        {
            // A row out of the part of a long document laid out is put at the top; the next layout moves the part.
            double top = DocumentTop(ref node, row) - node.VOrigin;
            if (top < 0 || top + node.Rect.Height > node.SentExtent.Y)
            {
                rows.ShowAtTop(row);
                return;
            }
        }

        RectF rect = RowRect(list, row);
        if (row == 0)
        {
            rect = new RectF(rect.X, 0, rect.Width, rect.Bottom);
        }

        if (row == node.VCount - 1)
        {
            rect = new RectF(rect.X, rect.Y, rect.Width, rect.Height + node.Layout.Padding.Bottom);
        }

        Send(CompositorCommand.Reveal(list + 1, rect, now, centred));
    }

    // Keys ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The next element key handler for a key, walking out from the focused element: each element's <c>OnKey</c>, then
    /// its <c>OnStep</c>. Start with <paramref name="cursor"/> at -1. Each true return is one handler's turn:
    /// deliver the message if <paramref name="deliver"/>; stop if <paramref name="key"/> is null (a step took it)
    /// or its <see cref="KeyState.Handled"/> is still true afterwards, otherwise call again.
    /// </summary>
    public bool NextKeyHandler(
        int keyCode,
        KeyModifiers modifiers,
        bool repeat,
        ref int cursor,
        out bool deliver,
        out TMsg message,
        out KeyState? key)
    {
        deliver = false;
        message = default;
        key = null;
        int node, phase;
        if (cursor == -1)
        {
            node = _focused;
            phase = 0;
        }
        else
        {
            node = cursor >> 1;
            phase = cursor & 1;
        }

        for (; node >= 0 && node < _highWater && _nodes[node].Alive; node = _nodes[node].Parent, phase = 0)
        {
            if (_nodes[node].Disabled)
            {
                break;
            }

            if (!_nodes[node].HasInput)
            {
                continue;
            }

            ref InputDesc<TMsg> input = ref _inputs[node];
            // Tab moves the focus, unless a field is offering suggestions: then it picks one. The focused element, a
            // field and its box, can keep Tab or Shift+Tab by binding that chord itself, an editor indenting.
            bool movesFocus = keyCode == Keys.Tab && (modifiers & ~KeyModifiers.Shift) == 0
                && FocusedEditor is not { Suggesting: true }
                && !(OfTheFocus(node) && BoundKey(input.KeyBindings, keyCode, modifiers) is not null);
            if (phase == 0 && !movesFocus && BoundKey(input.KeyBindings, keyCode, modifiers) is { } bound)
            {
                cursor = (node << 1) | 1;
                deliver = true;
                message = bound;
                return true;
            }

            if (phase == 0 && input.Key is { } state && !movesFocus)
            {
                cursor = (node << 1) | 1;
                state.Key = keyCode;
                state.Modifiers = modifiers;
                state.Repeat = repeat;
                state.Handled = true;
                deliver = state.Fire();
                if (!deliver)
                {
                    state.Handled = false;
                }

                message = input.KeyMessage;
                key = state;
                return true;
            }

            if (input.Step is { } step && (modifiers & ~KeyModifiers.Shift) == 0)
            {
                int steps = StepOf(keyCode, input.StepAxis, out bool toStart, out bool toEnd);
                if (steps == 0 && !toStart && !toEnd)
                {
                    continue;
                }

                cursor = -2;
                step.Steps = steps;
                step.ToStart = toStart;
                step.ToEnd = toEnd;
                step.Target = double.NaN;
                step.Modifiers = modifiers;
                deliver = step.Fire();
                message = input.StepMessage;
                return true;
            }
        }

        cursor = -2;
        return false;
    }

    // The command an element's OnKey(key, ...) binds to this key, the keypad's Enter as Enter.
    private TMsg? BoundKey(int binding, int keyCode, KeyModifiers modifiers)
    {
        int key = keyCode == Keys.KeypadEnter ? Keys.Enter : keyCode;
        for (; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            ref KeyBinding<TMsg> bound = ref _renderKeyBindings[binding - 1];
            if (bound.Chord.Matches(key, modifiers))
            {
                return bound.Message;
            }
        }

        return null;
    }

    // The focused element, or the box round the focused text of a field.
    private bool OfTheFocus(int node) =>
        node == _focused
        || (_focused >= 0
            && node == _nodes[_focused].Parent
            && _nodes[_focused].Part == ControlPart.FieldText
            && IsFieldBox(_nodes[node].Part));

    // A single-line field gives up Escape, Up and Down (and Enter) to its OnKey: one that sees every key, or one that
    // binds this one with any modifiers; a field in a box (a search field) to the box's too.
    private bool TakesKey(int node, int keyCode)
    {
        int box = _nodes[node].Parent;
        bool inBox = _nodes[node].Part == ControlPart.FieldText && box >= 0 && IsFieldBox(_nodes[box].Part);
        return BindsKey(node, keyCode) || (inBox && BindsKey(box, keyCode));
    }

    private bool BindsKey(int node, int keyCode)
    {
        if (!_nodes[node].HasInput)
        {
            return false;
        }

        ref InputDesc<TMsg> input = ref _inputs[node];
        if (input.Key != null)
        {
            return true;
        }

        for (int binding = input.KeyBindings; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            if (_renderKeyBindings[binding - 1].Chord.Key == keyCode)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A key moved the focus, or would have: the ring a press hid comes back, and what is focused next rings too, until
    /// the next press. The host calls it for <c>Keys.IsNavigation</c>; Tab, F6 and a menu's or dialog's arrows call it
    /// where they move the focus.
    /// </summary>
    public void Navigated()
    {
        PointerLed = false;
        if (!_quietFocus || _focused < 0)
        {
            return;
        }

        _quietFocus = false;
        SyncPaint(RingOwner(_focused), interaction: true);
        if (_pressFocus)
        {
            _pressFocus = false;
            if (RevealGroupAt(_focused) is >= 0 and int group)
            {
                SyncReveals(group);
            }
        }
    }

    // Arrows one step, Page keys ten, Home and End to the ends. Axis 0: Right and Up forward; 1: Left and Right only;
    // 2: Up and Down only, Down forward.
    private static int StepOf(int key, byte axis, out bool toStart, out bool toEnd)
    {
        toStart = key == Keys.Home;
        toEnd = key == Keys.End;
        int sign = axis == 2 ? -1 : 1;
        return key switch
        {
            Keys.Right when axis != 2 => 1,
            Keys.Left when axis != 2 => -1,
            Keys.Up when axis == 0 => 1,
            Keys.Down when axis == 0 => -1,
            Keys.Down when axis == 2 => 1,
            Keys.Up when axis == 2 => -1,
            Keys.PageUp => 10 * sign,
            Keys.PageDown => -10 * sign,
            _ => 0,
        };
    }

    // Screen readers ----------------------------------------------------------------------------------

    /// <summary>
    /// A screen reader's increment (+1), decrement (-1) or set value (<paramref name="target"/>, NaN for none) on an
    /// element with <c>OnStep</c>. Returns false if it has none.
    /// </summary>
    public bool TryStep(int visualId, int steps, double target, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int node = NodeOf(visualId);
        if (node < 0 || _nodes[node].Disabled || !_nodes[node].HasInput || _inputs[node].Step is not { } step)
        {
            return false;
        }

        ref InputDesc<TMsg> input = ref _inputs[node];
        if (!double.IsNaN(target) && input.HasValue)
        {
            target = Math.Clamp(target, input.Min, Math.Max(input.Min, input.Max));
            steps = input.ValueStep > 0 ? (int)Math.Round((target - input.Value) / input.ValueStep) : 0;
        }

        step.Steps = steps;
        step.ToStart = step.ToEnd = false;
        step.Target = target;
        step.Modifiers = KeyModifiers.None;
        deliver = step.Fire();
        message = input.StepMessage;
        return true;
    }

    /// <summary>
    /// A screen reader's expand or collapse: a click on an element that says it is <c>Expanded</c> (or a built-in
    /// menu) when it is in the other state. Returns false if it can't be expanded or collapsed.
    /// </summary>
    public bool TryExpand(int visualId, bool expand, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int node = NodeOf(visualId);
        if (node < 0 || _nodes[node].Disabled)
        {
            return false;
        }

        // A tree's row with children opens and closes as Right and Left do on it.
        if (_nodes[node].Part == ControlPart.TreeRow
            && _controls[node] is TreeState tree
            && (uint)_nodes[node].OptionIndex < (uint)tree.Count
            && _nodes[node].Parent >= 0)
        {
            int row = _nodes[node].OptionIndex;
            if (!tree.Rows[row].HasChildren)
            {
                return false;
            }

            if (tree.Rows[row].Expanded != expand)
            {
                tree.Ask(expand ? TreeAction.Expand : TreeAction.Collapse, row);
                message = _clicks[_nodes[node].Parent];
                deliver = true;
            }

            return true;
        }

        bool expanded;
        if (_nodes[node].HasInput && _inputs[node].Expanded != 0)
        {
            expanded = _inputs[node].Expanded == 2;
        }
        else if (_nodes[node].MenuPart is MenuPart.Title or MenuPart.Sub)
        {
            expanded = false;
        }
        else if (_selects[node] is { } select && _nodes[node].SelectPart == SelectPart.Button)
        {
            expanded = select.IsOpen;
        }
        else if (_nodes[node].Part is ControlPart.DateField or ControlPart.ColorField
            && _controls[node] is IFieldPopup popup)
        {
            expanded = popup.IsOpen;
        }
        else if (_nodes[node].Part is ControlPart.Combo or ControlPart.ChipField
            && _controls[node] is ComboState combo
            && combo is not PaletteCombo)
        {
            // Its list opens and closes as Alt+Down and Alt+Up do; a palette's is open while the palette is.
            if (combo.IsOpen != expand)
            {
                if (expand)
                {
                    combo.IsOpen = true;
                }
                else
                {
                    combo.Close();
                }

                _renderRequested = true;
            }

            return true;
        }
        else
        {
            return false;
        }

        if (expanded == expand)
        {
            return true;
        }

        return TryActivate(visualId, out deliver, out message);
    }

    /// <summary>
    /// A screen reader's add to or take from a list's selection: a table's row joins or leaves the rows selected,
    /// the rest kept, as Ctrl+click does. Returns false for an item whose list selects one only (a tree's row, a
    /// tab, an option), which the caller selects alone.
    /// </summary>
    public bool TrySelectItem(int visualId, bool selected, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int node = NodeOf(visualId);
        if (node < 0
            || _nodes[node].Disabled
            || !IsListRow(node)
            || _controls[node] is not TableState { CellSelection: false, Selectable: true } table)
        {
            return false;
        }

        if (table.IsSelected(_nodes[node].OptionIndex) != selected)
        {
            PressRow(node, chevron: false, KeyModifiers.Ctrl, clicks: 1, out message);
            deliver = true;
        }

        return true;
    }
}
