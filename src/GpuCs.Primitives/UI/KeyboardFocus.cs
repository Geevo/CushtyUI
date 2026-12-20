namespace GpuCs.UI;

/// <summary>
/// Which element the keys go to, and how it came to have them: by a key, when it shows the focus ring, or by a press,
/// when it doesn't. It also keeps what outlives a move: the text whose selection still shows while a menu has the
/// focus, where the focus was when its element went, and which elements are to be told that it moved, of those
/// <paramref name="hears"/> says listen. It moves nothing of itself and draws nothing.
/// </summary>
internal sealed class KeyboardFocus(Nodes nodes, Func<int, bool> hears)
{
    private const int MostLost = 16;

    // What held the element that went with the focus, nearest first, with what was after and before it there.
    private readonly LostPlace[] _lost = new LostPlace[MostLost];
    private int _lostCount;
    private bool _lostQuiet;
    private readonly LostPlace[] _place = new LostPlace[MostLost]; // where the focus was before this update
    private int _placeCount;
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
    /// with none (-1) nothing has it, and what it was in is kept for <see cref="TakeLost"/>.
    /// </summary>
    public void Leave(int list)
    {
        bool noted = _placeOf == Node && _placeCount > 0;
        int parent = nodes[Node].Parent;
        Node = list;
        // What was in a virtual list and scrolled out of its window isn't gone: focusing another would scroll back.
        if (list >= 0 || (parent >= 0 && nodes[parent].Virtual))
        {
            _lostCount = 0;
            return;
        }

        _lostQuiet = IsQuiet;
        if (noted)
        {
            _place.AsSpan(0, _placeCount).CopyTo(_lost);
            _lostCount = _placeCount;
            return;
        }

        _lostCount = 0;
        for (int above = parent; above >= 0 && _lostCount < MostLost; above = nodes[above].Parent)
        {
            if (nodes[above].Alive)
            {
                _lost[_lostCount++] = new LostPlace(nodes[above].Path, LostPlace.None, LostPlace.None);
            }
        }
    }

    /// <summary>
    /// Before an update, notes where the element with the focus is while the tree is as it was: what holds it, and
    /// what's after and before it there, for <see cref="Leave"/> to keep if the update takes it away.
    /// </summary>
    public void NotePlace()
    {
        _placeOf = Node;
        _placeCount = 0;
        if (Node < 0 || !nodes[Node].Alive)
        {
            return;
        }

        int child = Node;
        for (int above = nodes[Node].Parent; above >= 0 && _placeCount < MostLost; above = nodes[above].Parent)
        {
            int before = -1;
            for (int sibling = nodes[above].FirstChild; sibling >= 0 && sibling != child;
                sibling = nodes[sibling].NextSibling)
            {
                before = sibling;
            }

            _place[_placeCount++] = new LostPlace(nodes[above].Path, PathOf(nodes[child].NextSibling), PathOf(before));
            child = above;
        }
    }

    private long PathOf(int node) => node >= 0 ? nodes[node].Path : LostPlace.None;

    /// <summary>
    /// Once after its element went, the paths of what that was in, nearest first, for the focus to go to the nearest
    /// still there rather than nowhere, where Tab would start again from the top of the window. Empty when something
    /// has it already: a dialog that shut gave it back to its opener.
    /// </summary>
    public ReadOnlySpan<LostPlace> TakeLost(out bool quiet)
    {
        int count = Node >= 0 ? 0 : _lostCount;
        _lostCount = 0;
        quiet = _lostQuiet;
        return _lost.AsSpan(0, count);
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
/// Where an element that had the focus was: what held it, and what came after and before it there (or what held
/// them), as identity paths; <see cref="None"/> for none.
/// </summary>
internal readonly record struct LostPlace(long Around, long After, long Before)
{
    /// <summary>No element.</summary>
    public const long None = long.MinValue;
}
