namespace CushtyUI;

// The pointer (Pointer): which element takes its hover or its press, and what is repainted, focused and clicked as it
// moves, presses and releases. The wheel, a thumb or an element held by the pointer, and drag and drop are elsewhere.
internal sealed partial class ElementTree<TMsg>
{
    private readonly Pointer _pointer;

    /// <summary>Node index of the element currently hovered (has hover fill or a click handler), or -1.</summary>
    public int HoveredVisualId => _pointer.Hovered < 0 ? -1 : _pointer.Hovered + 1;
    public int PressedVisualId => _pointer.Pressed < 0 ? -1 : _pointer.Pressed + 1;

    // A key moved the focus inside a menu or list: its item under the pointer stops looking hovered.
    private void HoldHover(int container)
    {
        int old = _pointer.Still(container);
        if (old >= 0)
        {
            SyncInteraction(old);
            SyncHoverAround(old);
        }
    }

    /// <summary>
    /// Pointer moved; <paramref name="hitVisualId"/> is the top-most presented visual under it (or -1). With
    /// <paramref name="still"/> the pointer hasn't moved but what is under it may have (content scrolled, the window
    /// described again): a hover a key cleared in a menu or list stays cleared while it is over that one still.
    /// </summary>
    public bool PointerMove(int hitVisualId, double now, bool still = false)
    {
        Now = now;
        LastCommands = 0;
        return HoverOver(_nodes.OfVisual(hitVisualId), still);
    }

    private bool HoverOver(int hit, bool still)
    {
        if (BehindModal(hit))
        {
            hit = -1; // nothing behind a dialog hovers
        }

        _pointer.TooltipOwner = TooltipAbove(hit);
        int target = FindUp(hit, pressable: false);
        bool revealed = Reveal(RevealGroupAt(hit));
        if (!_pointer.MoveTo(hit, target, still, out int old))
        {
            return revealed;
        }

        target = _pointer.Hovered; // none, where a key's clearing of it holds
        if (old >= 0)
        {
            SyncInteraction(old);
        }

        if (target >= 0)
        {
            SyncInteraction(target);
        }

        SyncHoverAround(old);
        SyncHoverAround(target);

        _controls.TellInside();
        return true;
    }

    public bool PointerLeave(double now) => PointerMove(-1, now);

    // A pressed button, tab, option or the like takes the focus as it's pressed; a list's rows (their list holds it),
    // a text field (its own press places the caret), a menu and a toolbar inside an editor's reach keep their own ways.
    private bool FocusesOnPress(int node) =>
        IsFocusable(node)
        && _fields.At(node) == null
        && !IsListRow(node)
        && !IsListContainer(node)
        && _nodes[node].Part == DocumentPart.None
        && !(_nodes[node].HasInput && _inputs[node].NoPressFocus)
        && _groups.Of(node) is var group
        && (group < 0 || _nodes[group].Roving is not (Roving.List or Roving.Grid));

    public bool PointerDown(int hitVisualId, double now)
    {
        Now = now;
        LastCommands = 0;
        int hit = _nodes.OfVisual(hitVisualId);
        int target = FindUp(hit, pressable: true);
        _focus.IsKeptByPress = false;
        if (KeepsFocusAbove(hit) || IsInSuggestions(hit))
        {
            _focus.IsKeptByPress = _focus.Node >= 0; // a toolbar: the editor keeps it
        }
        else if (HandlerAbove(hit, InputKind.Focus) >= 0)
        {
            FocusForPress(hit); // a custom control takes the focus, quietly
        }
        else if (target >= 0 && FocusesOnPress(target))
        {
            // As a browser does: Tab goes on from here, Escape from a dialog it opened comes back.
            QuietFocus(target, reveal: false);
        }
        else if (_focus.Node >= 0)
        {
            SetFocus(-1); // pointer interaction hides the keyboard focus ring
        }

        PointerLed = true;
        _pointer.Press(hit, target);
        if (target >= 0)
        {
            SyncInteraction(target);
        }

        return target >= 0;
    }

    /// <summary>Returns true and the element's message if the release completes a click.</summary>
    public bool PointerUp(int hitVisualId, double now, out TMsg message)
    {
        Now = now;
        LastCommands = 0;
        message = default;
        bool taken = _pointer.IsPressTaken;
        int pressed = _pointer.Release();
        if (pressed < 0)
        {
            return false;
        }

        SyncInteraction(pressed);
        if (taken)
        {
            return false; // the control acted on the press
        }

        int over = _nodes.OfVisual(hitVisualId);
        for (int node = over; node >= 0; node = _nodes[node].Parent)
        {
            if (node != pressed)
            {
                continue;
            }

            if (!_nodes[pressed].HasClick)
            {
                return false;
            }

            _controls.Click(pressed, byKey: false);
            message = Click(pressed);
            return ClickSends;
        }

        return false;
    }

    // What shows a hover ---------------------------------------------------------------------------

    // The pointer is on something inside this element that takes input of its own (a row's cell that drags): the
    // element shows its hover too, as CSS's :hover holds for every element the pointer is inside. Not while dragging,
    // where the hovered element is the drop target.
    private bool HoversInside(int node) => _drag.Target < 0 && _pointer.IsIn(node);

    // The hover moved to or from this element: those around it showing a hover of their own follow (HoversInside).
    private void SyncHoverAround(int node)
    {
        if (node < 0)
        {
            return;
        }

        for (int ancestor = _nodes[node].Parent; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Paint.HasHoverPaint)
            {
                SyncInteraction(ancestor);
            }
        }
    }

    // An element's hover or press changed: repaint it and the SharesHover elements that follow it.
    private void SyncInteraction(int node)
    {
        SyncPaint(node, interaction: true);
        if (_nodes[node].HasSharers)
        {
            SyncSharers(node);
        }
    }

    private void SyncSharers(int owner)
    {
        for (int child = _nodes[owner].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            ref Node sharer = ref _nodes[child];
            if (sharer.Paint.SharesHover && sharer.HasSentPaint)
            {
                SyncPaint(child, interaction: true);
            }

            if (!sharer.HasClick && !sharer.Paint.HasHoverPaint || sharer.Paint.SharesHover)
            {
                SyncSharers(child); // below another owner: its own
            }
        }
    }

    // ShowOnHover --------------------------------------------------------------------------------

    // The nearest element at or above node that shows ShowOnHover elements, or -1.
    private int RevealGroupAt(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].HasReveals && !_nodes[node].Disabled && TakesHover(node))
            {
                return node;
            }
        }

        return -1;
    }

    // Shows the ShowOnHover elements of the group and those round it, and hides the last ones'; true if it changed.
    private bool Reveal(int group)
    {
        if (!_pointer.Reveal(group, out int old))
        {
            return false;
        }

        SyncRevealsRound(old, group);
        SyncRevealsRound(group, old);
        return true;
    }

    // Repaints the ShowOnHover elements of the group node is in and of the groups round that, up to one that holds
    // other too: what is shown there hasn't changed.
    private void SyncRevealsRound(int node, int other = -1)
    {
        if (node < 0 || !_nodes[node].Alive)
        {
            return;
        }

        for (int group = RevealGroupAt(node);
            group >= 0 && (other < 0 || !_nodes.IsInside(other, group));
            group = RevealGroupAt(_nodes[group].Parent))
        {
            SyncReveals(group);
        }
    }

    // Repaints the ShowOnHover elements below a group, down to the next group.
    private void SyncReveals(int group)
    {
        for (int child = _nodes[group].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if ((_nodes[child].Paint.ShowOnHover || _nodes[child].Paint.HideOnHover) && _nodes[child].HasSentPaint)
            {
                SyncPaint(child, interaction: true);
            }

            if (_nodes[child].HasReveals && !TakesHover(child))
            {
                SyncReveals(child);
            }
        }
    }

    // A ShowOnHover element shows while the pointer is over its group, or a group in that (a row's button with a mark
    // of its own), or the group holds the focus, unless a press gave the focus: a clicked action keeps it, quietly,
    // and hides with its row once the pointer leaves.
    private bool Revealed(int node)
    {
        int group = FindUp(_nodes[node].Parent, pressable: false);
        return group >= 0
            && ((_pointer.RevealGroup >= 0 && _nodes.IsInside(_pointer.RevealGroup, group))
                || (!_focus.IsByPress && _focus.IsIn(group)));
    }

    // Nearest ancestor-or-self that reacts to hover (pressable: false) or to a press (true). No
    // delegate: even a cached static lambda allocates its delegate on first use.
    private int FindUp(int node, bool pressable)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            ref Node current = ref _nodes[node];
            if (current.Disabled)
            {
                return -1;
            }

            if (current.Paint.SharesHover)
            {
                continue; // it follows the one above
            }

            bool takes = pressable
                ? current.HasClick || current.Paint.HasPressedPaint || current.Draggable
                : TakesHover(node);
            if (takes)
            {
                return node;
            }
        }

        return -1;
    }

    // Whether the pointer hovers this element, and not the one above it, when neither is disabled. An edge to drag or
    // double-click is hovered as a button is: its ShowOnHover line comes up.
    private bool TakesHover(int node)
    {
        ref Node current = ref _nodes[node];
        return !current.Paint.SharesHover
            && (current.HasClick
                || current.Paint.HasHoverPaint
                || (current.HasInput && (_inputs[node].Drag != null || _inputs[node].HasDoubleClick)));
    }
}
