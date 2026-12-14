# PresentationSnapshot

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Sealed class: Double-buffered copy of what was last presented (ids, bounds, opacity), written by the render thread and read by the application thread for hit testing. Hit tests therefore match what the user actually sees, including mid-animation, without the app evaluating springs itself. Lock-free (a sequence lock): the render thread never waits for a reader. Publishing bumps `_seq` to odd, swaps the buffers and bumps it to even; a reader retries if the sequence was odd or changed while it scanned. The render thread only writes into the back buffer after the swap that made it the back buffer, so a reader still scanning it sees the sequence change and retries. (A `Lock` here allocated 120 B on the render thread the first time it had to block on an app-thread hit test, which happened in about one scroll bench in four.)

- `PresentationSnapshot()`
- `long Frame { get; }`: Frames presented so far (incremented when a snapshot is published).
- `int Growths { get; private set; }`: Times a buffer grew to a new high-water mark (render thread; growth accounting).
- `bool PaceAtFrameStart { get; set; }`: Render thread: presents don't advance `PresentationSnapshot.PaceTick`; the render thread calls `MarkCaughtUp` just before each frame starts instead (frames paced to the compositor's presentation times), so paced app work lands in the frame about to start, not the one after it.
- `long PaceTick { get; }`: Advances on every present and whenever the render thread answers a wake request while idle (it had nothing to present). Paced work (one drag flush per frame) waits for this, not for `PresentationSnapshot.Frame`: a flush that changed nothing on screen produces no present, and waiting for one kept the next flush back forever while the two threads woke each other in a tight loop.
- `int CopyEntries(ref PresentationSnapshot.Entry[] into)`: Every presented entry, copied into `into` (grown when too small, so allocating only then); returns how many. One pass for a reader that wants many visuals' entries, where `TryGetEntry` scans the list for each.
- `int HitTest(float x, float y)`: Returns the id of the top-most visible visual under the point, or -1.
- `int HitTest(float x, float y, ReadOnlySpan<int> skip)`: The top-most visible visual under the point that isn't one of `skip` (a drag preview), or -1.
- `void MarkCaughtUp()`: Render thread: it is idle with nothing to present; paced app work may go ahead.
- `void RequestWake()`: App thread: asks the render thread to signal the app (PresentationChanged) after its next present, or at once if it has nothing to present. Used to pace work to one per frame.
- `bool TakeWakeRequest()`: Render thread: true once per `RequestWake`.
- `bool TryGetBounds(int id, out RectF bounds)`: Presented bounds of visual `id` (linear scan: for pointer presses, not per frame).
- `bool TryGetEntry(int id, out PresentationSnapshot.Entry entry)`: Presented entry of visual `id`: bounds, clip and opacity target (ancestors included). False if it wasn't presented (removed, or clipped out entirely). Linear scan.
- `bool TryGetScreenBounds(int id, out RectF bounds)`: Window-space bounding box of visual `id` as drawn (its bounds through its transforms), clipped. False if it wasn't presented.
- `bool TryGetScrollOffset(int id, out Vector2 offset)`: Presented scroll offset of scroll container `id`; false if it has not been presented.
- `bool TryGetToLocal(int id, out Matrix3x2 toLocal)`: The window-to-local mapping of `TryMapToLocal` as a matrix (identity without a transform).
- `bool TryMapToLocal(int id, float x, float y, out Vector2 local)`: Maps a window point into the space visual `id`'s `Entry.Bounds` are in (through its transforms, if any): what pointer handling compares with those bounds. False (and the point unchanged) if it wasn't presented.
