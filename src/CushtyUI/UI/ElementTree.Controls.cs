using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

// The app's own controls (ControlState). Controls tells them what happens and ControlParts finds their parts; here are
// what a control does to the window (IControlHost), its keys and its popup.
internal sealed partial class ElementTree<TMsg> : IControlHost<TMsg>, IControlElements
{
    private readonly ControlParts _parts;
    private readonly Controls _controls;
    private readonly FocusAreas _focusAreas;
    private bool _renderRequested;

    double IControlHost.Now => Now;

    ControlState? IControlElements.ControlAt(int node) => ControlAt(node);

    int? IControlElements.ClickPartOf(int node) => _nodes[node].HasInput ? _inputs[node].ClickPart : null;

    bool? IControlElements.ExpandedAt(int node) =>
        _nodes[node].HasInput && _inputs[node].Expanded != 0 ? _inputs[node].Expanded == 2 : null;

    private ControlState? ControlAt(int node) =>
        _nodes[node].Alive && _nodes[node].HasInput ? _inputs[node].Control : null;

    // An element's input goes, and the state the tree made for it is free for another.
    private void DropInput(int node)
    {
        if (_inputs[node].ControlKind != null)
        {
            _controls.Keep(kind: null, had: _inputs[node].Control);
        }

        _inputs.Drop(node);
    }

    /// <summary>Tells the controls what the pointer is over, if that has changed since they were last told.</summary>
    public void ControlsHover(double now)
    {
        Now = now;
        _controls.TellHover();
    }

    /// <summary>When the first control's timer is due, or +inf.</summary>
    public double ControlTimerDue => _controls.Due;

    /// <summary>Runs the hook of each control whose timer is due; what one sends is a message the host takes.</summary>
    public void ControlTimer(double now)
    {
        Now = now;
        _controls.TellHover();
        _controls.RunTimers();
    }

    void IControlHost.AfterHook(int node, bool send, bool redraw)
    {
        if (send)
        {
            QueueMessage(_inputs[node].ControlMessage);
        }

        _renderRequested |= redraw;
    }

    void IControlHost.FocusMainPart(int node) => SetFocus(InnerPart(node));

    void IControlHost.FocusPart(int node, int part, bool afterRender)
    {
        if (afterRender)
        {
            _controls.FocusAfterRender(node, part);
        }
        else
        {
            FocusPartIn(node, part);
        }
    }

    void IControlHost<TMsg>.Send(TMsg message) => QueueMessage(message);

    void IControlHost.Click(int node, int part)
    {
        if (_parts.FindFocusable(node, part) is not (>= 0 and int found) || !_nodes[found].HasClick)
        {
            return;
        }

        _controls.Click(found, byKey: true);
        if (!_inputs[found].ClickIsQuiet)
        {
            QueueMessage(_clicks[found]);
        }
    }

    bool IControlHost.Dismiss(int node, int part)
    {
        int owner = _parts.FindFocusable(node, part);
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

    int? IControlHost.PartAfter(int node, int? from, int step) => _parts.After(node, from, step);

    int? IControlHost.ExpandedPart(int node) => _parts.Expanded(node);

    bool? IControlHost.IsExpanded(int node, int part) => _parts.IsExpanded(node, part);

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
        if (_parts.FindFocusable(node, part) is not (>= 0 and int found))
        {
            return;
        }

        if (_controlsRendering)
        {
            _revealNew.Add(found);
        }
        else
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
        int around = _parts.Around(field);
        return around >= 0
            && ControlAt(around) is not RowsState
            && ControlAt(around)!.FireTyping(this, around, text);
    }

    // The text of a field was edited: the control round it hears.
    private void ControlEdited(int field)
    {
        int around = _parts.Around(field);
        if (around >= 0)
        {
            ControlAt(around)!.FireEdited(this, around);
        }
    }

    // The caret of a field, or what it selects, moved: it's shown there, and the control round it hears.
    private void CaretMoved(int field)
    {
        SyncEditor(field);
        int around = _parts.Around(field);
        if (around >= 0 && field == _focus.Node)
        {
            ControlAt(around)!.FireCaretMoved(this, around);
        }

        if (field == _focus.Node)
        {
            PlaceAtCaret();
        }
    }

    /// <summary>
    /// A screen reader set the text of the field <paramref name="visualId"/> (see <see cref="EditorOf"/>): the control
    /// round it hears of it, and the app by the field's <c>OnChange</c>, as of typing. The field needn't have the
    /// focus, so its message is queued here rather than read from the focused one.
    /// </summary>
    public void EditorTextSet(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        if (node < 0 || !_nodes[node].Alive)
        {
            return;
        }

        ControlEdited(node);
        if (_nodes[node].HasChange)
        {
            QueueMessage(_changes[node]);
        }
    }

    // After a render: the part a control asked to focus once it was there.
    private void FocusPendingPart()
    {
        if (_controls.TakeFocusAsked(out int control, out int part))
        {
            FocusPartIn(control, part);
        }
    }

    private void FocusPartIn(int control, int part)
    {
        if (_parts.FindFocusable(control, part) is >= 0 and int node)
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

    RectF IControlHost.BoundsOf(int node, int part)
    {
        SizeReads++;
        return _parts.Find(node, part) is >= 0 and int found ? _onScreen.BoundsOf(found) : default;
    }

    float IControlHost.NaturalWidthOf(int node, int part) =>
        _parts.Find(node, part) is >= 0 and int found ? NaturalWidth(found) : 0;

    // What the control round a part calls it, or null.
    private string? ControlNameOf(int node)
    {
        if (!_nodes[node].HasInput || _inputs[node].ClickPart is not { } part)
        {
            return null;
        }

        int control = _parts.Around(node);
        return control >= 0 ? ControlAt(control)!.ReadName(part) : null;
    }

    // The popup on top, if the control round it opens and closes it, or -1.
    private int OpenControlPopup()
    {
        int top = _popups.Top;
        return top >= 0 && _nodes[top].ControlPopup && _parts.Around(top) >= 0 ? top : -1;
    }

    // The focus goes first, so that a field being edited in it is read. A key that closes it leaves the focus on the
    // control, though the press that opened it focused nothing.
    private void DismissControlPopup(int popup, bool byKey)
    {
        int control = _parts.Around(popup);
        if (_focus.IsIn(popup) || (byKey && _focus.Node < 0))
        {
            SetFocus(byKey ? InnerPart(control) : -1);
        }

        ControlAt(control)?.FireDismiss(this, control);
        _renderRequested = true;
    }

    // A press outside a control's open popup, the control included, closes it and goes no further. One in the text the
    // control is typed in is the text's: a date typed with its calendar open.
    private bool DismissControlOutside(int hitVisualId)
    {
        int popup = OpenControlPopup();
        int hit = _nodes.OfVisual(hitVisualId);
        if (popup < 0 || _nodes.IsInside(hit, popup))
        {
            return false;
        }

        int text = InnerPart(_parts.Around(popup));
        if (_fields.At(text) != null && _nodes.IsInside(hit, text))
        {
            return false;
        }

        DismissControlPopup(popup, byKey: false);
        return true;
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
        for (int node = _parts.Around(from); node >= 0; node = _parts.Around(_nodes[node].Parent))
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
        ControlAt(popup) != null || (_nodes[popup].ControlPopup && _parts.Around(popup) >= 0);

    // A press on a control's part, which the control may take.
    private bool PressControlPart(int node, int clicks, double now)
    {
        Now = now;
        LastCommands = 0;
        if (!_controls.Press(node, clicks))
        {
            return false;
        }

        _pointer.Hold(node, taken: true);
        SyncPaint(node, interaction: true);
        return true;
    }

    private bool SetControlValue(int node, double value)
    {
        int around = _parts.Around(node);
        return around >= 0
            && _nodes[node].HasInput
            && _inputs[node].HasValue
            && ControlAt(around)!.FireSetValue(this, around, value);
    }

    /// <summary>
    /// A key an element was given with <c>FocusKey</c>: the focus goes into that element, on from one area to the next
    /// with the same key, and from the last back where it was. False when no area with the key has anything to focus,
    /// or a popup or dialog is open over them: the focus stays in it.
    /// </summary>
    public bool MoveFocusByKey(int key, KeyModifiers modifiers, double now)
    {
        if (!_focusAreas.TryMove(new KeyChord(key, modifiers), _popups.Top, out int target))
        {
            return false;
        }

        Now = now;
        LastCommands = 0;
        SetFocus(target);
        return true;
    }

    /// <summary>
    /// A press on <paramref name="hitVisualId"/> while a control's popup is open (a select's list): outside the popup,
    /// the control included, it closes it, and the press goes no further.
    /// </summary>
    public bool PressedOutsideControl(int hitVisualId)
    {
        _controls.TellPressOutside(_nodes.OfVisual(hitVisualId));
        return DismissControlOutside(hitVisualId);
    }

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
