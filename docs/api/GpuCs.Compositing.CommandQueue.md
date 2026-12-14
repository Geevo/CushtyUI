# CommandQueue

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Sealed class: Bounded single-producer / single-consumer ring of `CompositorCommand`s plus a wake-up signal for the consumer. Allocation-free after construction. The producer (application thread) blocks briefly if the ring is full, which applies back-pressure instead of growing without bound. Commands are grouped into batches by `Commit`. The consumer normally sees only committed commands, so a frame never shows half a batch (for example half a glyph run). When a batch is larger than the ring, the blocked producer lets the consumer drain uncommitted commands to make room; `CommandQueue.InsideBatch` then tells the consumer not to present until the batch is committed.

- `CommandQueue(int capacityPowerOfTwo = 16384, bool growable = false)`
- `bool AtCommitPoint { get; }`: Consumer only. True if the consumer stands on a commit point: safe to present. Unlike `CommandQueue.InsideBatch`, any commit point counts, not only the latest; batches committed since the drain began wait for the next frame instead of holding this one back.
- `int Capacity { get; }`
- `int Count { get; }`
- `bool HasUncommitted { get; }`: Consumer only. True unless the consumer stands exactly on a commit point, the only state that is safe to present. Either it applied commands of a batch that was not committed yet (only possible under back-pressure), or more batches were committed since it stopped draining; in both cases it may be part-way through a batch, so it should drain again before presenting. (Comparing with `>` instead would miss a batch committed between the drain and this check.)
- `bool InsideBatch { get; }`
- `void Commit()`: Producer only. Publishes a batch: wakes the consumer if it is idle.
- `void Dispose()`
- `long DrainLimit(bool committedOnly = false)`: Consumer only. Where a drain started now may stop: the last commit point, or the current tail while the producer is blocked on a full ring mid-batch (unless `committedOnly`). A drain must stop at a limit taken once, at its start. Re-reading the commit point per command (as `TryDequeue` does) chases a producer that commits faster than the consumer applies, and then the consumer never gets to present.
- `void Enqueue(in CompositorCommand command)`: Producer only. Waits (spinning, then yielding) while the ring is full.
- `bool Holds(CommandKind kind, long limit)`: Consumer only. Whether a command of `kind` waits before `limit` (from `DrainLimit`), without taking any.
- `bool TryDequeue(long limit, out CompositorCommand command)`: Consumer only. Takes the next command before `limit` (from `DrainLimit`).
- `bool TryDequeue(out CompositorCommand command, bool committedOnly = false)`: Consumer only. Returns committed commands; also uncommitted ones while the producer is blocked on a full ring during the current batch, unless `committedOnly` is set.
- `bool WaitForWork(int millisecondsTimeout = -1)`: Consumer only. Blocks until a commit (or `Wake`) or the timeout elapses.
- `void Wake()`: Wakes the consumer without enqueueing (e.g. for shutdown).
