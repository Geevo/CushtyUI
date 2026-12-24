using System.Collections.Concurrent;

namespace CushtyUI;

/// <summary>
/// Where an <c>await</c> in a command carries on: back on the app thread, as an event handler's does, so the code after
/// it can change the page's state, and the window renders again after it. A command can be <c>async void</c>:
/// <code>
/// [Command]
/// private async void Refresh()
/// {
///     _loading = true;
///     _files = await LoadFilesAsync();   // carries on here on the app thread
///     _loading = false;                  // and the window renders again
/// }
/// </code>
/// </summary>
internal sealed class AppSynchronizationContext(int appThread, Action wake) : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queued = new();
    private readonly int _appThread = appThread;
    private readonly Action _wake = wake;
    private int _running;
    private Random? _shuffle;
    private readonly List<(SendOrPostCallback Callback, object? State)> _held = [];
    private long _lastArrival;

    // How long held continuations wait for the rest of the running work's before they run anyway.
    private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Runs what's queued in an order the seed picks, for a headless test: continuations are held until each piece
    /// of running work has its own waiting (or none more comes for 50 ms), then run shuffled, so a stale load that
    /// lands after a newer one shows up under some seed rather than never.
    /// </summary>
    public void Shuffle(int seed) => _shuffle = new Random(seed);

    /// <summary>
    /// The app's work still running: <c>async void</c> commands not yet returned and tasks given to
    /// <c>UiApp.Track</c>. A headless host's settle waits for them.
    /// </summary>
    public int Running => Volatile.Read(ref _running);

    /// <summary>An <c>async void</c> method started under this context (the compiler's builder calls it).</summary>
    public override void OperationStarted() => Interlocked.Increment(ref _running);

    /// <summary>An <c>async void</c> method returned, or a tracked task ended.</summary>
    public override void OperationCompleted()
    {
        Interlocked.Decrement(ref _running);
        _wake();
    }

    /// <summary>Queues the rest of an awaiting method for the app thread, waking the window for it.</summary>
    public override void Post(SendOrPostCallback callback, object? state)
    {
        _queued.Enqueue((callback, state));
        _wake();
    }

    /// <summary>Runs <paramref name="callback"/> on the app thread, waiting for it from any other.</summary>
    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (Environment.CurrentManagedThreadId == _appThread)
        {
            callback(state);
            return;
        }

        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(
            _ =>
            {
                try
                {
                    callback(state);
                }
#pragma warning disable CA1031 // rethrown on the thread that sent it
                catch (Exception error)
                {
                    failure = error;
                }
#pragma warning restore CA1031
                finally
                {
                    done.Set();
                }
            },
            null);
        done.Wait();
        if (failure != null)
        {
            throw new InvalidOperationException("What was sent to the app thread failed.", failure);
        }
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Runs what was queued, on the app thread; true if anything ran.</summary>
    public bool RunQueued()
    {
        if (_shuffle != null)
        {
            return RunShuffled(_shuffle);
        }

        bool ran = false;
        while (_queued.TryDequeue(out (SendOrPostCallback Callback, object? State) item))
        {
            item.Callback(item.State);
            ran = true;
        }

        return ran;
    }

    private bool RunShuffled(Random shuffle)
    {
        while (_queued.TryDequeue(out (SendOrPostCallback Callback, object? State) item))
        {
            _held.Add(item);
            _lastArrival = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        if (_held.Count == 0)
        {
            return false;
        }

        bool quiet = System.Diagnostics.Stopwatch.GetElapsedTime(_lastArrival) >= QuietTime;
        if (_held.Count < Running && !quiet)
        {
            return false;
        }

        (SendOrPostCallback Callback, object? State)[] batch = [.. _held];
        _held.Clear();
        shuffle.Shuffle(batch);
        foreach ((SendOrPostCallback callback, object? state) in batch)
        {
            callback(state);
        }

        return true;
    }

    /// <summary>Continuations held for a shuffled run, which settle waits for as it does running work.</summary>
    public int Held => _held.Count;
}
