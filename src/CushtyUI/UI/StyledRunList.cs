using System.Collections;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// The coloured stretches of a long text that's edited, for a field's <c>TextColors</c>: runs in order, not
/// overlapping. <see cref="Replace"/> puts new runs where the text changed and moves those after it, at the cost of the
/// runs near the edit however many there are, and the field sees that they changed without comparing them.
/// </summary>
public sealed class StyledRunList : IReadOnlyList<StyledRun>
{
    // The runs, with free room where the last edit was. Those past it are kept as far from their place as every edit
    // since moved them (_moved), so typing moves none of them.
    private StyledRun[] _runs = [];
    private int _roomStart, _roomEnd;
    private int _moved;

    /// <summary>How many runs there are.</summary>
    public int Count => _runs.Length - (_roomEnd - _roomStart);

    /// <summary>A number that changes when the runs do.</summary>
    internal int Version { get; private set; }

    /// <summary>The run at this place, from the start of the text.</summary>
    public StyledRun this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            if (index < _roomStart)
            {
                return _runs[index];
            }

            return Shifted(_runs[index + (_roomEnd - _roomStart)], _moved);
        }
    }

    /// <summary>The first run starting at or after a character of the text; <see cref="Count"/> for none.</summary>
    public int FirstFrom(int character)
    {
        int low = 0;
        int high = Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (this[middle].Start < character)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>
    /// Puts <paramref name="runs"/> in place of the runs from index <paramref name="first"/> up to
    /// <paramref name="end"/>, and moves those after them by <paramref name="moved"/> characters, as the text after an
    /// edit moved (<see cref="TextChange.Moved"/>).
    /// </summary>
    public void Replace(int first, int end, ReadOnlySpan<StyledRun> runs, int moved = 0)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)end, (uint)Count, nameof(end));
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)first, (uint)end, nameof(first));
        MoveRoom(first);
        _roomEnd += end - first;
        if (_roomEnd - _roomStart < runs.Length)
        {
            Grow(runs.Length);
        }

        runs.CopyTo(_runs.AsSpan(_roomStart));
        _roomStart += runs.Length;
        _moved += moved;
        Version++;
    }

    /// <summary>
    /// Makes room for <paramref name="total"/> runs at once, so a long file's, added a few thousand at a time, aren't
    /// moved to a larger array again and again.
    /// </summary>
    public void Reserve(int total)
    {
        if (total > _runs.Length)
        {
            Grow(total - Count);
        }
    }

    /// <summary>Takes every run out.</summary>
    public void Clear()
    {
        _roomStart = 0;
        _roomEnd = _runs.Length;
        _moved = 0;
        Version++;
    }

    /// <inheritdoc/>
    public IEnumerator<StyledRun> GetEnumerator()
    {
        for (int run = 0; run < Count; run++)
        {
            yield return this[run];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static StyledRun Shifted(StyledRun run, int by) => run with { Start = run.Start + by };

    // The free room goes where the next runs are put: the runs it passes change sides.
    private void MoveRoom(int to)
    {
        while (_roomStart > to)
        {
            _runs[--_roomEnd] = Shifted(_runs[--_roomStart], -_moved);
        }

        while (_roomStart < to)
        {
            _runs[_roomStart++] = Shifted(_runs[_roomEnd++], _moved);
        }
    }

    private void Grow(int needed)
    {
        int count = Count + needed;
        var grown = new StyledRun[count + Math.Max(16, count / 16)];
        int after = _runs.Length - _roomEnd;
        Array.Copy(_runs, grown, _roomStart);
        Array.Copy(_runs, _roomEnd, grown, grown.Length - after, after);
        _roomEnd = grown.Length - after;
        _runs = grown;
    }
}
