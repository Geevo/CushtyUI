namespace CushtyUI;

/// <summary>
/// What few elements have, by the element's index, a place for each that has it rather than for every element. One
/// without reads as all defaults. Places are used again, so an update that gives no element its first makes nothing.
/// </summary>
internal sealed class NodeStore<T> where T : struct
{
    private const int LeastNodes = 256;
    private const int Least = 16;

    // By element, its place in _items. The first is never given out: it is the defaults of those without.
    private int[] _placeOf = new int[LeastNodes];
    private T[] _items = new T[Least];
    private int[] _free = new int[Least];
    private int _freeCount;
    private int _top = 1;

    /// <summary>How many elements have one (tests).</summary>
    public int Count => _top - 1 - _freeCount;

    /// <summary>How many there is room for (tests).</summary>
    public int Capacity => _items.Length;

    /// <summary>What an element has, to read; all defaults for one with none.</summary>
    public ref readonly T this[int node] => ref _items[_placeOf[node]];

    /// <summary>
    /// An element's own, to change, made on first use. Hold it no longer than that: another's first may move them.
    /// </summary>
    public ref T Of(int node)
    {
        if (_placeOf[node] == 0)
        {
            _placeOf[node] = Add();
        }

        return ref _items[_placeOf[node]];
    }

    public void Set(int node, in T value) => Of(node) = value;

    /// <summary>An element has none now, and what it had is let go.</summary>
    public void Drop(int node)
    {
        int place = _placeOf[node];
        if (place == 0)
        {
            return;
        }

        _placeOf[node] = 0;
        _items[place] = default;
        _free[_freeCount++] = place;
    }

    /// <summary>Makes room for <paramref name="nodes"/> elements, and gives back what more of them needed.</summary>
    public void Resize(int nodes)
    {
        bool shrinks = nodes < _placeOf.Length;
        for (int node = nodes; node < _placeOf.Length; node++)
        {
            Drop(node);
        }

        Array.Resize(ref _placeOf, nodes);
        if (shrinks)
        {
            Trim();
        }
    }

    private int Add()
    {
        if (_freeCount > 0)
        {
            return _free[--_freeCount];
        }

        if (_top == _items.Length)
        {
            Array.Resize(ref _items, _top * 2);
            Array.Resize(ref _free, _top * 2);
        }

        return _top++;
    }

    // Closes them up in a smaller array where they hold four times what is used.
    private void Trim()
    {
        int size = Collections.Capacity.Trimmed(_items.Length, Count + 1, Least);
        if (size >= _items.Length)
        {
            return;
        }

        var kept = new T[size];
        int top = 1;
        for (int node = 0; node < _placeOf.Length; node++)
        {
            if (_placeOf[node] != 0)
            {
                kept[top] = _items[_placeOf[node]];
                _placeOf[node] = top++;
            }
        }

        _items = kept;
        _free = new int[size];
        _freeCount = 0;
        _top = top;
    }
}
