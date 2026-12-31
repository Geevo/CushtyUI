using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

// Custom controls: the handlers any element can have (OnKey, OnDrag, OnStep, OnPointerMove, OnWheel, OnDoubleClick),
// its cursor and what a screen reader reads of it. The tree fills in the app's state object, runs its hook and hands
// the host the message to deliver.
internal sealed partial class ElementTree<TMsg>
{
    private readonly HeldDrag _heldDrag;
    private int _moveOwner = -1; // the element with OnPointerMove the pointer was last over
    private TMsg _heldMessage; // the held element's, kept to give its drag up after it's gone
    private bool _heldGivenUp;

    private bool TakesFocus(int node) => _nodes[node].HasInput && _inputs[node].TakesFocus;

    // A control of the app's own: a press on it (or in it) isn't a row's or a field's.
    private bool IsInputControl(int node) =>
        _nodes[node].HasInput && (_inputs[node].TakesFocus || _inputs[node].Drag != null);

    private int TabIndexOf(int node) => _nodes[node].HasInput ? _inputs[node].TabIndex : 0;

    // An element the pointer moves as it goes (an OnDrag): what it changes follows the pointer, so it's placed at once.
    // A drag and drop is not one: only its preview follows the pointer.
    private bool PointerHolds => _heldDrag.Node >= 0;

    /// <summary>True while an element with <c>OnDrag</c> holds the pointer.</summary>
    public bool DraggingElement => _heldDrag.Node >= 0;

    public PointerButton DragButton => _heldDrag.Button;

    /// <summary>The held element has <c>OnClick</c> as well: a release over it is a click.</summary>
    public bool HeldHasClick => _heldDrag.Node >= 0 && _nodes[_heldDrag.Node].HasClick;

    private int HandlerAbove(int node, InputKind kind)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return -1;
            }

            if (_nodes[node].HasInput && Hears(node, kind))
            {
                return node;
            }
        }

        return -1;
    }

    // What a press of this button drags: the nearest that takes it, unless something nearer has its own use for that
    // button. So a board can be panned with the middle button from on top of the buttons and cards on it.
    private int DragAbove(int node, PointerButton button)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                if (button == PointerButton.Left)
                {
                    return -1;
                }

                continue; // it answers no button, so what it lies on does
            }

            if (_nodes[node].HasInput && _inputs[node].Drag?.Takes(button) == true)
            {
                return node;
            }

            if (KeepsPress(node, button))
            {
                return -1;
            }
        }

        return -1;
    }

    private bool KeepsPress(int node, PointerButton button) => button switch
    {
        PointerButton.Left => _nodes[node].HasClick || _nodes[node].Draggable || IsListRow(node),
        PointerButton.Middle => _nodes[node].HasMiddleClick,
        PointerButton.Right => _nodes[node].HasContextMenu,
        _ => false,
    };

    private bool Hears(int node, InputKind kind)
    {
        ref readonly InputDesc<TMsg> input = ref _inputs[node];
        return kind switch
        {
            InputKind.Move => input.Move != null,
            InputKind.Wheel => input.Wheel != null,
            InputKind.DoubleClick => input.HasDoubleClick,
            _ => input.TakesFocus && !input.NoPressFocus,
        };
    }

    private enum InputKind : byte { Focus, Move, Wheel, DoubleClick }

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
        in PlatformEvent press,
        double now,
        out bool deliver,
        out TMsg message)
    {
        deliver = false;
        message = default;
        int node = DragAbove(_nodes.OfVisual(hitVisualId), press.Button);
        if (node < 0)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        FocusForDrag(node);
        if (_nodes[node].Paint.HasPressedPaint)
        {
            _pointer.Hold(node);
            SyncPaint(node, interaction: true);
        }

        message = _heldMessage = _inputs[node].DragMessage;
        deliver = Answer(_heldDrag.Press(node, _inputs[node].Drag!, in press));
        return true;
    }

    /// <summary>While an element holds the pointer: the move. Returns true while one is held.</summary>
    public bool ElementPointerMove(float x, float y, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        if (_heldDrag.Node < 0)
        {
            return false;
        }

        if (!StillTakesDrags(_heldDrag.Node))
        {
            GiveUpHeld();
            return false;
        }

        message = _inputs[_heldDrag.Node].DragMessage;
        deliver = Answer(_heldDrag.Move(new Vector2(x, y)));
        if (_heldDrag.HasTravelled && _pointer.Pressed >= 0)
        {
            _pointer.Hold(_pointer.Pressed, taken: true); // it was dragged, so letting go doesn't click it too
        }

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
        int node = _heldDrag.Node;
        if (node < 0)
        {
            return false;
        }

        if (!StillTakesDrags(node))
        {
            GiveUpHeld();
            return true;
        }

        // A main-button click has already released it in PointerUp.
        if (_pointer.Pressed == node)
        {
            _pointer.Release();
            SyncPaint(node, interaction: true);
        }

        message = _inputs[node].DragMessage;
        deliver = Answer(_heldDrag.Release(cancelled ? null : new Vector2(x, y)));
        return true;
    }

    private bool StillTakesDrags(int node) =>
        _nodes[node].Alive && _nodes[node].HasInput && _inputs[node].Drag != null;

    // Whether the drag's message goes to the app; the window is described again if it asked.
    private bool Answer(DragReply reply)
    {
        _renderRequested |= reply.Redraws;
        return reply.Sends;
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
        _heldGivenUp = true;
        if (Answer(_heldDrag.Release(null)))
        {
            QueueMessage(_heldMessage);
        }
    }

    // After an update: the held element still takes the pointer, under no modal it isn't in, or its drag is given up.
    private void CheckHeld()
    {
        int held = _heldDrag.Node;
        if (held < 0)
        {
            return;
        }

        if (StillTakesDrags(held) && !_popups.IsUnderModal(held))
        {
            _heldDrag.Take(_inputs[held].Drag!);
            _heldMessage = _inputs[held].DragMessage;
            return;
        }

        if (_pointer.Pressed == held)
        {
            _pointer.Release();
            SyncInteraction(held);
        }

        GiveUpHeld();
    }

    /// <summary>
    /// Gives up a held element's drag (Escape, the window losing the pointer); as a release with <c>Cancelled</c>.
    /// </summary>
    public bool ElementDragCancel(out bool deliver, out TMsg message) =>
        ElementPointerUp(float.NaN, float.NaN, cancelled: true, out deliver, out message);

    /// <summary>
    /// What a press at <paramref name="hitVisualId"/> presses, for counting a double click: the nearest list row or
    /// element that takes clicks, double clicks or drags round it, or (-1, 0) when none does. Two quick presses make a
    /// double click only on the same one, not on two neighbouring rows; in text, which has none, a double click may
    /// go from one word or span to the next as the system counts it.
    /// </summary>
    public (int Node, long Key) PressTarget(int hitVisualId)
    {
        int hitNode = _nodes.OfVisual(hitVisualId);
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

    /// <summary>The second press of a double click over an element with <c>OnDoubleClick</c> (or inside one).</summary>
    public bool ElementDoubleClick(int hitVisualId, out TMsg message)
    {
        int node = HandlerAbove(_nodes.OfVisual(hitVisualId), InputKind.DoubleClick);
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
        int hit = _nodes.OfVisual(hitVisualId);
        int latch = -1;
        if (modifiers == KeyModifiers.None && _wheel.IsLatched(hit, now, out int latched))
        {
            latch = latched;
        }

        for (int node = HandlerAbove(hit, InputKind.Wheel);
            node >= 0;
            node = HandlerAbove(_nodes[node].Parent, InputKind.Wheel))
        {
            if (!_wheel.IsIn(hit, node))
            {
                break; // a popup's wheel isn't the page's that made it
            }

            if (latch >= 0 && node != latch && _nodes.IsInside(node, latch))
            {
                continue;
            }

            WheelState wheel = _inputs[node].Wheel!;
            wheel.Delta = new Vector2(dx, dy);
            wheel.Point = _onScreen.PointIn(node, new Vector2(x, y));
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
        int node = hitVisualId < 0 ? -1 : HandlerAbove(_nodes.OfVisual(hitVisualId), InputKind.Move);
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
        RectF rect = _onScreen.BoundsOf(node);
        over.Inside = true;
        over.WindowPoint = new Vector2(x, y);
        over.Point = _onScreen.PointIn(node, new Vector2(x, y));
        over.Size = new Vector2(rect.Width, rect.Height);
        if (over.Fire())
        {
            QueueMessage(_inputs[node].MoveMessage);
        }
    }

    /// <summary>True if an element under the pointer (or that it just left) has <c>OnPointerMove</c>.</summary>
    public bool WantsHover(int hitVisualId) =>
        _moveOwner >= 0 || (hitVisualId > 0 && HandlerAbove(_nodes.OfVisual(hitVisualId), InputKind.Move) >= 0);

    /// <summary>
    /// The element's rectangle in the window as last presented (laid out, if not yet drawn), by its key.
    /// </summary>
    public bool TryGetBounds(ElementId key, out RectF bounds) => TryGetBoundsOfKey(key.Value, out bounds);

    /// <summary>
    /// Whether the pointer is over the element with this key or anything inside it (a panel held open while
    /// someone reaches into it), as of the last pointer move.
    /// </summary>
    public bool PointerIsIn(ElementId key) => HoldsKeyed(_pointer.Hit, key.Value);

    /// <summary>
    /// Whether the focus is on the element with this key or anything inside it, as CSS's <c>:focus-within</c>.
    /// </summary>
    public bool FocusIsIn(ElementId key) => HoldsKeyed(_focus.Node, key.Value);

    // Whether node is an element with this key (the page's, not a control's part) or below one.
    private bool HoldsKeyed(int node, long key)
    {
        for (; node >= 0 && _nodes[node].Alive; node = _nodes[node].Parent)
        {
            if (_nodes[node].Key == key && !IsControlPart(node))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The element's rectangle from the layout that just ran, by its key: what an <c>OnResize</c> message reports,
    /// where
    /// <see cref="TryGetBounds(ElementId, out RectF)"/> still gives the frame on screen, laid out before the resize.
    /// </summary>
    public bool TryGetLaidOutBounds(ElementId key, out RectF bounds) => TryGetLaidOutBoundsOfKey(key.Value, out bounds);

    /// <summary>
    /// How many times an element's bounds or scroll position were read by its id: a page that read them as it
    /// rendered renders again at each size of the window.
    /// </summary>
    internal int SizeReads { get; private set; }

    /// <summary>How many of those asked where the last layout put it, not where it's on screen.</summary>
    internal int LayoutReads { get; private set; }

    private bool TryGetLaidOutBoundsOfKey(long key, out RectF bounds)
    {
        SizeReads++;
        LayoutReads++;
        int node = WithKey(key);
        bounds = node >= 0 ? _nodes[node].Rect : default;
        return node >= 0;
    }

    /// <summary>
    /// Where the line holding a character of a text field's text starts, by the field's key (see
    /// <see cref="Fields.LineTop"/>); null if no field has it.
    /// </summary>
    public float? LineTopOf(ElementId key, int offset)
    {
        SizeReads++;
        LayoutReads++;
        int node = InnerPart(WithKey(key.Value));
        return node >= 0 ? _fields.LineTop(node, offset) : null;
    }

    private bool TryGetBoundsOfKey(long key, out RectF bounds)
    {
        SizeReads++;
        int node = WithKey(key);
        bounds = node >= 0 ? _onScreen.BoundsOf(node) : default;
        return node >= 0;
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

        return node;
    }

    /// <summary>Focuses the first element with this key, as a click or Tab would (scrolling it into view), or what
    /// doesn't take the focus hands it to: the first thing inside it that does (a Field's control). False when there
    /// is none.</summary>
    public bool FocusById(ElementId key, double now) => FocusNodeOfKey(key.Value, now);

    /// <summary>Chooses a row of the list with this key, if it's there and is a control over rows.</summary>
    public void ChooseRow(ElementId listKey, int row)
    {
        int node = InnerPart(WithKey(listKey.Value));
        if (node >= 0)
        {
            RowsAt(node)?.Choose(row);
        }
    }

    /// <summary>
    /// Chooses a row of the list with this key, scrolls it into view and focuses it. False when there is no such list
    /// or row.
    /// </summary>
    public bool FocusRow(ElementId listKey, int row, double now)
    {
        int node = InnerPart(WithKey(listKey.Value));
        if (node < 0 || RowsAt(node) is not { } rows || !RevealRow(listKey, row, now))
        {
            return false;
        }

        if (rows.RowNow != row)
        {
            // The list, or the row, came with the render just laid out, which described it as it was.
            rows.Choose(row);
            _renderRequested = true;
        }

        return FocusNodeOfKey(listKey.Value, now);
    }

    private bool FocusNodeOfKey(long elementKey, double now)
    {
        int node = -1;
        for (int met = WithKey(elementKey); met >= 0 && node < 0; met = WithKey(elementKey, after: met))
        {
            // What doesn't take the focus itself (a form's Field round its text field, a card) hands it to the first
            // thing inside it that does, as a click on a field's label does. One with nothing that does, a bar of a
            // chart that has a row's id, isn't what was meant.
            int part = InnerPart(met);
            node = IsFocusable(part) || IsListContainer(part) ? part : FirstFocusableIn(part);
        }

        if (node >= 0 && IsListContainer(node))
        {
            // A tree or table takes the focus on its current row; while that row is scrolled off and not realised,
            // the list holds the focus for it, as it does when a key moves there. Not scrolled: a ScrollToRow
            // beside this one decides what shows.
            // With no current row it's the first, as Tab into the list lands there.
            int current = RowsAt(node)!.RowNow;
            int row = RowNode(node, Math.Max(0, current));
            node = row >= 0 ? row : node;
        }
        else if (node < 0 || !IsFocusable(node))
        {
            return false;
        }

        Now = now;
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
    /// Scrolls every scroller the element is in, innermost first, so the element shows, in <paramref name="seconds"/>
    /// or at the usual speed; false if there is no such element.
    /// </summary>
    public bool RevealVisual(int visualId, double now, float margin = 8, double seconds = 0)
    {
        int node = _nodes.OfVisual(visualId);
        if (node < 0)
        {
            return false;
        }

        Now = now;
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
            Send(CompositorCommand.Reveal(scroller + 1, withMargin, Now, seconds: seconds));
        }

        return true;
    }

    /// <summary>Scrolls the nearest scroller around the first element with this key so the element shows.</summary>
    public bool RevealById(ElementId key, double now)
    {
        int node = WithKey(key.Value);
        if (node < 0)
        {
            return false;
        }

        Now = now;
        RevealInScroller(node);
        return true;
    }

    // The scroller an app means by a key: the element itself, or a table's rows.
    private int ScrollerOfKey(ElementId key)
    {
        int node = InnerPart(WithKey(key.Value));
        return node >= 0 && (_nodes[node].Virtual || _nodes[node].Layout.Scroll != ScrollMode.None) ? node : -1;
    }

    /// <summary>
    /// How far the scroller keyed <paramref name="key"/> (a <c>Scroll()</c> box, a <c>Virtualize</c> list, a table by
    /// its own key) is scrolled from its start, in logical px, as last presented. False if no scroller has the key.
    /// </summary>
    public bool TryGetScrollOffset(ElementId key, out Vector2 offset)
    {
        offset = default;
        SizeReads++;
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
    public bool TryGetScrollRange(ElementId key, out Vector2 range)
    {
        range = default;
        SizeReads++;
        int node = ScrollerOfKey(key);
        if (node < 0 || !_nodes[node].HasSentExtent)
        {
            return false;
        }

        ref Node scroller = ref _nodes[node];
        Vector2 extent = ScrollbarInput.ExtentOf(ref scroller);
        range = Vector2.Max(Vector2.Zero, extent - new Vector2(scroller.Rect.Width, scroller.Rect.Height));
        return true;
    }

    /// <summary>
    /// Puts the scroller keyed <paramref name="key"/> at <paramref name="x"/>, <paramref name="y"/> from its start at
    /// once, as far as it goes: a place kept in a history, put back. NaN leaves that axis as it is. False if no
    /// scroller has the key.
    /// </summary>
    public bool ScrollById(ElementId key, float x, float y, double now)
    {
        int node = ScrollerOfKey(key);
        if (node < 0)
        {
            return false;
        }

        Now = now;
        ref Node scroller = ref _nodes[node];
        if (!float.IsNaN(y) && scroller.VRows is { Count: > 0 } rows)
        {
            // The row there goes to the top when the list is next laid out, which measures those round it: how far down
            // they are, and how far it goes, were estimates.
            double from = Math.Max(0, y) - scroller.Layout.Padding.Top;
            bool toEnd = y >= RowPlaces.DocumentHeight(ref scroller) - scroller.Rect.Height;
            int row = toEnd ? rows.Count - 1 : rows.RowAt(Math.Max(0, from), scroller.Layout.Gap);
            double within = toEnd ? RowPlaces.BandLength : from - RowPlaces.DocumentTop(ref scroller, row);
            rows.GoTo(row, (float)within);
            y = float.NaN;
            _renderRequested = true;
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
            // Rows not made yet are, once VirtualWindowsStale says so. Over those already there, the render thread
            // moves the list alone, as it does a box that isn't virtual.
            scroller.ScrollY = y;
            _listPlace.Shifted(node);
        }

        return true;
    }

    /// <summary>Scrolls a <c>Virtualize</c> list (the first element with <paramref name="listKey"/>) so row
    /// <paramref name="row"/> shows, whether or not that row is realised yet: at the nearer edge, or the middle with
    /// <paramref name="centred"/>.</summary>
    public bool RevealRow(ElementId listKey, int row, double now, bool centred = false)
    {
        int node = InnerPart(WithKey(listKey.Value));
        if (node >= 0 && _nodes[node] is { Virtual: false, Field: not null, TextLayout: { } layout } && row >= 0)
        {
            RevealLine(node, layout, row, now, centred);
            return true;
        }

        if (node < 0 || !_nodes[node].Virtual || row < 0 || row >= _nodes[node].VCount)
        {
            return false;
        }

        RevealRowOf(node, row, now, centred);
        return true;
    }

    // A text field's row is a line of its text, as an editor's gutter numbers them: its first line laid out shows.
    private void RevealLine(int field, TextLayout layout, int row, double now, bool centred)
    {
        ref Node node = ref _nodes[field];
        if (layout.LineCount == 0)
        {
            return;
        }

        TextLine line = layout.Lines[layout.FirstLineOf(row)];
        float top = node.Layout.Padding.Top + line.Top;
        var rect = new RectF(0, top, node.Rect.Width, line.Height);
        Send(CompositorCommand.Reveal(field + 1, rect, now, centred));
    }

    private void RevealRowOf(int list, int row, double now, bool centred = false)
    {
        ref Node node = ref _nodes[list];
        if (node.VRows is not { } rows)
        {
            Send(CompositorCommand.Reveal(list + 1, RowPlaces.RevealedRect(ref node, row), now, centred));
            return;
        }

        if (node.SentDocExtent > 0)
        {
            // A row out of the part of a long document laid out is put at the top; the next layout moves the part.
            double top = RowPlaces.DocumentTop(ref node, row) - node.VOrigin;
            if (top < 0 || top + node.Rect.Height > node.SentExtent.Y)
            {
                rows.ShowAtTop(row);
                return;
            }
        }

        Now = now;
        _listPlace.Seek(list, row, centred);
    }

    // Keys ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The next element key handler for a key, walking out from the focused element, or with nothing focused from
    /// where the page's own keys are (<see cref="UnfocusedStart"/>): each element's <c>OnKey</c>, then its
    /// <c>OnStep</c>. Start with <paramref name="cursor"/> at -1. Each true return is one handler's turn:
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
        bool unfocused = _focus.Node < 0;
        int edge = unfocused ? _popups.Top : -1; // a popup's keys, not those of the page under it
        int node, phase;
        if (cursor == -1)
        {
            node = unfocused ? UnfocusedStart() : _focus.Node;
            phase = 0;
            KeyUpElement = -1;
        }
        else
        {
            node = cursor >> 1;
            phase = cursor & 1;
        }

        for (; node >= 0 && node < _nodes.HighWater && _nodes[node].Alive; node = ParentWithin(node, edge), phase = 0)
        {
            // A field or a control that isn't focused takes no keys, though it was the last thing pressed.
            if (unfocused && (_nodes[node].Disabled || IsFocusable(node)))
            {
                continue;
            }

            if (_nodes[node].Disabled)
            {
                break;
            }

            if (!_nodes[node].HasInput)
            {
                continue;
            }

            ref readonly InputDesc<TMsg> input = ref _inputs[node];
            // Tab moves the focus, unless a field is offering suggestions: then it picks one. The focused element, a
            // field and its box, can keep Tab or Shift+Tab by binding that chord itself, an editor indenting.
            bool movesFocus = keyCode == Keys.Tab && (modifiers & ~KeyModifiers.Shift) == 0
                && FocusedEditor is not { Suggesting: true }
                && !(OfTheFocus(node) && BoundKey(input.KeyBindings, keyCode, modifiers) is not null);
            if (phase == 0 && !movesFocus && KeyUpElement < 0 && BoundKeyUp(input.KeyBindings, keyCode) is not null)
            {
                KeyUpElement = node + 1;
            }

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
                state.Key = TurnedRound(node, keyCode);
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
                int steps = StepOf(TurnedRound(node, keyCode), StepAxisOf(node), out bool toStart, out bool toEnd);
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

    private int ParentWithin(int node, int edge) => node == edge ? -1 : _nodes[node].Parent;

    // Where the keys go with nothing focused: a page's own bindings, on what holds it, work before anything in it is
    // focused and after a press on its empty space. The last press says which part of the page is being worked in, and
    // one outside the page (on a sidebar) leaves the keys the page's. An open popup has them instead of the page.
    private int UnfocusedStart()
    {
        int within = _popups.Top;
        if (within < 0)
        {
            within = MainContent();
        }

        int pressed = _pointer.LastPress;
        bool worksThere = pressed >= 0 && _nodes[pressed].Alive && _nodes.IsInside(pressed, within);
        return worksThere ? pressed : within;
    }

    // The window's Content, or all of it where it has none.
    private int MainContent()
    {
        for (int node = 0; node < _nodes.HighWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Role == Role.Main)
            {
                return node;
            }
        }

        return 0;
    }

    /// <summary>
    /// The visual id of the innermost element the last <see cref="NextKeyHandler"/> walk came to whose
    /// <c>OnKeyUp</c> binds the key, or -1.
    /// </summary>
    public int KeyUpElement { get; private set; } = -1;

    /// <summary>The command of the element a key went down on, for the key let go.</summary>
    public bool TryKeyUp(in HeldKey released, out TMsg message)
    {
        message = default;
        int node = _nodes.OfVisual(released.Element);
        if (node < 0
            || _nodes[node].Made != released.Identity
            || !_nodes[node].HasInput
            || BoundKeyUp(_inputs[node].KeyBindings, released.Key) is not { } bound)
        {
            return false;
        }

        message = bound;
        return true;
    }

    private TMsg? BoundKeyUp(int binding, int keyCode)
    {
        int key = keyCode == Keys.KeypadEnter ? Keys.Enter : keyCode;
        for (; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            ref KeyBinding<TMsg> bound = ref _renderKeyBindings[binding - 1];
            if (bound.Up && bound.Chord.Key == key)
            {
                return bound.Message;
            }
        }

        return null;
    }

    // The command an element's OnKey(key, ...) binds to this key, the keypad's Enter as Enter.
    private TMsg? BoundKey(int binding, int keyCode, KeyModifiers modifiers)
    {
        int key = keyCode == Keys.KeypadEnter ? Keys.Enter : keyCode;
        for (; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            ref KeyBinding<TMsg> bound = ref _renderKeyBindings[binding - 1];
            if (!bound.Up && bound.Chord.Matches(key, modifiers))
            {
                return bound.Message;
            }
        }

        return null;
    }

    // The focused element, or the box round the focused text of a field.
    private bool OfTheFocus(int node) =>
        node == _focus.Node
        || (_focus.Node >= 0 && node == FrameOf(_focus.Node));

    // A single-line field gives up Escape, Up and Down (and Enter) to its OnKey: one that sees every key, or one that
    // binds this one with any modifiers; a field in a box (a search field) to the box's too.
    private bool TakesKey(int node, int keyCode)
    {
        int box = FrameOf(node);
        return BindsKey(node, keyCode) || (box >= 0 && BindsKey(box, keyCode));
    }

    // Whether a field, or the box it is the text of, binds this key with these modifiers to a command.
    private bool BindsChord(int field, int keyCode, KeyModifiers modifiers)
    {
        int box = FrameOf(field);
        return (_nodes[field].HasInput && BoundKey(_inputs[field].KeyBindings, keyCode, modifiers) is not null)
            || (box >= 0 && _nodes[box].HasInput
                && BoundKey(_inputs[box].KeyBindings, keyCode, modifiers) is not null);
    }

    // Whether something from this element out to the popup it's in, or the window, binds the key to a command.
    private bool BindsAround(int from, int keyCode, KeyModifiers modifiers)
    {
        for (int node = from; node >= 0 && !_nodes[node].Disabled; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasInput && BoundKey(_inputs[node].KeyBindings, keyCode, modifiers) is not null)
            {
                return true;
            }

            if (_nodes[node].Overlay)
            {
                return false;
            }
        }

        return false;
    }

    // Escape with the focus in a control does more than leave it: a page's command, or a dialog or menu to close.
    bool IControlHost.EscapeGoesOn() =>
        _focus.IsLive
        && (_popups.IsInTop(_focus.Node) || BindsAround(_focus.Node, Keys.Escape, KeyModifiers.None));

    private bool BindsKey(int node, int keyCode)
    {
        if (!_nodes[node].HasInput)
        {
            return false;
        }

        ref readonly InputDesc<TMsg> input = ref _inputs[node];
        if (input.Key != null)
        {
            return true;
        }

        for (int binding = input.KeyBindings; binding > 0; binding = _renderKeyBindings[binding - 1].Next)
        {
            if (_renderKeyBindings[binding - 1] is { Up: false } bound && bound.Chord.Key == keyCode)
            {
                return true;
            }
        }

        return false;
    }

    // Left and Right as they mean along a line: where the element is laid out right to left, the left arrow goes
    // forward, to the next tab or the slider's greater value, as the right arrow does left to right.
    private int TurnedRound(int node, int keyCode)
    {
        if (!_nodes[node].RightToLeft)
        {
            return keyCode;
        }

        return keyCode switch
        {
            Keys.Left => Keys.Right,
            Keys.Right => Keys.Left,
            _ => keyCode,
        };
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
        int node = _nodes.OfVisual(visualId);
        if (node < 0 || _nodes[node].Disabled || !_nodes[node].HasInput || _inputs[node].Step is not { } step)
        {
            return false;
        }

        ref readonly InputDesc<TMsg> input = ref _inputs[node];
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
        int node = _nodes.OfVisual(visualId);
        if (node < 0 || _nodes[node].Disabled)
        {
            return false;
        }

        bool expanded;
        if (_nodes[node].HasInput && _inputs[node].Expanded != 0)
        {
            int around = _parts.Around(node);
            if (around >= 0 && ControlAt(around)!.FireExpand(this, around, _parts.Holding(around, node), expand))
            {
                return true;
            }

            expanded = _inputs[node].Expanded == 2;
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
        int node = _nodes.OfVisual(visualId);
        if (node < 0
            || _nodes[node].Disabled
            || !IsListRow(node)
            || !RowsAt(_nodes[node].Parent)!.AddsRows)
        {
            return false;
        }

        if (_nodes[node].Checked != selected)
        {
            deliver = PressRow(node, cell: -1, KeyModifiers.Ctrl, clicks: 1, out message);
        }

        return true;
    }
}
