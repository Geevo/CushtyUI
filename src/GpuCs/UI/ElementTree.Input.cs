using System.Numerics;
using GpuCs.Platform;
using GpuCs.Compositing;

namespace GpuCs.UI;

// Custom controls: the handlers any element can have (OnKey, OnDrag, OnStep, OnPointerMove, OnWheel, OnDoubleClick),
// its cursor and what a screen reader reads of it. The tree fills in the app's state object, runs its hook and hands
// the host the message to deliver.
public sealed partial class ElementTree<TMsg>
{
    private int _held = -1;      // the element with OnDrag that holds the pointer
    private int _moveOwner = -1; // the element with OnPointerMove the pointer was last over

    private bool TakesFocus(int n) => _nodes[n].HasInput && _inputs[n].TakesFocus;

    // A control of the app's own: a press on it (or in it) isn't a row's or a field's.
    private bool IsInputControl(int n) => _nodes[n].HasInput && (_inputs[n].TakesFocus || _inputs[n].Drag != null);

    private int TabIndexOf(int n) => _nodes[n].HasInput ? _inputs[n].TabIndex : 0;

    // The pointer holds something that follows it: an OnDrag element, a column edge or colour square, a drag and drop.
    // An element the pointer moves as it goes (an OnDrag, a column edge, a colour square): what it changes follows
    // the pointer, so it is placed at once. A drag and drop is not one: only its preview follows the pointer.
    private bool PointerHolds => _held >= 0 || _sliding >= 0;

    /// <summary>True while an element with <c>OnDrag</c> holds the pointer.</summary>
    public bool DraggingElement => _held >= 0;

    /// <summary>The held element has <c>OnClick</c> as well: a release over it is a click.</summary>
    public bool HeldHasClick => _held >= 0 && _nodes[_held].HasClick;

    // The element's rectangle as presented, and the point in its own space (its transforms undone).
    private RectF PresentedRect(int n) =>
        Snapshot != null && Snapshot.TryGetBounds(n + 1, out RectF presented) ? presented : _nodes[n].SentRect;

    private Vector2 LocalPoint(int n, RectF rect, float x, float y)
    {
        if (Snapshot != null && Snapshot.TryMapToLocal(n + 1, x, y, out Vector2 at)) return new Vector2(at.X - rect.X, at.Y - rect.Y);
        return new Vector2(x - rect.X, y - rect.Y);
    }

    private int HandlerAbove(int n, InputKind kind)
    {
        for (; n >= 0; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled) return -1;
            if (!_nodes[n].HasInput) continue;
            ref InputDesc<TMsg> i = ref _inputs[n];
            bool has = kind switch
            {
                InputKind.Drag => i.Drag != null,
                InputKind.Move => i.Move != null,
                InputKind.Wheel => i.Wheel != null,
                InputKind.DoubleClick => i.HasDoubleClick,
                _ => i.TakesFocus,
            };
            if (has) return n;
        }
        return -1;
    }

    private enum InputKind : byte { Focus, Drag, Move, Wheel, DoubleClick }

    // Inside an element made with KeepsFocus: a press there leaves the focus alone.
    private bool KeepsFocusAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].HasInput && _inputs[n].KeepsFocus) return true;
        return false;
    }

    // Pointer --------------------------------------------------------------------------------------

    /// <summary>
    /// A press over an element with <c>OnDrag</c> (or inside one): it takes the pointer until the release, and is
    /// focused if it can be. Returns true if one took the press; <paramref name="deliver"/> and its message if its
    /// hook wants the press delivered.
    /// </summary>
    public bool ElementPointerDown(int hitVisualId, float x, float y, int clicks, KeyModifiers modifiers, double now, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int n = HandlerAbove(NodeOf(hitVisualId), InputKind.Drag);
        if (n < 0) return false;
        _now = now;
        LastCommands = 0;
        FocusForPress(n);
        _held = n;
        if (_nodes[n].Paint.HasPressedFill)
        {
            _pressed = n;
            SyncPaint(n, interaction: true);
        }
        PointerDrag drag = _inputs[n].Drag!;
        RectF rect = PresentedRect(n);
        Vector2 local = LocalPoint(n, rect, x, y);
        drag.Phase = DragPhase.Down;
        drag.Bounds = rect;
        drag.Size = new Vector2(rect.Width, rect.Height);
        drag.WindowPoint = drag.StartWindowPoint = new Vector2(x, y);
        drag.Point = drag.StartPoint = local;
        drag.Clicks = Math.Max(1, clicks);
        drag.Modifiers = modifiers;
        drag.Cancelled = false;
        deliver = drag.Fire(out bool redraw);
        if (redraw) _renderRequested = true;
        message = _inputs[n].DragMessage;
        return true;
    }

    /// <summary>While an element holds the pointer: the move. Returns true while one is held.</summary>
    public bool ElementPointerMove(float x, float y, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int n = _held;
        if (n < 0) return false;
        if (!_nodes[n].Alive || !_nodes[n].HasInput || _inputs[n].Drag is not { } drag) { _held = -1; return false; }
        RectF rect = PresentedRect(n);
        drag.Phase = DragPhase.Move;
        drag.WindowPoint = new Vector2(x, y);
        drag.Point = LocalPoint(n, rect, x, y);
        deliver = drag.Fire(out bool redraw);
        if (redraw) _renderRequested = true;
        message = _inputs[n].DragMessage;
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
        int n = _held;
        if (n < 0) return false;
        _held = -1;
        if (_pressed == n && !_nodes[n].HasClick) // a clickable one is released by PointerUp, which clicks it
        {
            _pressed = -1;
            SyncPaint(n, interaction: true);
        }
        if (!_nodes[n].Alive || !_nodes[n].HasInput || _inputs[n].Drag is not { } drag) return true;
        drag.Phase = DragPhase.Up;
        drag.Cancelled = cancelled;
        if (!cancelled)
        {
            RectF rect = PresentedRect(n);
            drag.WindowPoint = new Vector2(x, y);
            drag.Point = LocalPoint(n, rect, x, y);
        }
        deliver = drag.Fire(out bool redraw);
        if (redraw) _renderRequested = true;
        message = _inputs[n].DragMessage;
        return true;
    }

    /// <summary>Gives up a held element's drag (Escape, the window losing the pointer); as a release with <c>Cancelled</c>.</summary>
    public bool ElementDragCancel(out bool deliver, out TMsg message) =>
        ElementPointerUp(float.NaN, float.NaN, cancelled: true, out deliver, out message);

    /// <summary>The second press of a double click over an element with <c>OnDoubleClick</c> (or inside one).</summary>
    public bool ElementDoubleClick(int hitVisualId, out TMsg message)
    {
        int n = HandlerAbove(NodeOf(hitVisualId), InputKind.DoubleClick);
        message = n >= 0 ? _inputs[n].DoubleClick : default;
        return n >= 0;
    }

    /// <summary>
    /// A wheel over an element with <c>OnWheel</c> (or inside one). Returns true if one took it; false leaves it to
    /// scroll containers.
    /// </summary>
    public bool ElementWheel(int hitVisualId, float x, float y, float dx, float dy, KeyModifiers modifiers, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        for (int n = HandlerAbove(NodeOf(hitVisualId), InputKind.Wheel); n >= 0; n = HandlerAbove(_nodes[n].Parent, InputKind.Wheel))
        {
            WheelState wheel = _inputs[n].Wheel!;
            wheel.Delta = new Vector2(dx, dy);
            wheel.Point = LocalPoint(n, PresentedRect(n), x, y);
            wheel.Modifiers = modifiers;
            if (!wheel.Fire()) continue;
            deliver = true;
            message = _inputs[n].WheelMessage;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Where the pointer is now, for elements with <c>OnPointerMove</c>: the one it left is told once, the one it is
    /// over gets the point. The messages are queued (<see cref="TryTakeMessage"/>). -1 when the pointer left the window.
    /// </summary>
    public void ElementHover(int hitVisualId, float x, float y)
    {
        int n = hitVisualId < 0 ? -1 : HandlerAbove(NodeOf(hitVisualId), InputKind.Move);
        if (_moveOwner >= 0 && _moveOwner != n && _nodes[_moveOwner].Alive && _nodes[_moveOwner].HasInput && _inputs[_moveOwner].Move is { } left)
        {
            left.Inside = false;
            if (left.Fire()) QueueMessage(_inputs[_moveOwner].MoveMessage);
        }
        _moveOwner = n;
        if (n < 0) return;
        PointerState over = _inputs[n].Move!;
        RectF rect = PresentedRect(n);
        over.Inside = true;
        over.WindowPoint = new Vector2(x, y);
        over.Point = LocalPoint(n, rect, x, y);
        over.Size = new Vector2(rect.Width, rect.Height);
        if (over.Fire()) QueueMessage(_inputs[n].MoveMessage);
    }

    /// <summary>True if an element under the pointer (or that it just left) has <c>OnPointerMove</c>.</summary>
    public bool WantsHover(int hitVisualId) => _moveOwner >= 0 || (hitVisualId > 0 && HandlerAbove(NodeOf(hitVisualId), InputKind.Move) >= 0);

    // A press focuses the nearest element that takes the focus, without the keyboard's ring.
    private void FocusForPress(int n)
    {
        int f = HandlerAbove(n, InputKind.Focus);
        SetFocus(f);
        if (f >= 0 && _focused == f)
        {
            _quietFocus = true;
            SyncPaint(f, interaction: true);
        }
    }

    /// <summary>The element's rectangle in the window as last presented (laid out, if not yet drawn), by its key.</summary>
    public bool TryGetBounds(string key, out RectF bounds) => TryGetBoundsOfKey(ElementKeys.Of(key), out bounds);

    /// <inheritdoc cref="TryGetBounds(string, out RectF)"/>
    public bool TryGetBounds(int key, out RectF bounds) => TryGetBoundsOfKey(ElementKeys.Of(key), out bounds);

    /// <summary>
    /// The element's rectangle from the layout that just ran, by its key: what an <c>OnResize</c> message reports, where
    /// <see cref="TryGetBounds(string, out RectF)"/> still gives the frame on screen, laid out before the resize.
    /// </summary>
    public bool TryGetLaidOutBounds(string key, out RectF bounds) => TryGetLaidOutBoundsOfKey(ElementKeys.Of(key), out bounds);

    /// <inheritdoc cref="TryGetLaidOutBounds(string, out RectF)"/>
    public bool TryGetLaidOutBounds(int key, out RectF bounds) => TryGetLaidOutBoundsOfKey(ElementKeys.Of(key), out bounds);

    private bool TryGetLaidOutBoundsOfKey(long key, out RectF bounds)
    {
        for (int n = 0; n < _highWater; n++)
        {
            if (!_nodes[n].Alive || _nodes[n].Key != key) continue;
            bounds = _nodes[n].Rect;
            return true;
        }
        bounds = default;
        return false;
    }

    private bool TryGetBoundsOfKey(long key, out RectF bounds)
    {
        for (int n = 0; n < _highWater; n++)
        {
            if (!_nodes[n].Alive || _nodes[n].Key != key) continue;
            bounds = Snapshot != null && Snapshot.TryGetBounds(n + 1, out RectF presented) ? presented
                : _nodes[n].HasSentRect ? _nodes[n].SentRect : _nodes[n].Rect;
            return true;
        }
        bounds = default;
        return false;
    }

    private int NodeOfKey(long key)
    {
        for (int n = 0; n < _highWater; n++)
            if (_nodes[n].Alive && _nodes[n].Key == key) return n;
        return -1;
    }

    /// <summary>Focuses the first element with this key, as a click or Tab would (scrolling it into view). False
    /// when there is none, or it doesn't take the focus.</summary>
    public bool FocusKeyed(string key, double now) => FocusNodeOfKey(ElementKeys.Of(key), now);

    /// <summary>Focuses the first element with this int key, as <see cref="FocusKeyed(string, double)"/> does.</summary>
    public bool FocusKeyed(int key, double now) => FocusNodeOfKey(ElementKeys.Of(key), now);

    private bool FocusNodeOfKey(long elementKey, double now)
    {
        int n = NodeOfKey(elementKey);
        if (n < 0 || !IsFocusable(n)) return false;
        _now = now;
        if (PointerLed) QuietFocus(n);
        else SetFocus(n);
        return true;
    }

    /// <summary>Scrolls every scroller the element is in, innermost first, so the element shows; false if there is none.</summary>
    public bool RevealVisual(int visualId, double now, float margin = 8)
    {
        int n = NodeOf(visualId);
        if (n < 0) return false;
        _now = now;
        RectF r = _nodes[n].Rect;
        for (int s = _nodes[n].Parent; s >= 0; s = _nodes[s].Parent)
        {
            if (_nodes[s].Layout.Scroll == ScrollMode.None) continue;
            RectF origin = _nodes[s].Rect;
            Send(CompositorCommand.Reveal(s + 1, new RectF(r.X - origin.X - margin, r.Y - origin.Y - margin, r.Width + 2 * margin, r.Height + 2 * margin), _now));
        }
        return true;
    }

    /// <summary>Scrolls the nearest scroller around the first element with this key so the element shows.</summary>
    public bool RevealKeyed(string key, double now)
    {
        int n = NodeOfKey(ElementKeys.Of(key));
        if (n < 0) return false;
        _now = now;
        RevealInScroller(n);
        return true;
    }

    /// <summary>Scrolls a <c>Virtualize</c> list (the first element with <paramref name="listKey"/>) so row
    /// <paramref name="row"/> shows, whether or not that row is realised yet.</summary>
    public bool RevealRow(string listKey, int row, double now)
    {
        int n = NodeOfKey(ElementKeys.Of(listKey));
        if (n < 0 || !_nodes[n].Virtual || row < 0 || row >= _nodes[n].VCount) return false;
        RevealRowOf(n, row, now);
        return true;
    }

    private void RevealRowOf(int n, int row, double now)
    {
        // The first and last rows take the list's padding with them: revealing the newest message of a chat goes to
        // the very end, where the list keeps to the end as messages come, not a padding's width short of it.
        RectF rect = RowRect(n, row);
        ref Node node = ref _nodes[n];
        if (row == 0) rect = new RectF(rect.X, 0, rect.Width, rect.Bottom);
        if (row == node.VCount - 1) rect = new RectF(rect.X, rect.Y, rect.Width, rect.Height + node.Layout.Padding.Bottom);
        Send(CompositorCommand.Reveal(n + 1, rect, now));
    }

    // Keys ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The next element key handler for a key, walking out from the focused element: each element's <c>OnKey</c>, then
    /// its <c>OnStep</c>. Start with <paramref name="cursor"/> at -1. Each true return is one handler's turn:
    /// deliver the message if <paramref name="deliver"/>; stop if <paramref name="key"/> is null (a step took it)
    /// or its <see cref="KeyState.Handled"/> is still true afterwards, otherwise call again.
    /// </summary>
    public bool NextKeyHandler(int keyCode, KeyModifiers modifiers, bool repeat, ref int cursor, out bool deliver, out TMsg message, out KeyState? key)
    {
        deliver = false;
        message = default;
        key = null;
        int n, phase;
        if (cursor == -1)
        {
            n = _focused;
            phase = 0;
        }
        else
        {
            n = cursor >> 1;
            phase = cursor & 1;
        }
        for (; n >= 0 && n < _highWater && _nodes[n].Alive; n = _nodes[n].Parent, phase = 0)
        {
            if (_nodes[n].Disabled) break;
            if (!_nodes[n].HasInput) continue;
            ref InputDesc<TMsg> input = ref _inputs[n];
            // Tab moves the focus, unless a field is offering suggestions: then it picks one.
            bool movesFocus = keyCode == Keys.Tab && (modifiers & ~KeyModifiers.Shift) == 0
                && FocusedEditor is not { Suggesting: true };
            if (phase == 0 && input.Key is { } state && !movesFocus)
            {
                cursor = (n << 1) | 1;
                state.Key = keyCode;
                state.Modifiers = modifiers;
                state.Repeat = repeat;
                state.Handled = true;
                deliver = state.Fire();
                if (!deliver) state.Handled = false;
                message = input.KeyMessage;
                key = state;
                if (deliver) ShowRingForKeys();
                return true;
            }
            if (input.Step is { } step && (modifiers & ~KeyModifiers.Shift) == 0)
            {
                int steps = StepOf(keyCode, input.StepAxis, out bool toStart, out bool toEnd);
                if (steps == 0 && !toStart && !toEnd) continue;
                cursor = -2;
                step.Steps = steps;
                step.ToStart = toStart;
                step.ToEnd = toEnd;
                step.Target = double.NaN;
                step.Modifiers = modifiers;
                deliver = step.Fire();
                message = input.StepMessage;
                ShowRingForKeys();
                return true;
            }
        }
        cursor = -2;
        return false;
    }

    // A key used by the focused element brings back the ring a press hid.
    private void ShowRingForKeys()
    {
        if (!_quietFocus || _focused < 0) return;
        _quietFocus = false;
        SyncPaint(RingOwner(_focused), interaction: true);
        if (_pressFocus)
        {
            _pressFocus = false;
            if (RevealGroupAt(_focused) is >= 0 and int group) SyncReveals(group);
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
        int n = NodeOf(visualId);
        if (n < 0 || _nodes[n].Disabled || !_nodes[n].HasInput || _inputs[n].Step is not { } step) return false;
        ref InputDesc<TMsg> input = ref _inputs[n];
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
    /// expander or menu) when it is in the other state. Returns false if it can't be expanded or collapsed.
    /// </summary>
    public bool TryExpand(int visualId, bool expand, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int n = NodeOf(visualId);
        if (n < 0 || _nodes[n].Disabled) return false;
        bool expanded;
        if (_nodes[n].HasInput && _inputs[n].Expanded != 0) expanded = _inputs[n].Expanded == 2;
        else if (_nodes[n].Part == ControlPart.ExpanderHeader || _nodes[n].MenuPart is MenuPart.Title or MenuPart.Sub) expanded = _nodes[n].Expanded;
        else return false;
        if (expanded == expand) return true;
        return TryActivate(visualId, out deliver, out message);
    }
}
