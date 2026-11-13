namespace GpuCs.Compositing;

/// <summary>
/// Double-buffered copy of what was last presented (ids, bounds, opacity), written by the render
/// thread and read by the application thread for hit testing. Hit tests therefore match what the
/// user actually sees, including mid-animation, without the app evaluating springs itself.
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
    private readonly Lock _lock = new();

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
        lock (_lock)
        {
            (_front, _back) = (_back, _front);
            _frontCount = count;
            (_scrollFront, _scrollBack) = (_scrollBack, _scrollFront);
            _scrollFrontCount = _scrollBackCount;
        }
        Volatile.Write(ref _frame, _frame + 1);
        Interlocked.Increment(ref _paceTick);
    }

    /// <summary>Presented scroll offset of scroll container <paramref name="id"/>; false if it has not been presented.</summary>
    public bool TryGetScrollOffset(int id, out System.Numerics.Vector2 offset)
    {
        lock (_lock)
        {
            for (int i = 0; i < _scrollFrontCount; i++)
            {
                if (_scrollFront[i].Id != id) continue;
                offset = _scrollFront[i].Offset;
                return true;
            }
        }
        offset = default;
        return false;
    }

    /// <summary>Presented bounds of visual <paramref name="id"/> (linear scan: for pointer presses, not per frame).</summary>
    public bool TryGetBounds(int id, out RectF bounds)
    {
        lock (_lock)
        {
            for (int i = 0; i < _frontCount; i++)
            {
                if (_front[i].Id != id) continue;
                bounds = _front[i].Bounds;
                return true;
            }
        }
        bounds = default;
        return false;
    }

    /// <summary>Returns the id of the top-most visible visual under the point, or -1.</summary>
    public int HitTest(float x, float y)
    {
        lock (_lock)
        {
            for (int i = _frontCount - 1; i >= 0; i--)
            {
                ref readonly Entry e = ref _front[i];
                if (e.Opacity > 0.01f && e.Bounds.Contains(x, y) && e.Clip.Contains(x, y)) return e.Id;
            }
            return -1;
        }
    }
}
