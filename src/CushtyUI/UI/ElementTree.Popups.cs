using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI;

// Popups: the tree's half of which are open (Popups), where each goes (PopupBounds) and what has the focus back when
// one closes (OpenMenus). Here is what a press, Escape and Enter do to them, the focus's moves in one, and tooltips.
internal sealed partial class ElementTree<TMsg> : IFocusedCaret
{
    private readonly Popups _popups;
    private readonly PopupBounds _popupBounds;

    int IFocusedCaret.FocusedText => _focus.Node;

    bool IFocusedCaret.TryGetCaretLine(int back, out RectF line, out Vector2 ahead)
    {
        line = default;
        ahead = default;
        int text = _focus.Node;
        if (text < 0 || !_nodes[text].Alive)
        {
            return false;
        }

        bool found = _nodes[text].Part == DocumentPart.Document
            ? _documents.CaretLine(text, back, out line)
            : _fields.CaretLine(text, back, out line);
        if (!found)
        {
            return false;
        }

        // Laid out in the text's own scroll: what that was last presented at is taken off.
        ref Node node = ref _nodes[text];
        Vector2 shift = _onScreen.ShiftIn(node.SentClip);
        Vector2 scrolled = node.Layout.Scroll != ScrollMode.None ? _onScreen.ScrollOf(text) : default;
        Vector2 place = new Vector2(line.X, line.Y) + shift - scrolled;
        // Typed past what the text shows, it scrolls to its caret only once this is presented: the caret comes to the
        // edge it was past.
        float top = node.SentRect.Y + shift.Y;
        float left = node.SentRect.X + shift.X;
        float lowest = MathF.Max(top, top + node.SentRect.Height - line.Height);
        var shown = new Vector2(
            Math.Clamp(place.X, left, left + node.SentRect.Width),
            Math.Clamp(place.Y, top, lowest));
        ahead = shown - place;
        line = new RectF(shown.X, shown.Y, 0, line.Height);
        return true;
    }

    // The caret moved with nothing rendered: what is open at it goes with it.
    private void PlaceAtCaret()
    {
        if (_popups.AnyAtCaret)
        {
            _animateLayout = false;
            LayOut(typed: false);
        }
    }

    private readonly OpenMenus _menus;

    /// <summary>Gap between a popup and its anchor, and the least distance it keeps from the window edge.</summary>
    public const float PopupGap = PopupBounds.Gap;

    /// <summary>The least distance a dialog keeps from the window's edge.</summary>
    public const float DialogMargin = PopupBounds.DialogMargin;

    /// <summary>Visual id of the top-most open popup that has <c>OnDismiss</c>, or a dialog; -1 if none.</summary>
    public int TopPopupVisualId => _popups.Top is >= 0 and int popup ? popup + 1 : -1;

    /// <summary>
    /// True while a dialog is open and <paramref name="hitVisualId"/> is outside it: the input goes nowhere.
    /// </summary>
    public bool ModalBlocks(int hitVisualId) => BehindModal(_nodes.OfVisual(hitVisualId));

    /// <summary>
    /// True while a dialog is open and <paramref name="hitVisualId"/> is outside it, the window's own parts too: what
    /// the app does there (its menu on its title bar) waits for the dialog.
    /// </summary>
    public bool UnderModal(int hitVisualId) => _popups.IsUnderModal(_nodes.OfVisual(hitVisualId));

    // Whether a dialog is open and this element is outside it, so input to it goes nowhere. What the app marked as
    // the window's own, a press that moves it or a caption button, still works, as a system frame does over a dialog,
    // and so does the icon in the tray, which isn't in the window.
    private bool BehindModal(int node) =>
        _popups.IsUnderModal(node) && !IsInTray(node) && !IsWindowControl(node);

    private bool IsInTray(int node) => node >= 0 && _nodes[node].Tray;

    // Whether the element is a caption button (or a part of one), or a press on it moves the window (WindowDrag()).
    private bool IsWindowControl(int node)
    {
        for (int index = node; index >= 0; index = _nodes[index].Parent)
        {
            if (_nodes[index].WindowPart > WindowPart.TitleBar)
            {
                return true;
            }

            if (_nodes[index].WindowPart == WindowPart.TitleBar)
            {
                break;
            }
        }

        return WindowPartOf(node) == WindowPart.TitleBar;
    }

    /// <summary>Whether <paramref name="hitVisualId"/> is an open dialog's scrim.</summary>
    public bool IsScrim(int hitVisualId)
    {
        int node = _nodes.OfVisual(hitVisualId);
        return node >= 0 && _nodes[node].Scrim;
    }

    /// <summary>
    /// The visual ids of the open dialogs' scrims, into <paramref name="into"/> as far as it holds them: a hit test
    /// skipping them finds what's under a dialog. Returns how many it wrote.
    /// </summary>
    public int ScrimVisuals(Span<int> into)
    {
        int count = 0;
        foreach (int popup in _popups.Open)
        {
            if (count < into.Length && _nodes[popup].Alive && _nodes[popup].Scrim)
            {
                into[count++] = popup + 1;
            }
        }

        return count;
    }

    /// <summary>
    /// Whether a press at <paramref name="hitVisualId"/> is on something the app marked as the window's own: a caption
    /// button, or a place that moves the window. A press on a dialog's scrim over one goes to it.
    /// </summary>
    public bool IsWindowControlAt(int hitVisualId) => IsWindowControl(_nodes.OfVisual(hitVisualId));

    /// <summary>
    /// A press on <paramref name="hitVisualId"/>: if it is outside the top-most dismissible popup,
    /// returns that popup's dismiss message. The press should then go no further.
    /// </summary>
    public bool TryDismissOutside(int hitVisualId, out TMsg message) =>
        TryDismissOutside(hitVisualId, out message, out _);

    /// <summary>
    /// As <see cref="TryDismissOutside(int, out TMsg)"/>, closing every open menu the press is outside of at once: the
    /// message is the outermost one's. <paramref name="goesOn"/> is true when the press then goes on to what it hit:
    /// in a menu that stays open (a submenu's parent), or outside a popup placed at a point (a context menu), so a
    /// right click on another row opens that row's menu and a left click selects it, as a file manager's do. A press
    /// outside a popup beside its opener (a menu button's, a menu bar's) only closes it, or the opener would open it
    /// again. A dialog is closed from outside only with <c>DismissOnScrim</c>. With
    /// <paramref name="rightClickGoesOn"/>, a right click outside any menu goes on too, as on Windows: a right click
    /// doesn't open a menu's opener. A <paramref name="wheel"/> outside closes a menu but never a dialog.
    /// </summary>
    public bool TryDismissOutside(
        int hitVisualId, out TMsg message, out bool goesOn, bool rightClickGoesOn = false, bool wheel = false)
    {
        int closed = _popups.ClosedFrom(_nodes.OfVisual(hitVisualId), rightClickGoesOn, wheel, out goesOn);
        message = closed >= 0 ? _dismiss[closed] : default;
        return closed >= 0;
    }

    /// <summary>
    /// Escape: the top-most dismissible popup's dismiss message (none for a dialog without <c>OnDismiss</c>).
    /// </summary>
    public bool TryDismissTop(out TMsg message)
    {
        int overlay = _popups.Top;
        bool has = overlay >= 0 && _nodes[overlay].HasDismiss;
        message = has ? _dismiss[overlay] : default;
        return has;
    }

    /// <summary>
    /// Enter, when the focus isn't on something that takes it: the click message of the open dialog's
    /// <c>Default()</c> button, or with no dialog or popup open, the window's (a window used as a dialog). False
    /// with an open popup, no default, or a disabled one.
    /// </summary>
    public bool TryDefault(out TMsg message)
    {
        message = default;
        int top = _popups.Top;
        if (top >= 0 && !_nodes[top].Modal)
        {
            return false;
        }

        if (_focus.Node >= 0 && _fields.At(_focus.Node) is { Multiline: true, EnterSends: false })
        {
            return false; // a new line, not the default
        }

        int defaultControl = DefaultIn(top >= 0 ? top : 0);
        if (defaultControl < 0)
        {
            return false;
        }

        message = _clicks[defaultControl];
        return true;
    }

    // A dialog that asks for a line of text opens on its first single-line field; Enter there still presses the
    // default.
    private int FieldIn(int dialog)
    {
        int end = _nodes.NextOutside(dialog);
        for (int node = _nodes[dialog].FirstChild; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (_fields.At(node) is { Multiline: false } && IsFocusable(node))
            {
                return node;
            }
        }

        return -1;
    }

    private int DefaultIn(int dialog)
    {
        int end = _nodes.NextOutside(dialog);
        for (int node = _nodes[dialog].FirstChild; node >= 0 && node != end; node = _nodes.Next(node))
        {
            if (_nodes[node].IsDefault && _nodes[node].HasClick && !_nodes[node].Disabled)
            {
                return node;
            }
        }

        return -1;
    }

    // Menu keyboard navigation --------------------------------------------------------------------
    // A dismissible popup is modal for the keyboard: Tab and the arrow keys move focus only among its
    // focusable elements. Opening one with the keyboard (focus was on the opener, since any pointer
    // press clears focus) focuses its first item; closing it puts focus back where it was.

    private void TrackMenus()
    {
        // Closed ones (removed, or no longer dismissible popups) give the focus back.
        bool closed = _menus.TakeClosed(out FocusReturn back, out FocusPlace? place);
        int askedOn = _menus.TakeAskedOn();
        int top = _popups.Top;
        if (back.OnlyFromDialog && (top < 0 || askedOn >= 0))
        {
            // A right-click menu closed with no dialog opened from it, or for another row's.
            closed = false;
        }

        bool focusLost = _focus.Node < 0 || (top >= 0 && !_focus.IsIn(top));
        FocusReturn? inherited = null; // where it goes back to from the popup that opens now, if not where it is
        bool canGoBack = back.Node >= 0 && _nodes[back.Node].Alive && !_nodes[back.Node].Disabled;
        if (closed && focusLost && !canGoBack && place is { IsEmpty: false })
        {
            // What opened it went or was turned off, as the row a dialog asked to delete: FindFocusAHome looks for what
            // was next to it.
            _focus.LoseAt(place, back.Quiet && PointerLed);
        }

        if (closed && focusLost && canGoBack)
        {
            if (top >= 0 && !_nodes.IsInside(back.Node, top))
            {
                // A menu's item opened a dialog: closing that goes back to what opened the menu.
                inherited = back with { OnlyFromDialog = back.OnlyFromDialog && !_nodes[top].Modal };
            }
            else if (back.Quiet && PointerLed)
            {
                // A button pressed to open the menu, and the menu closed with the pointer (a pick, a press outside):
                // the focus goes back without the ring, as a browser's :focus-visible. A key closing it shows it.
                QuietFocus(back.Node);
            }
            else
            {
                SetFocus(back.Node);
            }

            if (_focus.Node == back.Node && IsListContainer(back.Node))
            {
                RestoreListFocus(); // its row went: the row the list is at now has it
            }
        }

        if (top >= 0 && _menus.Last != top)
        {
            FocusReturn now = _focus.Node < 0 && askedOn >= 0
                ? new FocusReturn(askedOn, Quiet: true, OnlyFromDialog: true)
                : new FocusReturn(_focus.Node, _focus.IsQuiet);
            _menus.Open(top, inherited ?? now);
            FocusInto(top);
        }
        else if (top >= 0 && askedOn >= 0)
        {
            _menus.MoveLastTo(askedOn); // a right press on another row, whose menu is the same one moved
        }
    }

    // Whether an open popup of the app's own is what the focused field suggests: the keys stay the field's.
    private bool Suggests(int popup) =>
        !_nodes[popup].Modal && !_nodes[popup].ControlPopup && FocusedEditor is { Suggesting: true };

    // A press in the suggestions of the focused field: typing goes on in it.
    private bool IsInSuggestions(int hit) =>
        _popups.Top is >= 0 and int top && Suggests(top) && _nodes.IsInside(hit, top);

    // A popup that takes the keys has opened: what in it has the focus first.
    private void FocusInto(int top)
    {
        if (Suggests(top))
        {
            return; // the suggestions for what is being typed: typing goes on
        }

        if (_nodes[top].ControlPopup && _parts.Around(top) is >= 0 and int control)
        {
            ControlAt(control)!.FireOpened(this, control);
        }
        else if (_nodes[top].Modal)
        {
            // With a remote, a dialog's long text or code first, so the arrows scroll it straight away.
            int field = BareScrollerIn(top);
            if (field < 0)
            {
                field = FieldIn(top);
            }

            if (field < 0)
            {
                field = DefaultIn(top);
            }

            if (field >= 0)
            {
                SetFocus(field);
            }
            else if (!MenuEdge(top, last: false))
            {
                // Nothing in it to focus: the focus leaves the page under it, which takes no keys while it's open,
                // and comes back when it closes.
                SetFocus(-1);
            }
        }
        else if (_focus.IsKeptByPress)
        {
            // Opened by a press in a toolbar: its first item takes the keys, without the ring; closing it gives the
            // focus back to the editor.
            _focus.IsKeptByPress = false;
            if (MenuEdge(top, last: false) && _focus.Node >= 0)
            {
                HideRing();
            }
        }
        else if (_focus.Node >= 0 && !_focus.IsByPress)
        {
            MenuEdge(top, last: false); // a press's quiet focus isn't a keyboard open
        }
    }

    private bool MenuEdge(int menu, bool last)
    {
        int target = _groups.Around(menu, -1).At(new GroupStep(Forward: last, ToEnd: true));
        if (target < 0)
        {
            return false;
        }

        SetFocus(target);
        return true;
    }

    /// <summary>
    /// Keys while a dismissible popup is open: Up/Down move focus to the previous/next item (wrapping),
    /// Home/End to the first/last, Tab/Shift+Tab cycle without leaving the popup. Returns false for
    /// other keys and when no such popup is open.
    /// </summary>
    public bool MenuKey(int key, bool shift, double now)
    {
        int menu = _popups.Top;
        if (menu < 0 || _nodes[menu].ControlPopup)
        {
            return false; // its control's keys
        }

        if (ArrowsMoveFocus && _nodes[menu].Modal && key is Keys.Up or Keys.Down)
        {
            return false; // a dialog's arrows move by where things are, and don't wrap round
        }

        int focused = _focus.Node;
        bool handled = MenuKeyIn(menu, key, shift, now);
        if (_focus.Node != focused)
        {
            HoldHover(menu);
        }

        if (handled)
        {
            Navigated(); // the arrows and Tab in a menu or a dialog, where the focus stays too, a dialog's one control
        }

        return handled;
    }

    private bool MenuKeyIn(int menu, int key, bool shift, double now)
    {
        Now = now;
        LastCommands = 0;
        switch (key)
        {
            case Keys.Home:
                return MenuEdge(menu, last: false);
            case Keys.End:
                return MenuEdge(menu, last: true);
            case Keys.Tab when _nodes[menu].Role != Role.Menu:
                // A dialog's stops are a page's, in their order: a tab list is one, a TabIndex(-1) none.
                return FocusNextWithin(menu, _nodes.NextOutside(menu), shift) || _focus.IsIn(menu);
            case Keys.Up or Keys.Down or Keys.Tab:
                bool backward = key == Keys.Up || (key == Keys.Tab && shift);
                if (!_focus.IsIn(menu))
                {
                    return MenuEdge(menu, last: backward);
                }

                int target = _groups.Around(menu, _focus.Node).At(new GroupStep(!backward, ToEnd: false));
                if (target >= 0 && target != _focus.Node)
                {
                    SetFocus(target);
                }

                return true;
            default:
                return false;
        }
    }

    // A click on an item of an open menu: the menu is noted, the outermost of those it opened from, to be closed once
    // the item's command has run. An item that opens a submenu leaves it, and so does a check, a menu of them being
    // for ticking several.
    private void NoteMenuItem(int item)
    {
        bool isItem = _nodes[item].Role is Role.MenuItem or Role.None;
        if (!isItem || ((IControlElements)this).ExpandedAt(item) is not null)
        {
            return;
        }

        _menuToClose = -1;
        for (int node = _nodes[item].Parent; node >= 0; node = _nodes[node].Parent)
        {
            if (!_nodes[node].Overlay)
            {
                continue;
            }

            if (_nodes[node].Role != Role.Menu)
            {
                break;
            }

            if (_nodes[node].HasDismiss)
            {
                _menuToClose = node;
                _menuToCloseMade = _nodes[node].Made;
            }
        }
    }

    // The window was rendered after an item's command: a menu the command left open is asked to close, one it closed
    // isn't, whose OnDismiss may be the toggle that would open it again.
    private void CloseChosenMenu()
    {
        int menu = _menuToClose;
        _menuToClose = -1;
        if (menu >= 0
            && _nodes[menu].Alive
            && _nodes[menu].Made == _menuToCloseMade
            && _nodes[menu].Overlay
            && _nodes[menu].HasDismiss)
        {
            QueueMessage(_dismiss[menu]);
        }
    }

    private int _menuToClose = -1; // the menu whose item was clicked, until the next render
    private uint _menuToCloseMade;

    // Tooltips -------------------------------------------------------------------------------------

    private int TooltipAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_tooltips[node] != null || _tooltipImages[node] != null)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// Visual id of the element under the pointer whose tooltip applies (nearest ancestor-or-self with one),
    /// or -1. While a dismissible popup (a menu) is open, only elements inside it have tooltips: a tooltip
    /// for the button that opened it would cover the menu.
    /// </summary>
    public int TooltipOwnerVisualId => ActiveTooltipOwner() is int owner && owner >= 0 ? owner + 1 : -1;

    /// <summary>Tooltip text of <see cref="TooltipOwnerVisualId"/>, or null.</summary>
    public string? TooltipText => ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltips[owner] : null;

    /// <summary>The picture in the tooltip of <see cref="TooltipOwnerVisualId"/>, or null.</summary>
    public ImageSource? TooltipImage => ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltipImages[owner] : null;

    /// <summary>The square <see cref="TooltipImage"/> is fitted in, in logical px.</summary>
    public float TooltipImageSize =>
        ActiveTooltipOwner() is int owner && owner >= 0 ? _tooltipImageSizes[owner] : 0;

    /// <summary>The keys of the shown tooltip's element's <c>Shortcut</c>, drawn in the bubble.</summary>
    public KeyChord TooltipShortcut =>
        ActiveTooltipOwner() is int owner && owner >= 0 ? _nodes[owner].Shortcut : default;

    private int ActiveTooltipOwner()
    {
        int owner = _pointer.TooltipOwner;
        if (owner < 0)
        {
            return -1;
        }

        int popup = _popups.Top;
        return popup < 0 || _nodes.IsInside(owner, popup) ? owner : -1;
    }

    private int OverlayAbove(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay)
            {
                return ancestor;
            }
        }

        return -1;
    }

    // Inside a dismissible popup that isn't a dialog: a menu or a context menu.
    private bool InPopup(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay)
            {
                return _nodes[ancestor].HasDismiss && !_nodes[ancestor].Modal;
            }
        }

        return false;
    }
}
