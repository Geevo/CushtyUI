namespace CushtyUI.Compositing;

/// <summary>
/// What only some visuals have, kept once for each that has it: a visual holds the number of its item, 0 for none.
/// Item 0 is a blank one, so what a visual without an item has can be read like any other's, and never written.
/// </summary>
/// <param name="blank">What an item starts as.</param>
internal sealed class SideTable<T>(T blank)
    where T : struct
{
    private const int FirstItems = 8;

    private T[] _items = Room(FirstItems, blank);
    private int[] _free = new int[FirstItems];
    private int _freeCount;
    private int _top = 1;

    /// <summary>How many visuals have an item.</summary>
    public int Count => _top - 1 - _freeCount;

    /// <summary>How many items there is room for, the blank one with them.</summary>
    public int Capacity => _items.Length;

    /// <summary>How many times it grew.</summary>
    public int Growths { get; private set; }

    /// <summary>Whether it has room for four times what it holds (<see cref="StartOver"/>).</summary>
    public bool HoldsTooMany => TrimmedTo < _items.Length;

    private int TrimmedTo => Collections.Capacity.Trimmed(_items.Length, Count + 1, FirstItems);

    /// <summary>An item. Good until the next is taken.</summary>
    public ref T this[int item] => ref _items[item];

    /// <summary>The number of a new item, blank.</summary>
    public int Take()
    {
        if (_freeCount == 0 && _top == _items.Length)
        {
            Array.Resize(ref _items, _top * 2);
            Array.Resize(ref _free, _top * 2);
            Growths++;
        }

        int item = _freeCount > 0 ? _free[--_freeCount] : _top++;
        _items[item] = blank;
        return item;
    }

    /// <summary>Gives an item back; 0 has none to give.</summary>
    public void Free(int item)
    {
        if (item != 0)
        {
            _free[_freeCount++] = item;
        }
    }

    /// <summary>
    /// Empties it into an array no bigger than it needs. Returns the items it had, by their old numbers: those still
    /// wanted go back with <see cref="Keep"/>.
    /// </summary>
    public T[] StartOver()
    {
        T[] had = _items;
        int room = TrimmedTo;
        _items = Room(room, blank);
        _free = new int[room];
        _freeCount = 0;
        _top = 1;
        return had;
    }

    /// <summary>Puts back an item it had before <see cref="StartOver"/>. Its new number.</summary>
    public int Keep(in T item)
    {
        int kept = Take();
        _items[kept] = item;
        return kept;
    }

    private static T[] Room(int items, T blank)
    {
        var room = new T[items];
        room[0] = blank;
        return room;
    }
}
