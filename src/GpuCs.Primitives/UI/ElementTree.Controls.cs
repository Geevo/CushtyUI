using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// The app's own controls (ControlState): their timers, the pointer or the focus coming into them, the clicks on their
// parts, their keys. And the keys that move the focus into an area and back (FocusKey).
public sealed partial class ElementTree<TMsg> : IControlHost<TMsg>
{
    private readonly List<int> _ownControls = []; // the elements with a ControlState, as of the last render
    private readonly List<int> _focusAreas = [];  // the elements with a FocusKey, as of the last render
    private int _focusCameFrom = -1;              // where the focus was before a FocusKey moved it
    private int _heldPart = -1;                   // the part a control's OnPress took, until it is released
    private int _heldControl = -1;
    private int? _partToFocus;                    // a part a control asked to focus after the next render
    private int _partsControl;

    private int _hoverTold = -1;                  // what the pointer was over when the controls were last told
    private readonly List<ControlState> _spareControls = []; // made for elements that have gone, for the next ones

    double IControlHost.Now => Now;

    // The state an element keeps from render to render without the app: the one it had, or another.
    private ControlState KeptControl(ControlKind kind, ControlState? had)
    {
        if (had != null && kind.Is(had))
        {
            return had;
        }

        for (int i = 0; i < _spareControls.Count; i++)
        {
            ControlState spare = _spareControls[i];
            if (kind.Is(spare))
            {
                _spareControls.RemoveAt(i);
                spare.Reset();
                return spare;
            }
        }

        return kind.Make();
    }

    // An element's input goes, and the state the tree made for it is free for another.
    private void DropInput(int node)
    {
        if (_inputs[node] is { ControlKind: not null, Control: { } kept })
        {
            _spareControls.Add(kept);
        }

        _inputs[node] = default;
    }

    /// <summary>Tells the controls what the pointer is over, if that has changed since they were last told.</summary>
    public void ControlsHover(double now)
    {
        if (_pointer.Hovered == _hoverTold)
        {
            return;
        }

        Now = now;
        _hoverTold = _pointer.Hovered;
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                int over = _pointer.IsIn(node) ? _pointer.Hovered : -1;
                control.FireHover(this, node, over, over >= 0 ? PartOf(node, over) : null);
            }
        }
    }

    /// <summary>When the first control's timer is due, or +inf.</summary>
    public double ControlTimerDue
    {
        get
        {
            double due = double.PositiveInfinity;
            foreach (int node in _ownControls)
            {
                if (ControlAt(node) is { } control)
                {
                    due = Math.Min(due, control.Due);
                }
            }

            return due;
        }
    }

    private ControlState? ControlAt(int node) =>
        _nodes[node].Alive && _nodes[node].HasInput ? _inputs[node].Control : null;

    /// <summary>Runs the hook of each control whose timer is due; what one sends is a message the host takes.</summary>
    public void ControlTimer(double now)
    {
        ControlsHover(now);
        Now = now;
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is not { } control || control.Due > now)
            {
                continue;
            }

            if (node == _heldControl && !StillHeld())
            {
                ReleaseHeldPart();
            }

            if (control.Due <= now)
            {
                LastCommands = 0;
                control.FireTimer(this, node);
            }
        }
    }

    void IControlHost.AfterHook(int node, bool send, bool redraw)
    {
        if (send)
        {
            QueueMessage(_inputs[node].ControlMessage);
        }

        _renderRequested |= redraw;
    }

    // After an update.
    private void ControlsRendered()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireRendered(this, node, InsideControl(node), _focus.IsIn(node), FocusedPartIn(node));
            }
        }
    }

    // After the pointer or the focus moved.
    private void SyncInsideControls()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireInside(this, node, InsideControl(node));
            }
        }
    }

    // As the focus moves.
    private void SyncFocusedControls()
    {
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control)
            {
                control.FireFocus(this, node, _focus.IsIn(node), FocusedPartIn(node));
            }
        }
    }

    private bool InsideControl(int node) => _pointer.IsIn(node) || _focus.IsIn(node);

    void IControlHost.FocusMainPart(int node) => SetFocus(InnerPart(node));

    void IControlHost.FocusPart(int node, int part, bool afterRender)
    {
        if (afterRender)
        {
            _partToFocus = part;
            _partsControl = node;
        }
        else
        {
            FocusPartIn(node, part);
        }
    }

    void IControlHost<TMsg>.Send(TMsg message) => QueueMessage(message);

    void IControlHost.Click(int node, int part)
    {
        if (PartIn(node, part) is not (>= 0 and int found) || !_nodes[found].HasClick)
        {
            return;
        }

        ClickControlPart(found, byKey: true);
        if (!_inputs[found].ClickIsQuiet)
        {
            QueueMessage(_clicks[found]);
        }
    }

    bool IControlHost.Dismiss(int node, int part)
    {
        int owner = PartIn(node, part);
        int end = owner >= 0 ? _nodes.NextOutside(owner) : -1;
        for (int popup = owner; popup >= 0 && popup != end; popup = _nodes.Next(popup))
        {
            if (_nodes[popup].Overlay && _nodes[popup].HasDismiss)
            {
                QueueMessage(_dismiss[popup]);
                return true;
            }
        }

        return false;
    }

    int? IControlHost.PartAfter(int node, int? from, int step)
    {
        int? next = null;
        int end = _nodes.NextOutside(node);
        for (int child = node; child >= 0 && child != end; child = _nodes.Next(child))
        {
            if (PartNumber(node, child) is not { } part || !IsFocusable(child))
            {
                continue;
            }

            bool beyond = from is not { } start || (step > 0 ? part > start : part < start);
            bool nearer = next is not { } best || (step > 0 ? part < best : part > best);
            if (beyond && nearer)
            {
                next = part;
            }
        }

        return next;
    }

    int? IControlHost.ExpandedPart(int node)
    {
        int end = _nodes.NextOutside(node);
        for (int child = node; child >= 0 && child != end; child = _nodes.Next(child))
        {
            if (PartNumber(node, child) is { } part && _inputs[child].Expanded == 2)
            {
                return part;
            }
        }

        return null;
    }

    bool? IControlHost.IsExpanded(int node, int part)
    {
        int found = PartIn(node, part);
        return found >= 0 && _inputs[found].Expanded != 0 ? _inputs[found].Expanded == 2 : null;
    }

    void IControlHost.FocusLetter(int node, char letter) => FocusLetterIn(node, letter);

    // The focus goes to the next element in a control, after the one it's on, whose text starts with the letter.
    private void FocusLetterIn(int control, char letter)
    {
        int end = _nodes.NextOutside(control), first = -1, next = -1;
        bool passed = !_focus.IsIn(control);
        for (int node = _nodes[control].FirstChild; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (node == _focus.Node)
            {
                passed = true;
                continue;
            }

            if (_nodes[node].Overlay)
            {
                node = _nodes.LastInSubtree(node); // not into a popup open in it
                continue;
            }

            if (!IsFocusable(node) || char.ToLowerInvariant(FirstLetter(node)) != letter)
            {
                continue;
            }

            if (first < 0)
            {
                first = node;
            }

            if (passed && next < 0)
            {
                next = node;
            }
        }

        int target = next >= 0 ? next : first;
        if (target >= 0)
        {
            SetFocus(target);
        }
    }

    void IControlHost.RevealPart(int node, int part)
    {
        if (PartIn(node, part) is >= 0 and int found)
        {
            RevealInScroller(found);
        }
    }

    void IControlHost.RevealRow(int node, int row)
    {
        int list = VirtualListIn(node);
        if (list >= 0 && row >= 0 && row < _nodes[list].VCount)
        {
            RevealRowOf(list, row, Now);
        }
    }

    void IControlHost.ScrollToTop(int node)
    {
        int list = VirtualListIn(node);
        if (list >= 0)
        {
            _nodes[list].ScrollY = 0;
            Send(CompositorCommand.ScrollTo(list + 1, float.NaN, 0, ScrollToMode.Snap, Now));
        }
    }

    private int VirtualListIn(int control)
    {
        int end = _nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (_nodes[node].Virtual)
            {
                return node;
            }
        }

        return -1;
    }

    // Text typed or pasted into a field: the control round it may deal with it. A list of rows doesn't: a field in one
    // of them is the row's own.
    private bool ControlTyping(int field, ReadOnlySpan<char> text)
    {
        int around = ControlAround(field);
        return around >= 0
            && ControlAt(around) is not RowsState
            && ControlAt(around)!.FireTyping(this, around, text);
    }

    // The text of a field was edited: the control round it hears.
    private void ControlEdited(int field)
    {
        int around = ControlAround(field);
        if (around >= 0)
        {
            ControlAt(around)!.FireEdited(this, around);
        }
    }

    /// <summary>
    /// A screen reader set the text of the field <paramref name="visualId"/> (see <see cref="EditorOf"/>): the control
    /// round it hears of it, as of typing.
    /// </summary>
    public void EditorTextSet(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        if (node >= 0 && _nodes[node].Alive)
        {
            ControlEdited(node);
        }
    }

    // A press that landed outside the controls the focus is in.
    private void PressOutsideControls(int hitVisualId)
    {
        int hit = _nodes.OfVisual(hitVisualId);
        foreach (int node in _ownControls)
        {
            if (ControlAt(node) is { } control && _focus.IsIn(node) && !_nodes.IsInside(hit, node))
            {
                control.FirePressOutside(this, node);
            }
        }
    }

    // After a render: the part a control asked to focus once it was there.
    private void FocusPendingPart()
    {
        if (_partToFocus is not { } part)
        {
            return;
        }

        _partToFocus = null;
        if (ControlAt(_partsControl) is not null)
        {
            FocusPartIn(_partsControl, part);
        }
    }

    private void FocusPartIn(int control, int part)
    {
        if (PartIn(control, part) is >= 0 and int node)
        {
            LeavePopupsFor(node);
            SetFocus(node);
        }
    }

    // A control moves the focus out of an open popup, to open another: that is where it goes back to when they close.
    private void LeavePopupsFor(int node)
    {
        if (_menus.LeaveFor(node))
        {
            _focus.IsKeptByPress = false;
        }
    }

    // Which part of a control an element is: a control inside it has parts of its own.
    private int? PartNumber(int control, int node) =>
        _nodes[node].HasInput && _inputs[node].ClickPart is { } part && ControlAround(node) == control ? part : null;

    // The part of a control an element in it is, or is in.
    private int? PartOf(int control, int node)
    {
        while (node != control && PartNumber(control, node) is null)
        {
            node = _nodes[node].Parent;
        }

        return PartNumber(control, node);
    }

    // The element of a control made with this ClickPart, if it can have the focus, or -1.
    private int PartIn(int control, int part)
    {
        int end = _nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (PartNumber(control, node) == part && IsFocusable(node))
            {
                return node;
            }
        }

        return -1;
    }

    // The element of a control made with this ClickPart, or -1.
    private int AnyPartIn(int control, int part)
    {
        int end = _nodes.NextOutside(control);
        for (int node = control; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (PartNumber(control, node) == part)
            {
                return node;
            }
        }

        return -1;
    }

    RectF IControlHost.BoundsOf(int node, int part) =>
        AnyPartIn(node, part) is >= 0 and int found ? _onScreen.BoundsOf(found) : default;

    float IControlHost.NaturalWidthOf(int node, int part) =>
        AnyPartIn(node, part) is >= 0 and int found ? NaturalWidth(found) : 0;

    // The part of a control the focus is on or in. The control itself can be one, a field with a popup, only while it
    // has the focus.
    private int? FocusedPartIn(int control)
    {
        if (!_focus.IsIn(control))
        {
            return null;
        }

        int node = _focus.Node;
        while (node != control && PartNumber(control, node) is null)
        {
            node = _nodes[node].Parent;
        }

        bool counts = node != control || node == _focus.Node;
        return counts ? PartNumber(control, node) : null;
    }

    // What the control round a part calls it, or null.
    private string? ControlNameOf(int node)
    {
        if (!_nodes[node].HasInput || _inputs[node].ClickPart is not { } part)
        {
            return null;
        }

        int control = ControlAround(node);
        return control >= 0 ? ControlAt(control)!.ReadName(part) : null;
    }

    // The popup on top, if the control round it opens and closes it, or -1.
    private int OpenControlPopup()
    {
        int top = _popups.Top;
        return top >= 0 && _nodes[top].ControlPopup && ControlAround(top) >= 0 ? top : -1;
    }

    // The focus goes first, so that a field being edited in it is read.
    private void DismissControlPopup(int popup, bool byKey)
    {
        int control = ControlAround(popup);
        if (_focus.IsIn(popup))
        {
            SetFocus(byKey ? InnerPart(control) : -1);
        }

        ControlAt(control)?.FireDismiss(this, control);
        _renderRequested = true;
    }

    // A press outside a control's open popup, the control included, closes it and goes no further.
    private bool DismissControlOutside(int hitVisualId)
    {
        int popup = OpenControlPopup();
        if (popup < 0 || _nodes.IsInside(_nodes.OfVisual(hitVisualId), popup))
        {
            return false;
        }

        DismissControlPopup(popup, byKey: false);
        return true;
    }

    // The nearest control round a node, itself included, or -1.
    private int ControlAround(int node)
    {
        while (node >= 0 && ControlAt(node) is null)
        {
            node = _nodes[node].Parent;
        }

        return node;
    }

    // A key goes to the controls round the focus before what has it, the nearest first, until one uses it. While a
    // control's popup is open they are those round the popup, wherever the focus is, and Escape and Tab are the
    // popup's.
    private bool ControlKey(int key, KeyModifiers modifiers, double now)
    {
        int popup = OpenControlPopup();
        bool focused = _focus.IsLive && !_nodes[_focus.Node].Disabled;
        bool inPopup = popup >= 0 && focused && _nodes.IsInside(_focus.Node, popup);
        int from = popup >= 0 && !inPopup ? popup : _focus.Node;
        if (popup < 0 && !focused)
        {
            return false;
        }

        Now = now;
        for (int node = ControlAround(from); node >= 0; node = ControlAround(_nodes[node].Parent))
        {
            if (ControlAt(node)!.FireKey(this, node, key, modifiers))
            {
                LastCommands = 0;
                return true;
            }
        }

        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        if (popup >= 0 && key == Keys.Escape)
        {
            LastCommands = 0;
            DismissControlPopup(popup, byKey: true);
            return true;
        }

        if (inPopup && key == Keys.Tab && plain)
        {
            LastCommands = 0;
            FocusNextWithin(popup, _nodes.NextOutside(popup), (modifiers & KeyModifiers.Shift) != 0);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A key nothing took, for the controls round the focus, or round the open popup of one, the nearest first
    /// (<see cref="ControlState.OnUnusedKey"/>). Returns true if one used it.
    /// </summary>
    public bool UnusedKey(int key, KeyModifiers modifiers, double now)
    {
        int top = _popups.Top;
        int popup = top >= 0 && IsOfControl(top) ? top : -1;
        bool focused = _focus.IsLive && !_nodes[_focus.Node].Disabled;
        if (popup < 0 && !focused)
        {
            return false;
        }

        Now = now;
        int hadFocus = _focus.Node;
        bool inPopup = popup >= 0 && focused && _nodes.IsInside(_focus.Node, popup);
        int from = popup >= 0 && !inPopup ? popup : _focus.Node;
        for (int node = from; node >= 0; node = _nodes[node].Parent)
        {
            ControlState? control = ControlAt(node);
            if (control is RowsState && (FocusedList() is var list && (list < 0 || ControlOf(list) != node)))
            {
                control = null; // the focus is on something in a row
            }

            if (control != null && control.FireUnusedKey(this, node, key, modifiers))
            {
                LastCommands = 0;
                if (popup >= 0 && _focus.Node != hadFocus)
                {
                    HoldHover(popup);
                    Navigated();
                }

                return true;
            }

            if (_popups.HoldsKeys(node) && !IsOfControl(node))
            {
                return false; // a popup or dialog of the page's has its keys to itself
            }
        }

        return false;
    }

    // A popup that a control opens and closes itself, or that is a control.
    private bool IsOfControl(int popup) =>
        ControlAt(popup) != null || (_nodes[popup].ControlPopup && ControlAround(popup) >= 0);

    // A press on a control's part, which the control may take.
    private bool PressControlPart(int node, int clicks, double now)
    {
        int around = _nodes[node].HasInput ? ControlAround(node) : -1;
        if (around < 0 || _inputs[node].ClickPart is not { } part)
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        if (!ControlAt(around)!.FirePress(this, around, part, clicks))
        {
            return false;
        }

        _heldPart = node;
        _heldControl = around;
        _pointer.Hold(node, taken: true);
        SyncPaint(node, interaction: true);
        return true;
    }

    // The part is still there, pressed and usable, with no dialog opened over it.
    private bool StillHeld()
    {
        int modal = _popups.TopModal;
        return _nodes[_heldPart].Alive
            && _pointer.Pressed == _heldPart
            && !_nodes[_heldPart].Disabled
            && (modal < 0 || _nodes.IsInside(_heldPart, modal));
    }

    private void ReleaseHeldPart()
    {
        int around = _heldControl;
        _heldPart = -1;
        _heldControl = -1;
        if (around >= 0)
        {
            ControlAt(around)?.FireRelease(this, around);
        }
    }

    private bool SetControlValue(int node, double value)
    {
        int around = ControlAround(node);
        return around >= 0
            && _nodes[node].HasInput
            && _inputs[node].HasValue
            && ControlAt(around)!.FireSetValue(this, around, value);
    }

    // A click on a control's part: the control round it hears which, before the click's own message.
    private void ClickControlPart(int node, bool byKey)
    {
        if (!_nodes[node].HasInput || _inputs[node].ClickPart is not { } part)
        {
            return;
        }

        int around = ControlAround(node);
        if (around >= 0)
        {
            ControlAt(around)!.FireClick(this, around, part, byKey);
        }
    }

    /// <summary>
    /// A key an element was given with <c>FocusKey</c>: the focus goes into that element, on from one area to the next
    /// with the same key, and from the last back where it was. False when no area with the key has anything to focus,
    /// or a popup or dialog is open over them: the focus stays in it.
    /// </summary>
    public bool MoveFocusByKey(int key, KeyModifiers modifiers, double now)
    {
        if (_focusAreas.Count == 0)
        {
            return false;
        }

        var chord = new KeyChord(key, modifiers);
        int popup = _popups.Top;
        int current = -1;
        for (int i = 0; i < _focusAreas.Count; i++)
        {
            if (TakesKey(_focusAreas[i], chord, popup) && _focus.IsIn(_focusAreas[i]))
            {
                current = i;
            }
        }

        for (int i = current + 1; i < _focusAreas.Count; i++)
        {
            int target = TakesKey(_focusAreas[i], chord, popup) ? FocusTargetIn(_focusAreas[i]) : -1;
            if (target < 0)
            {
                continue;
            }

            if (current < 0)
            {
                _focusCameFrom = _focus.Node;
            }

            MoveFocusTo(target, now);
            return true;
        }

        if (current < 0)
        {
            return false;
        }

        int back = _focusCameFrom;
        _focusCameFrom = -1;
        MoveFocusTo(back >= 0 && _nodes[back].Alive && IsFocusable(back) ? back : -1, now);
        return true;
    }

    private void MoveFocusTo(int node, double now)
    {
        Now = now;
        LastCommands = 0;
        SetFocus(node);
    }

    private bool TakesKey(int area, KeyChord chord, int popup) =>
        _nodes[area].Alive
            && _nodes[area].HasInput
            && _inputs[area].FocusKey == chord
            && (popup < 0 || _nodes.IsInside(area, popup));

    // The first thing in the area that takes the focus, or the first in the last of its children that has one.
    private int FocusTargetIn(int area)
    {
        int target = -1;
        for (int child = _nodes[area].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            int end = _nodes.NextOutside(child);
            for (int node = child; node >= 0 && node != end; node = _nodes.Next(node))
            {
                if (IsFocusable(node))
                {
                    target = node;
                    break;
                }
            }

            if (target >= 0 && !_inputs[area].FocusesLast)
            {
                break;
            }
        }

        return target;
    }

    /// <summary>
    /// A press on <paramref name="hitVisualId"/> while a control's popup is open (a select's list): outside the popup,
    /// the control included, it closes it, and the press goes no further.
    /// </summary>
    public bool PressedOutsideControl(int hitVisualId)
    {
        PressOutsideControls(hitVisualId);
        return DismissControlOutside(hitVisualId);
    }

    private bool _renderRequested;

    /// <summary>
    /// True once after the tree changed state the description depends on without an app message (a select's
    /// list opened or closed): the host should render again.
    /// </summary>
    public bool TakeRenderRequest()
    {
        bool requested = _renderRequested;
        _renderRequested = false;
        return requested;
    }
}
