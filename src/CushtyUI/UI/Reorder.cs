namespace CushtyUI;

/// <summary>
/// Moving an item to the slot a drag dropped it in (<see cref="DragState.Slot"/>), or a keyboard step.
/// </summary>
public static class Reorder
{
    /// <summary>
    /// Moves the item at <paramref name="from"/> so it ends up at <paramref name="to"/> (clamped), the others keeping
    /// their order.
    /// </summary>
    public static void Move<T>(Span<T> items, int from, int to)
    {
        to = Math.Clamp(to, 0, items.Length - 1);
        if (from == to)
        {
            return;
        }

        T item = items[from];
        if (from < to)
        {
            items[(from + 1)..(to + 1)].CopyTo(items[from..]);
        }
        else
        {
            items[to..from].CopyTo(items[(to + 1)..]);
        }

        items[to] = item;
    }

    /// <summary>
    /// Moves the item at <paramref name="from"/> so it ends up at <paramref name="to"/> (clamped), the others keeping
    /// their order.
    /// </summary>
    public static void Move<T>(List<T> items, int from, int to)
    {
        to = Math.Clamp(to, 0, items.Count - 1);
        if (from == to)
        {
            return;
        }

        T item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
    }
}
