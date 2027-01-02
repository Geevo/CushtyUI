using CushtyUI.Collections;

namespace CushtyUI;

/// <summary>
/// The elements of a tree, each at an index it keeps while it lives, which is taken again once it has gone. They are in
/// one array, made ahead and reused, so an update that changes nothing makes nothing. What an element is and does is
/// the tree's: this knows which there are, which is in which, and finds one.
/// </summary>
internal sealed class Nodes
{
    private const int Least = 256;
    private const int LeastFree = 64;

    private readonly record struct NodeKey(int Parent, long Key);

    private readonly Dictionary<NodeKey, int> _byKey = new(Least);
    private Node[] _nodes = new Node[Least];
    private int[] _free = new int[LeastFree];
    private int _freeCount;
    private uint _made;

    /// <summary>An element, alive or not. Adding one may move them all, so hold no reference across it.</summary>
    public ref Node this[int index] => ref _nodes[index];

    /// <summary>How many are alive.</summary>
    public int Count { get; private set; }

    /// <summary>One past the last index ever taken: none at it or after is alive.</summary>
    public int HighWater { get; private set; }

    /// <summary>How many there is room for: what is kept beside them, by index, has as many places.</summary>
    public int Capacity => _nodes.Length;

    /// <summary>The array itself, to see it collected once it's let go (tests).</summary>
    public object Array => _nodes;

    /// <summary>Makes room for <paramref name="count"/> elements in one step, where there is less.</summary>
    /// <returns>Whether there was less.</returns>
    public bool Expect(int count)
    {
        if (count <= _nodes.Length)
        {
            return false;
        }

        System.Array.Resize(ref _nodes, Collections.Capacity.Grown(_nodes.Length, count));
        _byKey.EnsureCapacity(count);
        return true;
    }

    /// <summary>
    /// Makes an element in <paramref name="parent"/> (-1 for the root), in no order among its children yet.
    /// </summary>
    public int Add(int parent, long key)
    {
        int index;
        if (_freeCount > 0)
        {
            index = _free[--_freeCount];
        }
        else
        {
            index = HighWater++;
            if (index == _nodes.Length)
            {
                System.Array.Resize(ref _nodes, index * 2);
            }
        }

        ref Node node = ref _nodes[index];
        node = default;
        node.Key = key;
        node.Parent = parent;
        node.FirstChild = node.NextSibling = -1;
        node.Alive = true;
        node.Made = ++_made;
        if (parent >= 0)
        {
            _byKey.Add(new NodeKey(parent, key), index);
        }

        Count++;
        return index;
    }

    /// <summary>
    /// An element goes, those in it gone already. The next made may take its index; until then what it was can still
    /// be read there.
    /// </summary>
    public void Remove(int index)
    {
        ForgetKey(index);
        ref Node node = ref _nodes[index];
        node.Alive = false;
        node.FirstChild = node.NextSibling = -1;
        if (_freeCount == _free.Length)
        {
            System.Array.Resize(ref _free, _free.Length * 2);
        }

        _free[_freeCount++] = index;
        Count--;
    }

    /// <summary>The element with a key in its parent, -1 for none.</summary>
    public int Find(int parent, long key) => _byKey.GetValueOrDefault(new NodeKey(parent, key), -1);

    /// <summary>
    /// An element is no longer found by its key, so another may have it. Nothing where another has it already: an
    /// element that morphs goes late, when its parent may have gone and that one's index been taken.
    /// </summary>
    public void ForgetKey(int index)
    {
        var key = new NodeKey(_nodes[index].Parent, _nodes[index].Key);
        if (_byKey.TryGetValue(key, out int owner) && owner == index)
        {
            _byKey.Remove(key);
        }
    }

    /// <summary>The element the compositor knows by this id, -1 if none is alive there.</summary>
    public int OfVisual(int visualId)
    {
        int node = visualId - 1;
        return node >= 0 && node < HighWater && _nodes[node].Alive ? node : -1;
    }

    /// <summary>The first element with this identity path, or -1.</summary>
    public int WithPath(long path)
    {
        for (int node = 0; node < HighWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Path == path)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>The element after one in the order of the page: its first child, or what comes after it.</summary>
    public int Next(int node) => _nodes[node].FirstChild is >= 0 and int child ? child : NextOutside(node);

    /// <summary>The element after one and all that's in it; -1 at the end.</summary>
    public int NextOutside(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].NextSibling >= 0)
            {
                return _nodes[node].NextSibling;
            }
        }

        return -1;
    }

    /// <summary>
    /// The element after <paramref name="node"/> in <paramref name="root"/>, passing over popups, which lie over the
    /// page and aren't a part of it; -1 at the end.
    /// </summary>
    public int NextInPage(int node, int root)
    {
        int child = _nodes[node].FirstChild;
        while (child >= 0 && _nodes[child].Overlay)
        {
            child = _nodes[child].NextSibling;
        }

        if (child >= 0)
        {
            return child;
        }

        while (node != root && node >= 0)
        {
            int sibling = _nodes[node].NextSibling;
            while (sibling >= 0 && _nodes[sibling].Overlay)
            {
                sibling = _nodes[sibling].NextSibling;
            }

            if (sibling >= 0)
            {
                return sibling;
            }

            node = _nodes[node].Parent;
        }

        return -1;
    }

    /// <summary>
    /// The paragraph straight after <paramref name="node"/> that is one text with it (<c>ContinuesText()</c>), or -1.
    /// </summary>
    public int NextPiece(int node)
    {
        int next = _nodes[node].NextSibling;
        bool continues = next >= 0 && _nodes[next].ContinuesText && IsPiece(node) && IsPiece(next);
        return continues ? next : -1;
    }

    /// <summary>
    /// The first piece of the text <paramref name="node"/> is a piece of: itself, unless it continues one.
    /// </summary>
    public int FirstPiece(int node)
    {
        if (!_nodes[node].ContinuesText || _nodes[node].Parent < 0)
        {
            return node;
        }

        int child = _nodes[_nodes[node].Parent].FirstChild;
        int first = child;
        while (child >= 0 && child != node)
        {
            int next = NextPiece(child);
            child = _nodes[child].NextSibling;
            first = next >= 0 ? first : child;
        }

        return child == node ? first : node;
    }

    // One that is a control, a heading, a popup or shut away is met by itself, not as a part of a text.
    private bool IsPiece(int node)
    {
        ref Node piece = ref _nodes[node];
        return piece.IsParagraph
            && piece.Role is Role.None or Role.Text
            && !piece.HasClick && !piece.HasInput && !piece.Overlay && !piece.Inert;
    }

    /// <summary>The last element in one, in the order of the page: itself if nothing is in it.</summary>
    public int LastInSubtree(int node)
    {
        while (_nodes[node].FirstChild >= 0)
        {
            int child = _nodes[node].FirstChild;
            while (_nodes[child].NextSibling >= 0)
            {
                child = _nodes[child].NextSibling;
            }

            node = child;
        }

        return node;
    }

    /// <summary>Whether an element is another, or in it.</summary>
    public bool IsInside(int node, int ancestor)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (node == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gives back the room a larger page took, down to the last element alive.</summary>
    public void Trim()
    {
        int live = HighWater;
        while (live > 0 && !_nodes[live - 1].Alive)
        {
            live--;
        }

        if (live < HighWater)
        {
            // Free places past the last live one are forgotten, so the next made past it is made new.
            int kept = 0;
            for (int i = 0; i < _freeCount; i++)
            {
                if (_free[i] < live)
                {
                    _free[kept++] = _free[i];
                }
            }

            _freeCount = kept;
            HighWater = live;
        }

        int room = Collections.Capacity.Trimmed(_nodes.Length, live, Least);
        if (room < _nodes.Length)
        {
            System.Array.Resize(ref _nodes, room);
        }

        int free = Collections.Capacity.Trimmed(_free.Length, _freeCount, LeastFree);
        if (free < _free.Length)
        {
            System.Array.Resize(ref _free, free);
        }

        Collections.Capacity.TrimExcess(_byKey, Least);
    }

    /// <summary>The element's size may have changed: it and all it's in are laid out again.</summary>
    public void MarkDirty(int node)
    {
        // Invariant: a dirty node's ancestors are dirty, so the walk can stop at the first dirty one.
        while (node >= 0 && !this[node].MeasureDirty)
        {
            this[node].MeasureDirty = true;
            this[node].ArrangeDirty = true;
            node = this[node].Parent;
        }

        if (node >= 0)
        {
            this[node].ArrangeDirty = true;
        }
    }
}
