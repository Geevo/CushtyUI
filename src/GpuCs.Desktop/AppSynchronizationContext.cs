using System.Collections.Concurrent;

namespace GpuCs.Desktop;

/// <summary>
/// Where an <c>await</c> in a command carries on: back on the app thread, so the code after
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
        bool ran = false;
        while (_queued.TryDequeue(out (SendOrPostCallback Callback, object? State) item))
        {
            item.Callback(item.State);
            ran = true;
        }

        return ran;
    }
}
