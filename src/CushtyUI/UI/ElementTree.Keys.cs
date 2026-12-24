namespace CushtyUI;

// Finding an element by the id a page gave it: Focus("email"), BoundsOf(3), ScrollToRow("list", row), LabelledBy.
// An id is unique only among an element's siblings, and a control in the framework numbers its own parts (a badge's
// dot, a dialog's OK button) from 1 inside the element the page described. Those parts have no line of the app's
// (Ui.Source leaves them none), so a page's id never means one of them: Focus(1) is the page's element 1, not the
// first control's part 1.
internal sealed partial class ElementTree<TMsg>
{
    // Whether the element is a control's own part: described by the framework (no line of the app's) inside an element
    // the app described. A framework page with no app line anywhere above it (the inspector) has no parts by this, so
    // its own ids are found.
    private bool IsControlPart(int node)
    {
        if (_sources[node].File != null)
        {
            return false;
        }

        for (int above = _nodes[node].Parent; above >= 0; above = _nodes[above].Parent)
        {
            if (_sources[above].File != null)
            {
                return true;
            }
        }

        return false;
    }

    // The first live element with this key that the page described, not a control's part, or the next one after the
    // element given; -1 for none.
    private int WithKey(long key, int after = -1)
    {
        for (int node = after + 1; node < _nodes.HighWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Key == key && !IsControlPart(node))
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>What the compositor knows the first element with this key by, or -1 with none.</summary>
    internal int VisualOf(ElementId key) => WithKey(key.Value) is >= 0 and int node ? node + 1 : -1;

    /// <summary>
    /// The bounds of the first element with this key, a control's own part too (a table's selection box): for tests of
    /// the controls, which no page can find by its key.
    /// </summary>
    internal bool TryGetPartBounds(ElementId key, out RectF bounds)
    {
        long elementKey = key.Value;
        for (int node = 0; node < _nodes.HighWater; node++)
        {
            if (_nodes[node].Alive && _nodes[node].Key == elementKey)
            {
                bounds = _onScreen.BoundsOf(node);
                return true;
            }
        }

        bounds = default;
        return false;
    }

    /// <summary>
    /// Where the elements of the last render with this id are, in the app's source (<c>Board.cs:40</c>), when more
    /// than one has it, so a lookup by it (<c>Focus(1)</c>) took the first: empty when one or none has it.
    /// </summary>
    internal string SharedIdLines(ElementId key) => SharedKeyLines(key.Value);

    private string SharedKeyLines(long key)
    {
        int first = -1;
        System.Text.StringBuilder? lines = null;
        for (int node = 0; node < _nodes.HighWater; node++)
        {
            if (!_nodes[node].Alive
                || _nodes[node].Key != key
                || _nodes[node].Generation != _generation
                || IsControlPart(node))
            {
                continue;
            }

            if (first < 0)
            {
                first = node;
                continue;
            }

            lines ??= new System.Text.StringBuilder().Append(LineOf(first));
            lines.Append(", ").Append(LineOf(node));
        }

        return lines?.ToString() ?? "";
    }

    private string LineOf(int node) =>
        _sources[node].File is { } file ? $"{ElementInspection.ShortPath(file)}:{_sources[node].Line}" : "(no line)";
}
