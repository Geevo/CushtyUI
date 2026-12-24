namespace CushtyUI;

/// <summary>
/// The rows of a <c>Virtualize(rows, edges)</c> list whose rows are not all one height: chat messages, a feed, a log
/// with wrapped lines. Each row is laid out at its own height, measured when it is first realised and taken as
/// <see cref="Estimate"/> until then. The app owns it, like a table's state, and says here when rows come
/// and go (<see cref="Add"/>, <see cref="Insert"/>, <see cref="Remove"/>, <see cref="Reset"/>), so the measured
/// heights stay with their rows.
/// <para>
/// The list holds its place: rows inserted or growing above the view (history loaded at the top, a row above
/// measured for the first time) leave what is in view where it is. With <c>StickToEnd()</c> the list starts at
/// the bottom and, while it is there, follows rows added at the end.
/// </para>
/// </summary>
/// <param name="estimate">A row's height until it is laid out.</param>
/// <param name="capacity">How many rows are expected, to size the first storage; any number of rows can come.</param>
public sealed class ListRows(float estimate, int capacity = 64)
{
    // Heights are kept a block of rows at a time, and only for blocks with a row laid out: a reader of ten million
    // lines or a hex viewer of 268 million rows keeps what it has shown, not a number for every row.
    private const int BlockShift = 10;
    private const int BlockSize = 1 << BlockShift;
    private const int BlockMask = BlockSize - 1;

    private Block?[] _blocks = new Block?[BlocksFor(Math.Max(1, capacity))];
    private double[] _blockSums = [1]; // Fenwick tree over each block's measured difference from the estimate
    private bool _sumsStale = true;

    /// <summary>The height a row is taken to be before it is measured.</summary>
    public float Estimate { get; } = MathF.Max(1, estimate);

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

    /// <summary>
    /// The list is scrolled to within a screen of its last row: time to load more, if there are any. The list's
    /// <c>edges</c> message comes when it changes, and again after rows are added that leave it so (a page too short
    /// to fill the screen), unless the list sticks to its end.
    /// </summary>
    public bool NearEnd { get; internal set; }

    // How many rows there were when the edges message last went.
    internal int ToldCount;

    // The row at the top of the view and how far into it the view starts: kept as rows come and go above it, so
    // the list can put it back where it was.
    internal int AnchorRow = -1;
    internal float AnchorWithin;
    // Rows came in above the view since the list was last laid out: older history, which a scroll on its way to the
    // top stops short of.
    internal bool InsertedAbove;

    // Rows came or went above the anchor since the last layout: the offset is from before that, the anchor isn't.
    internal bool AnchorMoved;

    // The row a ScrollToRow is on its way to, -1 for none: where it is was estimated, and is known once it's measured.
    internal int SeekRow = -1;
    internal bool SeekCentred;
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
    public float TopWithin => WantRow >= 0 ? WantWithin : MathF.Max(0, AnchorWithin);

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
        SeekRow = -1;
    }

    // As ShowAtTop, for a place in the list's padding too: less than nothing into its first row.
    internal void GoTo(int row, float within)
    {
        ShowAtTop(row);
        WantWithin = within;
    }

    /// <summary>
    /// Forgets every row and its height and starts again with <paramref name="count"/> rows (another chat).
    /// </summary>
    public void Reset(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _blocks = new Block?[BlocksFor(Math.Max(1, count))];

        Count = count;
        _sumsStale = true;
        AnchorRow = -1;
        AnchorWithin = 0;
        AtEnd = true;
        NearStart = false;
        NearEnd = false;
        Fresh = true;
        WantRow = -1;
        SeekRow = -1;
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

        if (at == Count)
        {
            // At the end no row moves: there are only more blocks.
            Count += count;
            Grow(BlocksFor(Count));
            _sumsStale = true;
        }
        else
        {
            Move(at, removed: 0, inserted: count);
        }

        if (AnchorRow >= at)
        {
            AnchorRow += count;
            InsertedAbove = true;
            AnchorMoved = true;
        }

        if (SeekRow >= at)
        {
            SeekRow += count;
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

        Move(at, removed: count, inserted: 0);
        if (AnchorRow >= at + count)
        {
            AnchorRow -= count;
            AnchorMoved = true;
        }
        else if (AnchorRow >= at)
        {
            AnchorRow = Math.Min(at, Count - 1);
            AnchorWithin = 0;
            AnchorMoved = true;
        }

        if (SeekRow >= at)
        {
            SeekRow = SeekRow >= at + count ? SeekRow - count : -1;
        }

        Version++;
    }

    /// <summary>Row <paramref name="row"/>'s height: measured, or the estimate until then.</summary>
    public float HeightOf(int row)
    {
        if ((uint)row >= (uint)Count || _blocks[row >> BlockShift] is not { } block)
        {
            return Estimate;
        }

        float height = block.Heights[row & BlockMask];
        return float.IsNaN(height) ? Estimate : height;
    }

    /// <summary>Whether row <paramref name="row"/> has been laid out and measured.</summary>
    public bool IsMeasured(int row) =>
        (uint)row < (uint)Count
        && _blocks[row >> BlockShift] is { } block
        && !float.IsNaN(block.Heights[row & BlockMask]);

    /// <summary>
    /// The height of the rows before <paramref name="row"/>, gaps not counted: a double, as a document of millions of
    /// rows is further down than a float counts whole pixels.
    /// </summary>
    public double TopOf(int row)
    {
        row = Math.Clamp(row, 0, Count);
        int blockIndex = row >> BlockShift;
        double top = (row * (double)Estimate) + BlocksDifference(blockIndex);
        if ((row & BlockMask) != 0 && _blocks[blockIndex] is { } block)
        {
            top += block.DifferenceBefore(row & BlockMask);
        }

        return top;
    }

    /// <summary>All the rows' height, gaps not counted.</summary>
    public double Total => TopOf(Count);

    // Measured at layout; true if the height changed.
    internal bool Measure(int row, float height)
    {
        if ((uint)row >= (uint)Count)
        {
            return false;
        }

        float old = HeightOf(row);
        Block block = BlockOf(row);
        block.Heights[row & BlockMask] = height;
        if (old == height)
        {
            return false;
        }

        AddDifference(row, height - old);
        return true;
    }

    /// <summary>
    /// The row at <paramref name="y"/> (from the top of the first row) with <paramref name="gap"/> between rows: the
    /// last row whose top is at or above it.
    /// </summary>
    public int RowAt(double y, double gap = 0)
    {
        if (Count == 0)
        {
            return 0;
        }

        int low = 0;
        int high = Count - 1;
        while (low < high)
        {
            int mid = (int)(((long)low + high + 1) >>> 1);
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

    private static int BlocksFor(int rows) => (int)(((long)rows + BlockMask) >> BlockShift);

    private void Grow(int blocks)
    {
        if (blocks > _blocks.Length)
        {
            Array.Resize(ref _blocks, Math.Max(blocks, _blocks.Length * 2));
        }
    }

    private Block BlockOf(int row)
    {
        int blockIndex = row >> BlockShift;
        return _blocks[blockIndex] ??= new Block();
    }

    private void AddDifference(int row, float difference)
    {
        int blockIndex = row >> BlockShift;
        Block block = _blocks[blockIndex]!;
        block.Add(row & BlockMask, difference);
        if (_sumsStale)
        {
            return;
        }

        for (int i = blockIndex + 1; i < _blockSums.Length; i += i & -i)
        {
            _blockSums[i] += difference;
        }
    }

    // The measured difference from the estimate of the blocks before blockIndex.
    private double BlocksDifference(int blockIndex)
    {
        if (_sumsStale)
        {
            RebuildSums();
        }

        double sum = 0;
        for (int i = Math.Min(blockIndex, _blockSums.Length - 1); i > 0; i -= i & -i)
        {
            sum += _blockSums[i];
        }

        return sum;
    }

    private void RebuildSums()
    {
        int blocks = BlocksFor(Count);
        if (_blockSums.Length < blocks + 1)
        {
            _blockSums = new double[Math.Max(blocks + 1, _blocks.Length + 1)];
        }
        else
        {
            Array.Clear(_blockSums);
        }

        for (int i = 1; i < _blockSums.Length; i++)
        {
            if (i - 1 < _blocks.Length && _blocks[i - 1] is { } block)
            {
                _blockSums[i] += block.Difference;
            }

            int parent = i + (i & -i);
            if (parent < _blockSums.Length)
            {
                _blockSums[parent] += _blockSums[i];
            }
        }

        _sumsStale = false;
    }

    // Rows from at: removed of them go and inserted new ones come; the measured heights move with their rows.
    private void Move(int at, int removed, int inserted)
    {
        Block?[] old = _blocks;
        int oldCount = Count;
        Count = oldCount - removed + inserted;
        _blocks = new Block?[Math.Max(BlocksFor(Math.Max(1, Count)), old.Length)];
        for (int blockIndex = 0; blockIndex < old.Length; blockIndex++)
        {
            if (old[blockIndex] is not { } block)
            {
                continue;
            }

            int first = blockIndex << BlockShift;
            for (int within = 0; within < BlockSize && first + within < oldCount; within++)
            {
                float height = block.Heights[within];
                int row = first + within;
                if (float.IsNaN(height) || (row >= at && row < at + removed))
                {
                    continue;
                }

                int moved = row < at ? row : row - removed + inserted;
                BlockOf(moved).Heights[moved & BlockMask] = height;
                _blocks[moved >> BlockShift]!.Add(moved & BlockMask, height - Estimate);
            }
        }

        _sumsStale = true;
    }

    // A block of rows' heights, and a Fenwick tree over each one's difference from the estimate.
    private sealed class Block
    {
        public readonly float[] Heights = new float[BlockSize];
        private readonly float[] _sums = new float[BlockSize + 1];

        public Block() => Heights.AsSpan().Fill(float.NaN);

        // The whole block's difference from the estimate.
        public double Difference { get; private set; }

        public void Add(int within, float difference)
        {
            Difference += difference;
            for (int i = within + 1; i <= BlockSize; i += i & -i)
            {
                _sums[i] += difference;
            }
        }

        public float DifferenceBefore(int within)
        {
            float sum = 0;
            for (int i = within; i > 0; i -= i & -i)
            {
                sum += _sums[i];
            }

            return sum;
        }
    }
}
