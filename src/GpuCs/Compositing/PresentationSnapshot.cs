namespace GpuCs.Compositing;

/// <summary>
/// Double-buffered copy of what was last presented (ids, bounds, opacity), written by the render
/// thread and read by the application thread for hit testing. Hit tests therefore match what the
/// user actually sees, including mid-animation, without the app evaluating springs itself.
/// <para>
/// Lock-free (a sequence lock): the render thread never waits for a reader. Publishing bumps
/// <c>_seq</c> to odd, swaps the buffers and bumps it to even; a reader retries if the sequence was odd
/// or changed while it scanned. The render thread only writes into the back buffer after the swap that
/// made it the back buffer, so a reader still scanning it sees the sequence change and retries. (A
/// <see cref="Lock"/> here allocated 120 B on the render thread the first time it had to block on an
/// app-thread hit test, which happened in about one scroll bench in four.)
/// </para>
/// </summary>
public sealed class PresentationSnapshot
{
    public readonly record struct Entry(int Id, RectF Bounds, float Opacity, RectF Clip);

    /// <summary>Presented scroll offset of a scroll container (logical px).</summary>
    public readonly record struct ScrollEntry(int Id, System.Numerics.Vector2 Offset);

    private Entry[] _front = new Entry[64];
    private Entry[] _back = new Entry[64];
    private int _frontCount;
    private ScrollEntry[] _scrollFront = new ScrollEntry[8];
    private ScrollEntry[] _scrollBack = new ScrollEntry[8];
    private int _scrollFrontCount, _scrollBackCount;
    private int _seq;

    private long _frame;
    private long _paceTick;
    private int _wakeRequested;

    /// <summary>Frames presented so far (incremented when a snapshot is published).</summary>
    public long Frame => Volatile.Read(ref _frame);

    /// <summary>
    /// Advances on every present and whenever the render thread answers a wake request while idle (it
    /// had nothing to present). Paced work (one drag flush per frame) waits for this, not for
    /// <see cref="Frame"/>: a flush that changed nothing on screen produces no present, and waiting for
    /// one kept the next flush back forever while the two threads woke each other in a tight loop.
    /// </summary>
    public long PaceTick => Volatile.Read(ref _paceTick);

    /// <summary>
    /// Render thread: presents don't advance <see cref="PaceTick"/>; the render thread calls
    /// <see cref="MarkCaughtUp"/> just before each frame starts instead (frames paced to the compositor's
    /// presentation times), so paced app work lands in the frame about to start, not the one after it.
    /// </summary>
    public bool PaceAtFrameStart { get; set; }

    /// <summary>Render thread: it is idle with nothing to present; paced app work may go ahead.</summary>
    public void MarkCaughtUp() => Interlocked.Increment(ref _paceTick);

    /// <summary>
    /// App thread: asks the render thread to signal the app (PresentationChanged) after its next
    /// present, or at once if it has nothing to present. Used to pace work to one per frame.
    /// </summary>
    public void RequestWake() => Volatile.Write(ref _wakeRequested, 1);

    /// <summary>Render thread: true once per <see cref="RequestWake"/>.</summary>
    public bool TakeWakeRequest() => Volatile.Read(ref _wakeRequested) != 0 && Interlocked.Exchange(ref _wakeRequested, 0) != 0;

    /// <summary>Times a buffer grew to a new high-water mark (render thread; growth accounting).</summary>
    public int Growths { get; private set; }

    internal Span<Entry> BeginWrite(int count)
    {
        if (_back.Length < count)
        {
            _back = new Entry[Math.Max(count, _back.Length * 2)];
            Growths++;
        }
        _scrollBackCount = 0;
        return _back.AsSpan(0, count);
    }

    internal void AddScroll(int id, System.Numerics.Vector2 offset)
    {
        if (_scrollBackCount == _scrollBack.Length)
        {
            Array.Resize(ref _scrollBack, _scrollBack.Length * 2);
            Growths++;
        }
        _scrollBack[_scrollBackCount++] = new ScrollEntry(id, offset);
    }

    internal void EndWrite(int count)
    {
        Interlocked.Increment(ref _seq); // odd: readers retry (full fence)
        (_front, _back) = (_back, _front);
        _frontCount = count;
        (_scrollFront, _scrollBack) = (_scrollBack, _scrollFront);
        _scrollFrontCount = _scrollBackCount;
        Interlocked.Increment(ref _seq); // even again; the fence also keeps the next frame's writes after it
        Volatile.Write(ref _frame, _frame + 1);
        if (!PaceAtFrameStart) Interlocked.Increment(ref _paceTick);
    }

    /// <summary>Presented scroll offset of scroll container <paramref name="id"/>; false if it has not been presented.</summary>
    public bool TryGetScrollOffset(int id, out System.Numerics.Vector2 offset)
    {
        var spin = new SpinWait();
        while (true)
        {
            int seq = BeginRead();
            ScrollEntry[] front = _scrollFront;
            int count = Math.Min(_scrollFrontCount, front.Length);
            bool found = false;
            offset = default;
            for (int i = 0; i < count; i++)
            {
                if (front[i].Id != id) continue;
                offset = front[i].Offset;
                found = true;
                break;
            }
            if (EndRead(seq)) return found;
            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>Presented bounds of visual <paramref name="id"/> (linear scan: for pointer presses, not per frame).</summary>
    public bool TryGetBounds(int id, out RectF bounds)
    {
        bool found = TryGetEntry(id, out Entry entry);
        bounds = entry.Bounds;
        return found;
    }

    /// <summary>
    /// Presented entry of visual <paramref name="id"/>: bounds, clip and opacity target (ancestors included).
    /// False if it wasn't presented (removed, or clipped out entirely). Linear scan.
    /// </summary>
    public bool TryGetEntry(int id, out Entry entry)
    {
        var spin = new SpinWait();
        while (true)
        {
            int seq = BeginRead();
            Entry[] front = _front;
            int count = Math.Min(_frontCount, front.Length);
            bool found = false;
            entry = default;
            for (int i = 0; i < count; i++)
            {
                if (front[i].Id != id) continue;
                entry = front[i];
                found = true;
                break;
            }
            if (EndRead(seq)) return found;
            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>Returns the id of the top-most visible visual under the point, or -1.</summary>
    public int HitTest(float x, float y) => HitTest(x, y, []);

    /// <summary>The top-most visible visual under the point that isn't one of <paramref name="skip"/> (a drag preview), or -1.</summary>
    public int HitTest(float x, float y, ReadOnlySpan<int> skip)
    {
        var spin = new SpinWait();
        while (true)
        {
            int seq = BeginRead();
            Entry[] front = _front;
            int hit = -1;
            for (int i = Math.Min(_frontCount, front.Length) - 1; i >= 0; i--)
            {
                ref readonly Entry e = ref front[i];
                if (e.Opacity > 0.01f && e.Bounds.Contains(x, y) && e.Clip.Contains(x, y) && (skip.IsEmpty || skip.IndexOf(e.Id) < 0)) { hit = e.Id; break; }
            }
            if (EndRead(seq)) return hit;
            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>Waits out a publish in progress and returns the (even) sequence the read starts at.</summary>
    private int BeginRead()
    {
        var spin = new SpinWait();
        int seq;
        while (((seq = Volatile.Read(ref _seq)) & 1) != 0) spin.SpinOnce(sleep1Threshold: -1);
        return seq;
    }

    /// <summary>True if no publish happened since <see cref="BeginRead"/> (the scan saw one consistent buffer).</summary>
    private bool EndRead(int seq)
    {
        Interlocked.MemoryBarrier(); // the scan's loads complete before the sequence is read again
        return Volatile.Read(ref _seq) == seq;
    }
}
