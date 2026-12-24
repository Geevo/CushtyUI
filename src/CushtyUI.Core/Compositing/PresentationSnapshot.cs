namespace CushtyUI.Compositing;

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
internal sealed class PresentationSnapshot
{
    /// <summary>
    /// A presented visual. <see cref="Bounds"/> is where layout and scrolling put it; with a <see cref="Transform"/>
    /// (index into the snapshot's transforms, 0 = none) it is drawn through that transform, and <see cref="Clip"/> is
    /// in the same untransformed space. The pointer goes through one with <see cref="NoHit"/> to what is under it.
    /// </summary>
    public readonly record struct Entry(
        int Id, RectF Bounds, float Opacity, RectF Clip, int Transform = 0, bool NoHit = false);

    /// <summary>
    /// A presented transform: window to the visuals' own space and back, and the window clip outside it.
    /// </summary>
    public readonly record struct TransformEntry(
        System.Numerics.Matrix3x2 ToLocal, System.Numerics.Matrix3x2 ToScreen, RectF ScreenClip);

    /// <summary>Presented scroll offset of a scroll container (logical px).</summary>
    public readonly record struct ScrollEntry(int Id, System.Numerics.Vector2 Offset);

    private Entry[] _front = new Entry[64];
    private Entry[] _back = new Entry[64];
    private int _frontCount;
    private ScrollEntry[] _scrollFront = new ScrollEntry[8];
    private ScrollEntry[] _scrollBack = new ScrollEntry[8];
    private int _scrollFrontCount, _scrollBackCount;
    private TransformEntry[] _transformFront = new TransformEntry[8];
    private TransformEntry[] _transformBack = new TransformEntry[8];
    private int _transformBackCount;
    private int _seq;

    private long _frame;
    private long _paceTick;
    private int _wakeRequested;
    private int _frameWakeRequested;
    private long _frameWakeAfter;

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
    public bool TakeWakeRequest() =>
        Volatile.Read(ref _wakeRequested) != 0 && Interlocked.Exchange(ref _wakeRequested, 0) != 0;

    /// <summary>
    /// App thread: asks the render thread to signal the app (PresentationChanged) once the commands sent before
    /// <paramref name="sent"/>, a place in the queue, are taken into a frame: a page rendering every frame renders the
    /// next then. Answered at the frame's start, as <see cref="RequestWake"/> is, the next render was made while the
    /// render thread waited for its image and taken into the same frame, two renders a frame and one shown.
    /// </summary>
    public void RequestFrameWake(long sent)
    {
        Volatile.Write(ref _frameWakeAfter, sent);
        Volatile.Write(ref _frameWakeRequested, 1);
    }

    /// <summary>
    /// Render thread: true once per <see cref="RequestFrameWake"/>, once the commands sent before it are taken
    /// (<paramref name="taken"/>, how far it has read the queue).
    /// </summary>
    public bool TakeFrameWake(long taken = long.MaxValue) =>
        FrameWakeDue(taken) && Interlocked.Exchange(ref _frameWakeRequested, 0) != 0;

    /// <summary>Render thread: whether <see cref="TakeFrameWake"/> would answer now, without answering.</summary>
    public bool FrameWakeDue(long taken) =>
        Volatile.Read(ref _frameWakeRequested) != 0 && taken >= Volatile.Read(ref _frameWakeAfter);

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
        _transformBackCount = 1;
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

    /// <summary>Adds a transform for this write; returns its index (from 1).</summary>
    internal int AddTransform(in TransformEntry transform)
    {
        if (_transformBackCount == _transformBack.Length)
        {
            Array.Resize(ref _transformBack, _transformBack.Length * 2);
            Growths++;
        }

        _transformBack[_transformBackCount] = transform;
        return _transformBackCount++;
    }

    internal void EndWrite(int count)
    {
        Interlocked.Increment(ref _seq); // odd: readers retry (full fence)
        (_front, _back) = (_back, _front);
        _frontCount = count;
        (_scrollFront, _scrollBack) = (_scrollBack, _scrollFront);
        _scrollFrontCount = _scrollBackCount;
        (_transformFront, _transformBack) = (_transformBack, _transformFront);
        Interlocked.Increment(ref _seq); // even again; the fence also keeps the next frame's writes after it
        Volatile.Write(ref _frame, _frame + 1);
        if (!PaceAtFrameStart)
        {
            Interlocked.Increment(ref _paceTick);
        }
    }

    /// <summary>
    /// Presented scroll offset of scroll container <paramref name="id"/>; false if it has not been presented.
    /// </summary>
    public bool TryGetScrollOffset(int id, out System.Numerics.Vector2 offset)
    {
        var spin = new SpinWait();
        while (true)
        {
            int sequence = BeginRead();
            ScrollEntry[] front = _scrollFront;
            int count = Math.Min(_scrollFrontCount, front.Length);
            bool found = false;
            offset = default;
            for (int i = 0; i < count; i++)
            {
                if (front[i].Id != id)
                {
                    continue;
                }

                offset = front[i].Offset;
                found = true;
                break;
            }

            if (EndRead(sequence))
            {
                return found;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>
    /// Maps a window point into the space visual <paramref name="id"/>'s <see cref="Entry.Bounds"/> are in (through its
    /// transforms, if any): what pointer handling compares with those bounds. False (and the point unchanged) if it
    /// wasn't presented.
    /// </summary>
    public bool TryMapToLocal(int id, float x, float y, out System.Numerics.Vector2 local)
    {
        bool found = TryGetToLocal(id, out System.Numerics.Matrix3x2 toLocal);
        local = System.Numerics.Vector2.Transform(new System.Numerics.Vector2(x, y), toLocal);
        return found;
    }

    /// <summary>
    /// The window-to-local mapping of <see cref="TryMapToLocal"/> as a matrix (identity without a transform).
    /// </summary>
    public bool TryGetToLocal(int id, out System.Numerics.Matrix3x2 toLocal)
    {
        var spin = new SpinWait();
        while (true)
        {
            int sequence = BeginRead();
            Entry[] front = _front;
            TransformEntry[] transforms = _transformFront;
            int count = Math.Min(_frontCount, front.Length);
            bool found = false;
            toLocal = System.Numerics.Matrix3x2.Identity;
            for (int i = 0; i < count; i++)
            {
                if (front[i].Id != id)
                {
                    continue;
                }

                int transform = front[i].Transform;
                if (transform > 0 && transform < transforms.Length)
                {
                    toLocal = transforms[transform].ToLocal;
                }

                found = true;
                break;
            }

            if (EndRead(sequence))
            {
                return found;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>
    /// Window-space bounding box of visual <paramref name="id"/> as drawn (its bounds through its transforms), clipped.
    /// False if it wasn't presented.
    /// </summary>
    public bool TryGetScreenBounds(int id, out RectF bounds)
    {
        var spin = new SpinWait();
        while (true)
        {
            int sequence = BeginRead();
            Entry[] front = _front;
            TransformEntry[] transforms = _transformFront;
            int count = Math.Min(_frontCount, front.Length);
            bool found = false;
            bounds = default;
            for (int i = 0; i < count; i++)
            {
                ref readonly Entry entry = ref front[i];
                if (entry.Id != id)
                {
                    continue;
                }

                RectF visible = entry.Bounds.Intersect(entry.Clip);
                if (entry.Transform > 0 && entry.Transform < transforms.Length)
                {
                    ref readonly TransformEntry transform = ref transforms[entry.Transform];
                    visible = TransformBounds(transform.ToScreen, visible).Intersect(transform.ScreenClip);
                }

                bounds = visible;
                found = true;
                break;
            }

            if (EndRead(sequence))
            {
                return found;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    internal static RectF TransformBounds(in System.Numerics.Matrix3x2 matrix, RectF rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return default;
        }

        var topLeft = System.Numerics.Vector2.Transform(new(rect.X, rect.Y), matrix);
        var topRight = System.Numerics.Vector2.Transform(new(rect.Right, rect.Y), matrix);
        var bottomLeft = System.Numerics.Vector2.Transform(new(rect.X, rect.Bottom), matrix);
        var bottomRight = System.Numerics.Vector2.Transform(new(rect.Right, rect.Bottom), matrix);
        var min = System.Numerics.Vector2.Min(
            System.Numerics.Vector2.Min(topLeft, topRight), System.Numerics.Vector2.Min(bottomLeft, bottomRight));
        var max = System.Numerics.Vector2.Max(
            System.Numerics.Vector2.Max(topLeft, topRight), System.Numerics.Vector2.Max(bottomLeft, bottomRight));

        return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    /// <summary>
    /// Presented bounds of visual <paramref name="id"/> (linear scan: for pointer presses, not per frame).
    /// </summary>
    public bool TryGetBounds(int id, out RectF bounds)
    {
        bool found = TryGetEntry(id, out Entry entry);
        bounds = entry.Bounds;
        return found;
    }

    /// <summary>
    /// Every presented entry, copied into <paramref name="into"/> (grown when too small, so allocating only then);
    /// returns how many. One pass for a reader that wants many visuals' entries, where <see cref="TryGetEntry"/> scans
    /// the list for each.
    /// </summary>
    public int CopyEntries(ref Entry[] into)
    {
        var spin = new SpinWait();
        while (true)
        {
            int sequence = BeginRead();
            Entry[] front = _front;
            int count = Math.Min(_frontCount, front.Length);
            if (into.Length < count)
            {
                into = new Entry[Math.Max(count, into.Length * 2)];
            }

            Array.Copy(front, into, count);
            if (EndRead(sequence))
            {
                return count;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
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
            int sequence = BeginRead();
            Entry[] front = _front;
            int count = Math.Min(_frontCount, front.Length);
            bool found = false;
            entry = default;
            for (int i = 0; i < count; i++)
            {
                if (front[i].Id != id)
                {
                    continue;
                }

                entry = front[i];
                found = true;
                break;
            }

            if (EndRead(sequence))
            {
                return found;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>Returns the id of the top-most visible visual under the point that takes the pointer, or -1.</summary>
    public int HitTest(float x, float y) => HitTest(x, y, []);

    /// <summary>
    /// The top-most visible visual under the point that isn't one of <paramref name="skip"/> (a drag preview), or -1.
    /// </summary>
    public int HitTest(float x, float y, ReadOnlySpan<int> skip)
    {
        var spin = new SpinWait();
        while (true)
        {
            int sequence = BeginRead();
            Entry[] front = _front;
            TransformEntry[] transforms = _transformFront;
            int hit = -1;
            for (int i = Math.Min(_frontCount, front.Length) - 1; i >= 0; i--)
            {
                ref readonly Entry entry = ref front[i];
                if (entry.NoHit || entry.Opacity <= 0.01f || (!skip.IsEmpty && skip.IndexOf(entry.Id) >= 0))
                {
                    continue;
                }

                float lx = x, ly = y;
                if (entry.Transform > 0)
                {
                    // Drawn through a transform: the point is mapped back into the visual's own space.
                    if (entry.Transform >= transforms.Length)
                    {
                        continue; // torn read; EndRead retries
                    }

                    ref readonly TransformEntry transform = ref transforms[entry.Transform];
                    if (!transform.ScreenClip.Contains(x, y))
                    {
                        continue;
                    }

                    var point = System.Numerics.Vector2.Transform(new System.Numerics.Vector2(x, y), transform.ToLocal);
                    lx = point.X;
                    ly = point.Y;
                }

                if (entry.Bounds.Contains(lx, ly) && entry.Clip.Contains(lx, ly))
                {
                    hit = entry.Id;
                    break;
                }
            }

            if (EndRead(sequence))
            {
                return hit;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }
    }

    /// <summary>Waits out a publish in progress and returns the (even) sequence the read starts at.</summary>
    private int BeginRead()
    {
        var spin = new SpinWait();
        int sequence;
        while (((sequence = Volatile.Read(ref _seq)) & 1) != 0)
        {
            spin.SpinOnce(sleep1Threshold: -1);
        }

        return sequence;
    }

    /// <summary>
    /// True if no publish happened since <see cref="BeginRead"/> (the scan saw one consistent buffer).
    /// </summary>
    private bool EndRead(int sequence)
    {
        Interlocked.MemoryBarrier(); // the scan's loads complete before the sequence is read again
        return Volatile.Read(ref _seq) == sequence;
    }
}
