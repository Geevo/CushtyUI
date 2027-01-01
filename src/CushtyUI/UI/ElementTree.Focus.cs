using CushtyUI.Compositing;
using CushtyUI.Platform;

namespace CushtyUI;

// Moving the focus (KeyboardFocus): what is repainted, shown, scrolled to and told as it leaves one element for
// another. The order Tab goes in, the arrows' moves in a group and what a menu gives back are with the keys.
internal sealed partial class ElementTree<TMsg>
{
    private readonly KeyboardFocus _focus;

    /// <summary>
    /// Whether the last input was the pointer's, not a key's: focus that moves after a click, a <c>Focus</c> the app
    /// asks for, a dialog focusing its first control as it opens or giving the focus back as it closes, shows no ring,
    /// as a click's own focus does, until a key is used. The host sets it on each press and clears it on each key. It
    /// starts set: a dialog that opens by itself as the app starts shows no ring until the first key.
    /// </summary>
    public bool PointerLed
    {
        get => _focus.PointerLed;
        set => _focus.PointerLed = value;
    }

    private bool HearsFocus(int node) => _nodes[node].HasInput && _inputs[node].HasFocusChange;

    // It's scrolled into view, but for a press's: what was pressed is under the pointer, and scrolling would move it
    // from there before the button is let go.
    private void SetFocus(int node, bool reveal = true)
    {
        int old = _focus.Node;
        if (!_focus.MoveTo(node))
        {
            return;
        }

        // Focus going into or out of a row shows or hides the row's ShowOnHover elements.
        bool stayed = old >= 0 && _nodes[old].Alive;
        SyncRevealsRound(old, node);
        SyncRevealsRound(node, stayed ? old : -1);

        _semanticChanges++;
        _controls.TellInside();
        // Focus going into a menu or a context menu leaves a text's selection showing: only the caret
        // goes. The selection goes once the focus lands anywhere else.
        bool toMenu = node >= 0 && InPopup(node);
        int unparked = _focus.Unpark(node, toMenu);
        if (unparked >= 0 && _nodes[unparked].Alive)
        {
            DropParkedSelection(unparked);
        }

        _controls.TellFocus();
        if (old >= 0 && _nodes[old].Alive)
        {
            SyncRing(old);
            LeaveText(old, toMenu);
        }

        if (node >= 0)
        {
            FieldFocusChanged(node);
            SyncRing(node);
            EnterText(node);
            if (reveal)
            {
                RevealInScroller(node);
            }
        }
    }

    // Focuses as a press does: no ring, and its row's ShowOnHover elements aren't held open.
    private void QuietFocus(int node, bool reveal = true)
    {
        SetFocus(node, reveal);
        if (_focus.Node != node)
        {
            return;
        }

        HideRing(byPress: true);
        SyncRevealsRound(node);
    }

    // A press focuses the nearest element that takes the focus, without the keyboard's ring.
    private void FocusForPress(int node)
    {
        int focusable = HandlerAbove(node, InputKind.Focus);
        SetFocus(focusable, reveal: false);
        if (focusable >= 0 && _focus.Node == focusable)
        {
            HideRing();
        }
    }

    /// <summary>Leaves nothing with the focus, as a press on an empty part does. Always done.</summary>
    public bool ClearFocus()
    {
        SetFocus(-1);
        return true;
    }

    // A press on a part that drags focuses it, or the nearest thing round it that can be focused (a card, for its
    // edge): never through a popup's edge to the button that opened it. A list the focus is in keeps it.
    private void FocusForDrag(int node)
    {
        if (KeepsFocusAbove(node))
        {
            return;
        }

        if (HandlerAbove(node, InputKind.Focus) >= 0)
        {
            FocusForPress(node);
            return;
        }

        int focused = _focus.Node;
        for (int round = node; round >= 0 && !_nodes[round].Disabled; round = _nodes[round].Parent)
        {
            if (round == focused || (focused >= 0 && IsListContainer(round) && _nodes.IsInside(focused, round)))
            {
                HideRing();
                return;
            }

            if (FocusesOnPress(round))
            {
                QuietFocus(round, reveal: false);
                return;
            }

            if (_nodes[round].Overlay)
            {
                break;
            }
        }

        SetFocus(-1);
    }

    private void HideRing(bool byPress = false)
    {
        _focus.Quieten(byPress);
        SyncPaint(RingOwner(_focus.Node), interaction: true);
    }

    /// <summary>
    /// A key moved the focus, or would have: the ring a press hid comes back, and what is focused next rings too, until
    /// the next press. The host calls it for <c>Keys.IsNavigation</c>; Tab, F6 and a menu's or dialog's arrows call it
    /// where they move the focus.
    /// </summary>
    public void Navigated()
    {
        PointerLed = false;
        ShowRing();
    }

    private void ShowRing()
    {
        if (!_focus.IsQuiet || _focus.Node < 0)
        {
            return;
        }

        bool wasByPress = _focus.IsByPress;
        _focus.Ring();
        SyncPaint(RingOwner(_focus.Node), interaction: true);
        if (wasByPress)
        {
            SyncRevealsRound(_focus.Node);
        }
    }

    // An element got or lost the focus: it's painted again, and so is what shows the ring for it.
    private void SyncRing(int node)
    {
        SyncPaint(node, interaction: true);
        int owner = RingOwner(node);
        if (owner != node)
        {
            SyncPaint(owner, interaction: true);
        }
    }

    // The focus left a field or a document: its caret goes, and its selection too unless it went to a menu.
    private void LeaveText(int text, bool toMenu)
    {
        bool isDocument = _nodes[text].Part == DocumentPart.Document;
        bool park = toMenu
            && (_fields.At(text) is { HasSelection: true } || (isDocument && _documents.At(text)!.HasSelection));
        if (park)
        {
            _focus.Park(text);
        }

        switch (park, isDocument)
        {
            case (true, true):
                _documents.Parked(text);
                break;
            case (true, false):
                _fields.Parked(text);
                break;
            case (false, true):
                _documents.Blurred(text);
                break;
            default:
                DropTabSelection(text);
                _fields.Blurred(text);
                break;
        }

        // Its selection stays, paler, while the focus is elsewhere.
        FieldFocusChanged(text);
    }

    // A field or a document that got the focus shows its caret.
    private void EnterText(int text)
    {
        if (_fields.At(text) != null)
        {
            SyncEditor(text);
        }
        else if (_nodes[text].Part == DocumentPart.Document)
        {
            _documents.Sync(text, focused: true);
        }
    }

    // The focus left the menu for somewhere other than the text it came from: its selection goes.
    private void DropParkedSelection(int text)
    {
        if (_nodes[text].Part == DocumentPart.Document)
        {
            _documents.Blurred(text);
        }
        else
        {
            DropTabSelection(text);
            Send(CompositorCommand.ClearDecorations(text + 1, Now));
            FieldFocusChanged(text);
        }
    }

    // After an update the focused element went in (a row removed, a layout dropping it at a narrow width, a step of a
    // form): the focus goes to what takes it after where that was, else before it, in the nearest of what held it
    // that's still there; else to the first thing that takes it there.
    private void FindFocusAHome()
    {
        foreach (LostPlace place in _focus.TakeLost(out bool quiet))
        {
            int around = _nodes.WithPath(place.Around);
            if (around < 0)
            {
                continue;
            }

            int home = FocusableFrom(around, place.After, forward: true);
            if (home < 0)
            {
                home = FocusableFrom(around, place.Before, forward: false);
            }

            if (home < 0)
            {
                home = FirstFocusableIn(around);
            }

            if (home < 0)
            {
                continue;
            }

            SetFocus(home);
            if (quiet)
            {
                HideRing();
            }

            return;
        }
    }

    // In <paramref name="around"/>, the first thing that takes the focus from the element with path
    // <paramref name="path"/> on, or with <paramref name="forward"/> false the last up to the end of it; a group's
    // entry for one in another group. -1 for none, or where that element has gone too.
    private int FocusableFrom(int around, long path, bool forward)
    {
        int from = path == LostPlace.None ? -1 : _nodes.WithPath(path);
        if (from < 0 || _nodes[from].Parent != around)
        {
            return -1;
        }

        int found = -1;
        int start = forward ? from : _nodes[around].FirstChild;
        int end = forward ? _nodes.NextOutside(around) : _nodes.NextOutside(from);
        for (int node = start; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (!TakesLostFocus(node) || OverlayAbove(node) != OverlayAbove(around))
            {
                continue;
            }

            found = node;
            if (forward)
            {
                break;
            }
        }

        if (found < 0)
        {
            return -1;
        }

        int group = _groups.Of(found);
        if (group == around)
        {
            return _groups.ItemOf(group, found); // the tab before, not the button in it that closes it
        }

        return group >= 0 && _nodes.IsInside(group, around) ? _groups.EntryOf(group) : found;
    }

    // What neither Tab nor a press focuses isn't given the focus either: a title bar's Close, which Enter would press.
    private bool TakesLostFocus(int node) =>
        IsFocusable(node) && !(TabIndexOf(node) < 0 && KeepsFocusAbove(node));

    // The first thing inside an element that takes the focus, or a group's entry for one in a group; not into a popup
    // that's open. -1 for none.
    private int FirstFocusableIn(int around)
    {
        int end = _nodes.NextOutside(around);
        for (int node = _nodes[around].FirstChild; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (!TakesLostFocus(node) || OverlayAbove(node) != OverlayAbove(around))
            {
                continue;
            }

            int group = _groups.Of(node);
            int entry = group >= 0 && _nodes.IsInside(group, around) ? _groups.EntryOf(group) : -1;
            return entry >= 0 ? entry : node;
        }

        return -1;
    }

    /// <summary>Visual id of the keyboard-focused element, or -1.</summary>
    public int FocusedVisualId => _focus.Node < 0 ? -1 : _focus.Node + 1;

    /// <summary>
    /// The focused element shows the focus ring: it was reached with a key, not given the focus by a press, as a
    /// browser's <c>:focus-visible</c>.
    /// </summary>
    public bool FocusRingShown => _focus.Node >= 0 && !_focus.IsQuiet && !_nodes[_focus.Node].NoFocusRing;

    // Brings node into view inside the nearest scroll container.
    private void RevealInScroller(int node, bool centred = false)
    {
        const float Margin = 8;
        RectF rect = _nodes[node].Rect;
        var area = new RectF(
            rect.X - Margin,
            rect.Y - Margin,
            rect.Width + (2 * Margin),
            rect.Height + (2 * Margin));
        _scrollers.Show(_nodes[node].Parent, area, centred);
    }

    /// <summary>
    /// Presses the focused element with <paramref name="key"/>: Space presses anything clickable, Enter anything but a
    /// checkbox or a radio button, which leave Enter to the dialog's <c>Default()</c> button as a browser's form does,
    /// unless they are in a menu, which has no such button, or the arrows move the focus: a remote's centre button is
    /// its only press.
    /// </summary>
    public bool TryActivateFocused(out TMsg message, int key = Keys.Space)
    {
        bool enter = key is Keys.Enter or Keys.KeypadEnter;
        if (_focus.IsLive
            && _nodes[_focus.Node].HasClick
            && !_nodes[_focus.Node].Disabled
            && !(enter
                && !ArrowsMoveFocus
                && _nodes[_focus.Node].Role is Role.Checkbox or Role.RadioButton
                && !IsInMenu(_focus.Node)))
        {
            _controls.Click(_focus.Node, byKey: true);
            message = Click(_focus.Node);
            return true;
        }

        message = default;
        return false;
    }

    // Whether the nearest popup it is in is a menu.
    private bool IsInMenu(int index)
    {
        int popup = _nodes[index].Parent;
        while (popup >= 0 && !_nodes[popup].Overlay)
        {
            popup = _nodes[popup].Parent;
        }

        return popup >= 0 && _nodes[popup].Role == Role.Menu;
    }
}
