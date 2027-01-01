namespace CushtyUI.Compositing;

/// <summary>
/// Bounded single-producer / single-consumer ring of <see cref="CompositorCommand"/>s plus a wake-up
/// signal for the consumer. Allocation-free after construction. The producer (application thread)
/// blocks briefly if the ring is full, which applies back-pressure instead of growing without bound.
/// <para>
/// Commands are grouped into batches by <see cref="Commit"/>. The consumer normally sees only committed
/// commands, so a frame never shows half a batch (for example half a glyph run). When a batch is larger
/// than the ring, the blocked producer lets the consumer drain uncommitted commands to make room;
/// <see cref="InsideBatch"/> then tells the consumer not to present until the batch is committed.
/// </para>
/// </summary>
internal sealed class CommandQueue : IDisposable
{
    private CompositorCommand[] _ring;
    private int _mask;
    private readonly bool _growable;
    private long _head; // next slot to read (consumer-owned)
    private long _tail; // next slot to write (producer-owned)
    private long _committed; // end of the last committed batch (written by the producer)
    // Set when the producer blocks on a full ring mid-batch; cleared by the batch's Commit. While set,
    // the consumer may drain uncommitted commands (sticky, so it keeps draining instead of ping-ponging
    // with the producer one slot at a time).
    private volatile bool _overflowing;
    private readonly AutoResetEvent _signal = new(false);

    // The glyphs that came with the commands in the ring, in a ring of their own, each run in one or two pieces.
    private PlacedGlyph[] _glyphs;
    private long _glyphHead; // first glyph still to be read, or being read (consumer-owned)
    private long _glyphTail; // where the next glyph goes (producer-owned)
    private long _glyphsTaken; // end of the glyphs of the commands taken so far (the consumer's alone)

    /// <summary>A ring with room for this many commands.</summary>
    /// <param name="growable">
    /// For a host where one thread both produces and consumes (headless): a full ring doubles instead of
    /// waiting for a consumer that can never run. Never set this with two threads.
    /// </param>
    public CommandQueue(int capacityPowerOfTwo = 8192, bool growable = false)
    {
        _growable = growable;
        if (capacityPowerOfTwo <= 0 || (capacityPowerOfTwo & (capacityPowerOfTwo - 1)) != 0)
        {
            throw new ArgumentException("Capacity must be a power of two.", nameof(capacityPowerOfTwo));
        }

        _ring = new CompositorCommand[capacityPowerOfTwo];
        _mask = capacityPowerOfTwo - 1;
        _glyphs = new PlacedGlyph[capacityPowerOfTwo * 2];
    }

    public SurfaceUpdates? SurfaceUpdates { get; set; }

    /// <summary>
    /// Called by the producer as a ring is full, for a host where one thread both produces and consumes: it takes
    /// what waits, as no other thread will make the room. Null where the consumer is a thread of its own.
    /// </summary>
    public Action? Full { get; set; }

    public int Capacity => _ring.Length;

    /// <summary>The pictures asked for with <see cref="CommandKind.TakePicture"/>, waiting for their frame.</summary>
    public PictureRequests Pictures { get; } = new();

    public int Count => (int)(Volatile.Read(ref _tail) - Volatile.Read(ref _head));

    /// <summary>Commands sent so far, committed or not: a position a reader's <see cref="Taken"/> reaches.</summary>
    public long Sent => Volatile.Read(ref _tail);

    /// <summary>Commands taken so far by the reader: what was sent before this position is in what it draws.</summary>
    public long Taken => Volatile.Read(ref _head);

    /// <summary>Producer only. Waits (spinning, then yielding) while the ring is full.</summary>
    public void Enqueue(in CompositorCommand command)
    {
        Next() = command;
        Publish();
    }

    /// <summary>
    /// Producer only. Where the next command goes, waiting as <see cref="Enqueue"/> does: it's written there, all of
    /// it, and sent by <see cref="Publish"/>. A page of text is thousands of commands, and changing one before it was
    /// copied in cost more than the copy.
    /// </summary>
    public ref CompositorCommand Next()
    {
        long tail = _tail;
        if (_growable && tail - _head >= _ring.Length)
        {
            Grow();
        }

        if (tail - Volatile.Read(ref _head) >= _ring.Length)
        {
            WaitUntilRead(ref _head, tail + 1 - _ring.Length);
        }

        return ref _ring[tail & _mask];
    }

    private void WaitUntilRead(ref long head, long position)
    {
        _overflowing = true; // let the consumer drain past the last commit until Commit
        Full?.Invoke();
        _signal.Set();       // make sure the consumer is draining
        var spin = new SpinWait();
        while (Volatile.Read(ref head) < position)
        {
            spin.SpinOnce();
        }
    }

    /// <summary>Producer only. The command written at <see cref="Next"/> is one of those sent.</summary>
    public void Publish() => Volatile.Write(ref _tail, _tail + 1);

    /// <summary>
    /// Producer only. Sends the next <paramref name="glyphs"/> of the run <paramref name="visual"/> is being sent,
    /// waiting as <see cref="Enqueue"/> does: one command, or two where they go round the end of the ring.
    /// </summary>
    public void EnqueueGlyphs(int visual, ReadOnlySpan<PlacedGlyph> glyphs, long inputTimestamp = 0)
    {
        while (_growable && _glyphTail + glyphs.Length - _glyphHead > _glyphs.Length)
        {
            GrowGlyphs();
        }

        while (glyphs.Length > 0)
        {
            int start = (int)(_glyphTail & (_glyphs.Length - 1));
            int count = Math.Min(glyphs.Length, _glyphs.Length - start);
            long end = _glyphTail + count;
            if (end - Volatile.Read(ref _glyphHead) > _glyphs.Length)
            {
                WaitUntilRead(ref _glyphHead, end - _glyphs.Length);
            }

            glyphs[..count].CopyTo(_glyphs.AsSpan(start));
            _glyphTail = end;
            Next() = new CompositorCommand
            {
                Kind = CommandKind.TextGlyphs,
                VisualId = visual,
                Value = new(count, 0, 0, 0),
                InputTimestamp = inputTimestamp,
            };
            Publish();
            glyphs = glyphs[count..];
        }
    }

    private void GrowGlyphs()
    {
        var bigger = new PlacedGlyph[_glyphs.Length * 2];
        for (long i = _glyphHead; i < _glyphTail; i++)
        {
            bigger[i & (bigger.Length - 1)] = _glyphs[i & (_glyphs.Length - 1)];
        }

        _glyphs = bigger;
    }

    private void Grow()
    {
        var bigger = new CompositorCommand[_ring.Length * 2];
        int biggerMask = bigger.Length - 1;
        for (long i = _head; i < _tail; i++)
        {
            bigger[i & biggerMask] = _ring[i & _mask];
        }

        _ring = bigger;
        _mask = biggerMask;
    }

    /// <summary>Producer only. Publishes a batch: wakes the consumer if it is idle.</summary>
    public void Commit()
    {
        Volatile.Write(ref _committed, _tail);
        _overflowing = false; // after publishing _committed, so a consumer that sees false sees the new limit
        _signal.Set();
    }

    /// <summary>Producer only: commands were sent since the last <see cref="Commit"/>.</summary>
    public bool HasUncommitted => _tail != _committed;

    /// <summary>
    /// Consumer only. True unless the consumer stands exactly on a commit point, the only state that is
    /// safe to present. Either it applied commands of a batch that was not committed yet (only possible
    /// under back-pressure), or more batches were committed since it stopped draining; in both cases it
    /// may be part-way through a batch, so it should drain again before presenting. (Comparing with
    /// <c>&gt;</c> instead would miss a batch committed between the drain and this check.)
    /// </summary>
    public bool InsideBatch => _head != Volatile.Read(ref _committed);

    // Consumer-owned: the last commit position a bounded drain was given as its limit.
    private long _drainCommit;

    /// <summary>
    /// Consumer only. Where a drain started now may stop: the last commit point, or the current tail
    /// while the producer is blocked on a full ring mid-batch (unless <paramref name="committedOnly"/>).
    /// A drain must stop at a limit taken once, at its start. Re-reading the commit point per command
    /// (as <see cref="TryDequeue(out CompositorCommand, bool)"/> does) chases a producer that commits
    /// faster than the consumer applies, and then the consumer never gets to present.
    /// </summary>
    public long DrainLimit(bool committedOnly = false)
    {
        if (_overflowing && !committedOnly)
        {
            return Volatile.Read(ref _tail);
        }

        return _drainCommit = Volatile.Read(ref _committed);
    }

    /// <summary>
    /// Consumer only. Takes the next command before <paramref name="limit"/> (from <see cref="DrainLimit"/>).
    /// </summary>
    public bool TryDequeue(long limit, out CompositorCommand command)
    {
        // The glyphs of the command before have been read: their place is free.
        if (_glyphHead != _glyphsTaken)
        {
            Volatile.Write(ref _glyphHead, _glyphsTaken);
        }

        long head = _head;
        if (head >= limit)
        {
            command = default;
            return false;
        }

        command = _ring[head & _mask];
        if (command.Kind == CommandKind.TextGlyphs)
        {
            _glyphsTaken += (int)command.Value.X;
        }

        Volatile.Write(ref _head, head + 1);
        return true;
    }

    /// <summary>
    /// Consumer only. The glyphs that came with the command just taken, to be read before the next is; none for one of
    /// another kind.
    /// </summary>
    public ReadOnlySpan<PlacedGlyph> GlyphsOf(in CompositorCommand command)
    {
        if (command.Kind != CommandKind.TextGlyphs)
        {
            return default;
        }

        int count = (int)command.Value.X;
        return _glyphs.AsSpan((int)((_glyphsTaken - count) & (_glyphs.Length - 1)), count);
    }

    /// <summary>
    /// Consumer only. Whether a command of <paramref name="kind"/> waits before <paramref name="limit"/> (from
    /// <see cref="DrainLimit"/>), without taking any.
    /// </summary>
    public bool Holds(CommandKind kind, long limit)
    {
        for (long position = _head; position < limit; position++)
        {
            if (_ring[position & _mask].Kind == kind)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Consumer only. True if the consumer stands on a commit point: safe to present. Unlike
    /// <see cref="InsideBatch"/>, any commit point counts, not only the latest; batches committed
    /// since the drain began wait for the next frame instead of holding this one back.
    /// </summary>
    public bool AtCommitPoint => _head == _drainCommit || _head == Volatile.Read(ref _committed);

    /// <summary>
    /// Consumer only. Returns committed commands; also uncommitted ones while the producer is blocked on a
    /// full ring during the current batch, unless <paramref name="committedOnly"/> is set.
    /// </summary>
    public bool TryDequeue(out CompositorCommand command, bool committedOnly = false)
    {
        long limit = _overflowing && !committedOnly ? Volatile.Read(ref _tail) : Volatile.Read(ref _committed);
        return TryDequeue(limit, out command);
    }

    /// <summary>Set by a commit or <see cref="Wake"/>: what the consumer waits for, where it waits by itself.</summary>
    public WaitHandle Work => _signal;

    /// <summary>Consumer only. Blocks until a commit (or <see cref="Wake"/>) or the timeout elapses.</summary>
    public bool WaitForWork(int millisecondsTimeout = Timeout.Infinite) => _signal.WaitOne(millisecondsTimeout);

    /// <summary>Wakes the consumer without enqueueing (e.g. for shutdown).</summary>
    public void Wake() => _signal.Set();

    public void Dispose() => _signal.Dispose();
}
