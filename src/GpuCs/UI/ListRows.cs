namespace GpuCs.UI;

/// <summary>
/// The rows of a <c>Virtualize(rows, edges)</c> list whose rows are not all one height: chat messages, a feed, a log
/// with wrapped lines. Each row is laid out at its own height, measured when it is first realised and taken as
/// <see cref="Estimate"/> until then. The app owns it, like a <see cref="TableState"/>, and says here when rows come
/// and go (<see cref="Add"/>, <see cref="Insert"/>, <see cref="Remove"/>, <see cref="Reset"/>), so the measured
/// heights stay with their rows.
/// <para>
/// The list holds its place: rows inserted or growing above the view (history loaded at the top, a row above
/// measured for the first time) leave what is in view where it is. With <c>StickToEnd()</c> the list starts at
/// the bottom and, while it is there, follows rows added at the end.
/// </para>
/// </summary>
public sealed class ListRows
{
    private float[] _heights;   // measured heights; NaN until measured
    private float[] _sums;      // Fenwick tree over each row's height (measured or the estimate)

    /// <summary>Rows taken as <paramref name="estimate"/> logical px tall until each is measured.</summary>
    public ListRows(float estimate, int capacity = 64)
    {
        Estimate = MathF.Max(1, estimate);
        _heights = new float[Math.Max(4, capacity)];
        _sums = new float[_heights.Length + 1];
    }

    /// <summary>The height a row is taken to be before it is measured.</summary>
    public float Estimate { get; }

    /// <summary>The number of rows.</summary>
    public int Count { get; private set; }

    /// <summary>Changes whenever rows come or go.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// The list is scrolled to its end (within a pixel or two) as last presented. A chat shows "jump to latest"
    /// while this is false. The list's <c>edges</c> message comes when it changes.
    /// </summary>
    public bool AtEnd { get; internal set; } = true;

    /// <summary>
    /// The list is scrolled to within a screen of its first row: time to load older rows, if there are any. The
    /// list's <c>edges</c> message comes when it changes.
    /// </summary>
    public bool NearStart { get; internal set; }

    // The row at the top of the view and how far into it the view starts: kept as rows come and go above it, so
    // the list can put it back where it was.
    internal int AnchorRow = -1;
    internal float AnchorWithin;
    // Set until the list is first laid out: then it starts at its end if it sticks to its end.
    internal bool Fresh = true;
    // ShowAtTop's row and how far into it, until the list is next laid out; -1 for none.
    internal int WantRow = -1;
    internal float WantWithin;

    /// <summary>
    /// The row at the top of the view, as last presented or as <see cref="ShowAtTop"/> asked: a reader's "Line 1,234".
    /// Read it in render; the list's <c>moved</c> message comes when it changes.
    /// </summary>
    public int TopRow => WantRow >= 0 ? WantRow : Math.Max(0, AnchorRow);

    /// <summary>How far into <see cref="TopRow"/> the view starts, in logical px.</summary>
    public float TopWithin => WantRow >= 0 ? WantWithin : AnchorWithin;

    /// <summary>
    /// Puts <paramref name="row"/> at the top of the view, <paramref name="within"/> px into it, when the list is next
    /// laid out: go to a line with three of context above it by asking for the line three before. Near the end the
    /// list stops at its end, as a scroller does. Call it from a command.
    /// </summary>
    public void ShowAtTop(int row, float within = 0)
    {
        WantRow = Math.Max(0, row);
        WantWithin = MathF.Max(0, within);
        AtEnd = false;
    }

    /// <summary>
    /// Forgets every row and its height and starts again with <paramref name="count"/> rows (another chat).
    /// </summary>
    public void Reset(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        EnsureCapacity(count);
        Count = count;
        _heights.AsSpan(0, count).Fill(float.NaN);
        Rebuild();
        AnchorRow = -1;
        AnchorWithin = 0;
        AtEnd = true;
        NearStart = false;
        Fresh = true;
        WantRow = -1;
        Version++;
    }

    /// <summary>Adds <paramref name="count"/> rows at the end (new messages).</summary>
    public void Add(int count = 1) => Insert(Count, count);

    /// <summary>
    /// Inserts <paramref name="count"/> rows before row <paramref name="at"/> (0: older history at the top).
    /// </summary>
    public void Insert(int at, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if ((uint)at > (uint)Count)
        {
            throw new ArgumentOutOfRangeException(nameof(at));
        }

        if (count == 0)
        {
            return;
        }

        bool grew = EnsureCapacity(Count + count);
        Array.Copy(_heights, at, _heights, at + count, Count - at);
        _heights.AsSpan(at, count).Fill(float.NaN);
        Count += count;
        if (at == Count - count && !grew)
        {
            AddSums(at, count); // at the end: no row moves
        }
        else
        {
            Rebuild();
        }

        if (AnchorRow >= at)
        {
            AnchorRow += count;
        }

        Version++;
    }

    /// <summary>Removes <paramref name="count"/> rows from row <paramref name="at"/>.</summary>
    public void Remove(int at, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if ((uint)at > (uint)Count || count > Count - at)
        {
            throw new ArgumentOutOfRangeException(nameof(at));
        }

        if (count == 0)
        {
            return;
        }

        Array.Copy(_heights, at + count, _heights, at, Count - at - count);
        Count -= count;
        Rebuild();
        if (AnchorRow >= at + count)
        {
            AnchorRow -= count;
        }
        else if (AnchorRow >= at)
        {
            AnchorRow = Math.Min(at, Count - 1);
            AnchorWithin = 0;
        }

        Version++;
    }

    /// <summary>Row <paramref name="row"/>'s height: measured, or the estimate until then.</summary>
    public float HeightOf(int row) => (uint)row < (uint)Count && !float.IsNaN(_heights[row]) ? _heights[row] : Estimate;

    /// <summary>Whether row <paramref name="row"/> has been laid out and measured.</summary>
    public bool IsMeasured(int row) => (uint)row < (uint)Count && !float.IsNaN(_heights[row]);

    /// <summary>The height of the rows before <paramref name="row"/>, gaps not counted.</summary>
    public float TopOf(int row)
    {
        float sum = 0;
        for (int i = Math.Clamp(row, 0, Count); i > 0; i -= i & -i)
        {
            sum += _sums[i];
        }

        return sum;
    }

    /// <summary>All the rows' height, gaps not counted.</summary>
    public float Total => TopOf(Count);

    // Measured at layout; true if the height changed.
    internal bool Measure(int row, float height)
    {
        if ((uint)row >= (uint)Count)
        {
            return false;
        }

        float old = HeightOf(row);
        _heights[row] = height;
        if (old == height)
        {
            return false;
        }

        float delta = height - old;
        for (int i = row + 1; i <= Count; i += i & -i)
        {
            _sums[i] += delta;
        }

        return true;
    }

    /// <summary>
    /// The row at <paramref name="y"/> (from the top of the first row) with <paramref name="gap"/> between rows: the
    /// last row whose top is at or above it.
    /// </summary>
    public int RowAt(float y, float gap = 0)
    {
        if (Count == 0)
        {
            return 0;
        }

        if (gap == 0)
        {
            // Fenwick descent: the most rows whose heights add up to no more than y.
            int position = 0;
            float rest = y;
            for (int step = HighestBit(Count); step > 0; step >>= 1)
            {
                int next = position + step;
                if (next <= Count && _sums[next] <= rest)
                {
                    position = next;
                    rest -= _sums[next];
                }
            }

            return Math.Min(position, Count - 1);
        }

        int low = 0;
        int high = Count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) >>> 1;
            if (TopOf(mid) + (mid * gap) <= y)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return low;
    }

    private static int HighestBit(int count)
    {
        int bit = 1;
        while (bit * 2 <= count)
        {
            bit *= 2;
        }

        return bit;
    }

    // True if it grew: the sums are new and must be built again.
    private bool EnsureCapacity(int count)
    {
        if (count <= _heights.Length)
        {
            return false;
        }

        int size = Math.Max(count, _heights.Length * 2);
        Array.Resize(ref _heights, size);
        _sums = new float[size + 1];
        return true;
    }

    private void AddSums(int from, int count)
    {
        // New rows at the end: each Fenwick node covering them gets its range again.
        for (int i = from + 1; i <= from + count; i++)
        {
            float sum = 0;
            int low = i - (i & -i);
            for (int j = low; j < i; j++)
            {
                sum += HeightOf(j);
            }

            _sums[i] = sum;
        }
    }

    private void Rebuild()
    {
        _sums.AsSpan(0, Count + 1).Clear();
        for (int i = 1; i <= Count; i++)
        {
            _sums[i] += HeightOf(i - 1);
            int parent = i + (i & -i);
            if (parent <= Count)
            {
                _sums[parent] += _sums[i];
            }
        }
    }
}
