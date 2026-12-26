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
        var left = new CountdownEvent(pieces);
        int taken = 0;
        int helpers = OperatingSystem.IsBrowser() ? 0 : Math.Min(pieces, Environment.ProcessorCount) - 1;
        for (int helper = 0; helper < helpers; helper++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ => TakePieces(), null);
        }

        TakePieces();
        left.Wait();

        void TakePieces()
        {
            while (Interlocked.Increment(ref taken) - 1 is int piece && piece < pieces)
            {
                work(piece);
                left.Signal();
            }
        }
    }
}
