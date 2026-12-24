namespace CushtyUI;

/// <summary>
/// Which element the keys go to, and how it came to have them: by a key, when it shows the focus ring, or by a press,
/// when it doesn't. It also keeps what outlives a move: the text whose selection still shows while a menu has the
/// focus, where the focus was when its element went, and which elements are to be told that it moved, of those
/// <paramref name="hears"/> says listen. It moves nothing of itself and draws nothing.
/// </summary>
internal sealed class KeyboardFocus(Nodes nodes, Func<int, bool> hears)
{
    private readonly FocusPlace _lost = new(); // where the element was that went with the focus
    private bool _lostQuiet;
    private readonly FocusPlace _place = new(); // where the focus was before this update
    private int _placeOf = -1;

    private int _told = -1;         // where the focus was when its listeners were last told,
    private List<int> _around = []; // and those round it then
    private List<int> _aroundNow = [];
    private readonly List<int> _changed = [];

    /// <summary>The element with the focus, or -1.</summary>
    public int Node { get; private set; } = -1;

    /// <summary>Something has the focus, and is in the tree.</summary>
    public bool IsLive => Node >= 0 && nodes[Node].Alive;

    /// <summary>It shows no ring: a press put it there, and no key was used since.</summary>
    public bool IsQuiet { get; private set; }

    /// <summary>
    /// A press on a control put it there, so it doesn't hold its row's ShowOnHover elements open, nor a menu that
    /// opens take it as opened by a key.
    /// </summary>
    public bool IsByPress { get; private set; }

    /// <summary>The last input was the pointer's: where the focus goes next is quiet.</summary>
    public bool PointerLed { get; set; } = true;

    /// <summary>
    /// The last press left it where it was, in a toolbar (<c>KeepsFocus</c>): a menu that opens there takes the keys.
    /// </summary>
    public bool IsKeptByPress { get; set; }

    /// <summary>A text whose selection still shows while a menu has the focus, or -1.</summary>
    public int Parked { get; private set; } = -1;

    /// <summary>Whether it is on <paramref name="node"/> or inside it.</summary>
    public bool IsIn(int node) => Node >= 0 && nodes.IsInside(Node, node);

    /// <summary>Gives <paramref name="node"/> the focus, or nothing for -1. False when it has it already.</summary>
    public bool MoveTo(int node)
    {
        if (Node == node)
        {
            return false;
        }

        Node = node;
        IsQuiet = PointerLed;
        IsByPress = false;
        return true;
    }

    /// <summary>A list gives it to its row, or the row to its list, its ring as it was.</summary>
    public void HandTo(int node) => Node = node;

    /// <summary>It shows no ring until a key is used.</summary>
    public void Quieten(bool byPress = false)
    {
        IsQuiet = true;
        IsByPress |= byPress;
    }

    /// <summary>A key was used: it shows its ring, and is no longer a press's.</summary>
    public void Ring() => IsQuiet = IsByPress = false;

    /// <summary>The focus went from <paramref name="text"/> to a menu: its selection goes on showing.</summary>
    public void Park(int text) => Parked = text;

    /// <summary>
    /// The focus moved to <paramref name="node"/>: the parked text it has left for good, whose selection goes, or -1
    /// for none, as when it went on to another menu or back to the text.
    /// </summary>
    public int Unpark(int node, bool toMenu)
    {
        int parked = Parked;
        if (parked < 0 || (toMenu && parked != node))
        {
            return -1;
        }

        Parked = -1;
        return parked == node ? -1 : parked;
    }

    /// <summary>Element <paramref name="index"/> is going: it is no longer a parked text.</summary>
    public void Forget(int index)
    {
        if (Parked == index)
        {
            Parked = -1;
        }
    }

    /// <summary>
    /// The element with the focus went from the tree. <paramref name="list"/> holds it for a row that may come back;
    /// with none (-1) nothing has it, and what it was in is kept for <see cref="TakeLost"/>, unless it was
    /// <paramref name="scrolledOut"/> of a virtual list's rows: it isn't gone, and focusing another scrolls back.
    /// </summary>
    public void Leave(int list, bool scrolledOut = false)
    {
        bool noted = _placeOf == Node && !_place.IsEmpty;
        int parent = nodes[Node].Parent;
        Node = list;
        if (list >= 0
            || scrolledOut
            || (parent >= 0 && nodes[parent].Virtual))
        {
            _lost.Clear();
            return;
        }

        _lostQuiet = IsQuiet;
        if (noted)
        {
            _lost.CopyFrom(_place);
        }
        else
        {
            _lost.NoteAround(nodes, parent);
        }
    }

    /// <summary>
    /// A popup closed whose opener is gone: the focus is looked for from <paramref name="place"/>, where that was,
    /// rather than from the popup.
    /// </summary>
    public void LoseAt(FocusPlace place, bool quiet)
    {
        Node = -1;
        _lost.CopyFrom(place);
        _lostQuiet = quiet;
    }

    /// <summary>
    /// Before an update, notes where the element with the focus is while the tree is as it was: what holds it, and
    /// what's after and before it there, for <see cref="Leave"/> to keep if the update takes it away.
    /// </summary>
    public void NotePlace()
    {
        _placeOf = Node;
        _place.Clear();
        if (IsLive)
        {
            _place.Note(nodes, Node);
        }
    }

    /// <summary>
    /// Once after its element went, the paths of what that was in, nearest first, for the focus to go to the nearest
    /// still there rather than nowhere, where Tab would start again from the top of the window. Empty when something
    /// has it already: a dialog that shut gave it back to its opener.
    /// </summary>
    public ReadOnlySpan<LostPlace> TakeLost(out bool quiet)
    {
        ReadOnlySpan<LostPlace> places = Node >= 0 ? [] : _lost.Places;
        _lost.Clear();
        quiet = _lostQuiet;
        return places;
    }

    /// <summary>
    /// The listeners to tell since this was last asked: those round where the focus was and not where it is, then
    /// those round where it is and not where it was. The list is this class's own, good until it's asked again.
    /// </summary>
    public List<int> TakeChanged()
    {
        _changed.Clear();
        if (Node == _told)
        {
            return _changed;
        }

        _told = Node;
        _aroundNow.Clear();
        for (int node = IsLive ? Node : -1; node >= 0; node = nodes[node].Parent)
        {
            if (hears(node))
            {
                _aroundNow.Add(node);
            }
        }

        foreach (int left in _around)
        {
            if (nodes[left].Alive && hears(left) && !_aroundNow.Contains(left))
            {
                _changed.Add(left);
            }
        }

        foreach (int entered in _aroundNow)
        {
            if (!_around.Contains(entered))
            {
                _changed.Add(entered);
            }
        }

        (_around, _aroundNow) = (_aroundNow, _around);
        return _changed;
    }
}

/// <summary>
/// Where an element is, kept as identity paths so that it outlives the element: what holds it, nearest first, with
/// what's after and before it there.
/// </summary>
internal sealed class FocusPlace
{
    private const int Most = 16;

    private readonly LostPlace[] _places = new LostPlace[Most];
    private int _count;

    public bool IsEmpty => _count == 0;

    /// <summary>What held it, nearest first: good until the next note, a <see cref="Clear"/> included.</summary>
    public ReadOnlySpan<LostPlace> Places => _places.AsSpan(0, _count);

    public void Clear() => _count = 0;

    public void CopyFrom(FocusPlace other)
    {
        _count = other._count;
        other.Places.CopyTo(_places);
    }

    /// <summary>Notes where <paramref name="node"/> is, while the tree is as it was.</summary>
    public void Note(Nodes nodes, int node)
    {
        _count = 0;
        int child = node;
        for (int above = nodes[node].Parent; above >= 0 && _count < Most; above = nodes[above].Parent)
        {
            int before = -1;
            for (int sibling = nodes[above].FirstChild; sibling >= 0 && sibling != child;
                sibling = nodes[sibling].NextSibling)
            {
                before = sibling;
            }

            int after = nodes[child].NextSibling;
            _places[_count++] = new LostPlace(nodes[above].Path, PathOf(nodes, after), PathOf(nodes, before));
            child = above;
        }
    }

    /// <summary>Notes what's round an element already gone, from <paramref name="parent"/> up.</summary>
    public void NoteAround(Nodes nodes, int parent)
    {
        _count = 0;
        for (int above = parent; above >= 0 && _count < Most; above = nodes[above].Parent)
        {
            if (nodes[above].Alive)
            {
                _places[_count++] = new LostPlace(nodes[above].Path, LostPlace.None, LostPlace.None);
            }
        }
    }

    private static long PathOf(Nodes nodes, int node) => node >= 0 ? nodes[node].Path : LostPlace.None;
}

/// <summary>
/// Where an element that had the focus was: what held it, and what came after and before it there (or what held
/// them), as identity paths; <see cref="None"/> for none.
/// </summary>
internal readonly record struct LostPlace(long Around, long After, long Before)
{
    /// <summary>No element.</summary>
    public const long None = long.MinValue;
}
