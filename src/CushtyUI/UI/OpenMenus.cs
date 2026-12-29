namespace CushtyUI;

/// <summary>
/// What has the focus back when a popup closes, or -1 for nothing, and whether it showed no ring.
/// <paramref name="OnlyFromDialog"/> is for a menu opened by a right press with nothing focused: closing the menu
/// leaves nothing focused, and closing a dialog opened from it gives the focus to what was pressed.
/// </summary>
internal readonly record struct FocusReturn(int Node, bool Quiet, bool OnlyFromDialog = false);

/// <summary>
/// The popups that took the keyboard, outermost first, each with what had the focus when it opened, for the focus to
/// go back there. It moves no focus of itself.
/// </summary>
internal sealed class OpenMenus(Nodes nodes, Popups popups)
{
    private readonly List<(int Popup, FocusReturn Back)> _opened = [];
    private readonly List<FocusPlace> _places = []; // where each one's opener is or was, kept for the next to open

    private int _askedOn = -1; // what a right press asked a menu of, until the next update opens it

    /// <summary>
    /// A right press asked for a menu of <paramref name="node"/>. It takes no focus itself, so with nothing focused a
    /// dialog opened from the menu would have nothing to give the focus back to.
    /// </summary>
    public void AskedOn(int node) => _askedOn = node;

    /// <summary>Takes what a right press since the last update asked a menu of, or -1.</summary>
    public int TakeAskedOn()
    {
        int asked = _askedOn;
        _askedOn = -1;
        return asked;
    }

    /// <summary>The last that opened and is still open, or -1.</summary>
    public int Last => _opened.Count > 0 ? _opened[^1].Popup : -1;

    /// <summary><paramref name="popup"/> took the keyboard.</summary>
    public void Open(int popup, FocusReturn back)
    {
        _opened.Add((popup, back));
        if (_places.Count < _opened.Count)
        {
            _places.Add(new FocusPlace());
        }

        _places[_opened.Count - 1].Clear();
        NotePlaces();
    }

    /// <summary>The last menu, still open, was asked for again by a right press on <paramref name="node"/>.</summary>
    public void MoveLastTo(int node)
    {
        (int popup, FocusReturn back) = _opened[^1];
        if (back.OnlyFromDialog)
        {
            _opened[^1] = (popup, back with { Node = node });
        }
    }

    /// <summary>
    /// Before an update, notes where the openers are, for the focus to go near one the update takes away: the row a
    /// dialog asked about.
    /// </summary>
    public void NotePlaces()
    {
        for (int i = 0; i < _opened.Count; i++)
        {
            int opener = _opened[i].Back.Node;
            if (opener >= 0 && nodes[opener].Alive)
            {
                _places[i].Note(nodes, opener);
            }
        }
    }

    /// <summary>
    /// Takes out those that have closed, from the last. False when none has; <paramref name="back"/> is what the
    /// outermost of them took the focus from, and <paramref name="place"/> where that is or was.
    /// </summary>
    public bool TakeClosed(out FocusReturn back, out FocusPlace? place)
    {
        place = null;
        back = new FocusReturn(-1, Quiet: false);
        bool closed = false;
        while (_opened.Count > 0 && (Last < 0 || !popups.HoldsKeys(Last)))
        {
            back = _opened[^1].Back;
            place = _places[_opened.Count - 1];
            _opened.RemoveAt(_opened.Count - 1);
            closed = true;
        }

        return closed;
    }

    /// <summary>
    /// The focus goes to <paramref name="node"/>, out of the popups it isn't in: it goes back there when they close.
    /// True if there were any.
    /// </summary>
    public bool LeaveFor(int node)
    {
        bool left = false;
        for (int i = _opened.Count - 1; i >= 0 && !nodes.IsInside(node, _opened[i].Popup); i--)
        {
            _opened[i] = (_opened[i].Popup, new FocusReturn(node, Quiet: false));
            left = true;
        }

        return left;
    }

    /// <summary>Whether the focus goes back to element <paramref name="index"/> when a popup closes.</summary>
    public bool GoesBackTo(int index)
    {
        foreach ((int _, FocusReturn back) in _opened)
        {
            if (back.Node == index)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Element <paramref name="index"/> is going: it is no open popup, nor has the focus back, which goes to
    /// <paramref name="list"/> instead for a list's row (-1 for none).
    /// </summary>
    public void Forget(int index, int list)
    {
        if (_askedOn == index)
        {
            _askedOn = -1;
        }

        for (int i = 0; i < _opened.Count; i++)
        {
            (int popup, FocusReturn back) = _opened[i];
            if (popup == index || back.Node == index)
            {
                _opened[i] = (popup == index ? -1 : popup, back.Node == index ? back with { Node = list } : back);
            }
        }
    }
}
