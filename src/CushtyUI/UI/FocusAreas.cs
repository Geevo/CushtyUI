using CushtyUI.Platform;

namespace CushtyUI;

/// <summary>
/// The areas of the window that a key moves the focus into (<c>FocusKey</c>), on from one to the next with the same key
/// and from the last back where it was.
/// </summary>
internal sealed class FocusAreas(Nodes nodes, KeyboardFocus focus, IFocusable focusable)
{
    private readonly record struct Area(int Node, KeyChord Key, bool TakesLast);

    private readonly List<Area> _areas = []; // as of the last render
    private int _cameFrom = -1; // where the focus was before a key moved it into the first

    /// <summary>An update begins: the areas are those it finds.</summary>
    public void Clear() => _areas.Clear();

    /// <summary>
    /// The element is an area: <paramref name="key"/> moves the focus to the first thing in it that takes it, or with
    /// <paramref name="takesLast"/> to the first in the last of its children that has one.
    /// </summary>
    public void Add(int node, KeyChord key, bool takesLast) => _areas.Add(new Area(node, key, takesLast));

    /// <summary>
    /// Where a key moves the focus, -1 for nowhere. False when no area with the key has anything to focus, or they're
    /// outside <paramref name="popup"/>, the one open (-1 for none), which keeps the focus.
    /// </summary>
    public bool TryMove(KeyChord key, int popup, out int target)
    {
        target = -1;
        int current = _areas.Count - 1;
        while (current >= 0 && !(Takes(_areas[current], key, popup) && focus.IsIn(_areas[current].Node)))
        {
            current--;
        }

        for (int i = current + 1; i < _areas.Count; i++)
        {
            target = Takes(_areas[i], key, popup) ? EntryOf(_areas[i]) : -1;
            if (target < 0)
            {
                continue;
            }

            if (current < 0)
            {
                _cameFrom = focus.Node;
            }

            return true;
        }

        if (current < 0)
        {
            return false;
        }

        target = _cameFrom >= 0 && focusable.TakesFocus(_cameFrom) ? _cameFrom : -1;
        _cameFrom = -1;
        return true;
    }

    private bool Takes(Area area, KeyChord key, int popup) =>
        nodes[area.Node].Alive && area.Key == key && (popup < 0 || nodes.IsInside(area.Node, popup));

    private int EntryOf(Area area)
    {
        int entry = -1;
        for (int child = nodes[area.Node].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            int end = nodes.NextOutside(child), node = child;
            while (node >= 0 && node != end && !focusable.TakesFocus(node))
            {
                node = nodes.Next(node);
            }

            bool found = node >= 0 && node != end;
            entry = found ? node : entry;
            if (found && !area.TakesLast)
            {
                break;
            }
        }

        return entry;
    }
}
