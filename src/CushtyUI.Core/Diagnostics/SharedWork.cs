using System.Runtime.ExceptionServices;

namespace CushtyUI.Diagnostics;

/// <summary>
/// Work in pieces, done by this thread and as many of the pool's as there are cores for. The pool is used by hand
/// because Parallel.For adds 188 KB to every app.
/// </summary>
internal static class SharedWork
{
    /// <summary>Does every piece from 0 up to <paramref name="pieces"/>, and returns when all are done.</summary>
    public static void Run(int pieces, Action<int> work)
    {
        int helpers = OperatingSystem.IsBrowser() ? 0 : Math.Min(pieces, Environment.ProcessorCount) - 1;
        if (helpers <= 0)
        {
            for (int i = 0; i < pieces; i++)
            {
                work(i);
            }

            return;
        }

        var batch = new Batch(pieces, work);
        for (int helper = 0; helper < helpers; helper++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(batch, preferLocal: false);
        }

        batch.Execute();
        batch.Wait();
    }

    // All helpers draw from the same batch, with no delegate or queue wrapper per helper. Even on failure
    // the caller must wait until every piece has released its buffers before it can return them to the pool.
    private sealed class Batch(int pieces, Action<int> work) : IThreadPoolWorkItem
    {
        private readonly CountdownEvent _left = new(pieces);
        private int _taken;
        private ExceptionDispatchInfo? _error;

        public void Execute()
        {
            while (Interlocked.Increment(ref _taken) - 1 is int piece && piece < pieces)
            {
                try
                {
                    work(piece);
                }
                catch (Exception error)
                {
                    Interlocked.CompareExchange(ref _error, ExceptionDispatchInfo.Capture(error), null);
                }
                finally
                {
                    _left.Signal();
                }
            }
        }

        public void Wait()
        {
            _left.Wait();
            _error?.Throw();
        }
    }
}
