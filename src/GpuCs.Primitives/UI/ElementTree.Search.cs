namespace GpuCs.UI;

// An element a search found, once its view is placed: found again by its ElementLocator, scrolled into view and marked
// with a glow until the mark is taken off.
internal sealed partial class ElementTree<TMsg>
{
    private int _marked = -1;
    private uint _markedMade;
    private BoxShadow _markGlow;

    /// <summary>
    /// The element <paramref name="element"/> names: the first whose key and those of the elements round it, up to
    /// the view's own, are the locator's. -1 when none is.
    /// </summary>
    public int Locate(ElementLocator element)
    {
        ReadOnlySpan<long> keys = element.Keys;
        if (keys.IsEmpty)
        {
            return -1;
        }

        for (int node = 0; node < _nodes.HighWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Key == keys[^1] && Within(node, keys))
            {
                return node;
            }
        }

        return -1;
    }

    // Whether the elements round node have the keys before the last, nearest last.
    private bool Within(int node, ReadOnlySpan<long> keys)
    {
        int above = _nodes[node].Parent;
        for (int level = keys.Length - 2; level >= 0; level--)
        {
            if (above < 0 || _nodes[above].Key != keys[level])
            {
                return false;
            }

            above = _nodes[above].Parent;
        }

        return true;
    }

    /// <summary>
    /// Scrolls every scroller <paramref name="node"/> is in so it shows in the middle of each, as far as they go: an
    /// element picked from elsewhere, with what is round it. False if it doesn't live.
    /// </summary>
    public bool RevealCentred(int node, double now)
    {
        if (node < 0 || node >= _nodes.Capacity || !_nodes[node].Alive)
        {
            return false;
        }

        Now = now;
        const float Margin = 8;
        RectF rect = _nodes[node].Rect;
        var area = new RectF(rect.X - Margin, rect.Y - Margin, rect.Width + (2 * Margin), rect.Height + (2 * Margin));
        for (int scroller = _scrollers.Above(_nodes[node].Parent); scroller >= 0;
            scroller = _scrollers.Above(_nodes[scroller].Parent))
        {
            _scrollers.Show(scroller, area, centred: true);
            // Once this one brings it to its middle, that's where it is for the one this scrolls in.
            area = CentredIn(_nodes[scroller].Rect, area);
        }

        return true;
    }

    // An area of the size of <paramref name="area"/>, no larger than <paramref name="view"/>, in its middle.
    private static RectF CentredIn(RectF view, RectF area)
    {
        float width = Math.Min(area.Width, view.Width);
        float height = Math.Min(area.Height, view.Height);
        return new RectF(view.X + ((view.Width - width) / 2), view.Y + ((view.Height - height) / 2), width, height);
    }

    /// <summary>
    /// Draws <paramref name="glow"/> round <paramref name="node"/> in place of its own shadow, springing in, until
    /// -1 (or another node) is marked, when it fades out on the element's spring. A mark on an element that goes goes
    /// with it. In a box that clips what's in it (a picture's frame), the glow goes round the box, where it shows.
    /// </summary>
    public void Mark(int node, BoxShadow glow)
    {
        int was = MarkedNode;
        bool lives = node >= 0 && node < _nodes.Capacity && _nodes[node].Alive;
        if (lives)
        {
            node = OutsideClips(node);
        }

        _marked = lives ? node : -1;
        _markedMade = lives ? _nodes[node].Made : 0;
        _markGlow = glow;
        if (was >= 0 && was != _marked)
        {
            SyncPaint(was, interaction: false);
        }

        if (_marked >= 0)
        {
            SyncPaint(_marked, interaction: false);
        }
    }

    // The element itself, or the outermost box round it that clips without scrolling, whose edge would cut its glow.
    // A scroller's edge stays: the element is scrolled clear of it.
    private int OutsideClips(int node)
    {
        int parent = _nodes[node].Parent;
        while (parent >= 0 && _nodes[parent].Layout.Clip && _nodes[parent].Layout.Scroll == ScrollMode.None)
        {
            node = parent;
            parent = _nodes[node].Parent;
        }

        return node;
    }

    /// <summary>The element marked now, -1 for none (for the tests).</summary>
    internal int MarkedElement => MarkedNode;

    // The node marked, if it still lives, else -1.
    private int MarkedNode =>
        _marked >= 0 && _nodes[_marked].Alive && _nodes[_marked].Made == _markedMade ? _marked : -1;

    // The shadow the element draws: a mark's glow in place of its own while it's marked.
    private BoxShadow ShadowOf(int index)
    {
        if (index == MarkedNode)
        {
            return _markGlow;
        }

        return _nodes[index].Paint.HasShadow ? _extras[index].Shadow : default;
    }

    // Its corners: a mark rounds those of an element that has none of its own, so the glow round a text is soft.
    private float RadiusOf(int index)
    {
        ref PaintStyle paint = ref _nodes[index].Paint;
        return index == MarkedNode && paint.Radius == 0 ? MarkRadius : paint.Radius;
    }

    private const float MarkRadius = 6;
}
