using System.Diagnostics;
using GpuCs.UI;

namespace GpuCs.Hosting;

/// <summary>
/// The commands still running as their window closed, a save awaiting the disk say: each carries on on the app's
/// thread, behind the other windows while any is open, and for up to <see cref="Limit"/> once the app quits.
/// </summary>
internal sealed class UnfinishedWork
{
    /// <summary>
    /// How long a quitting app waits: a loop nothing ends (a poll each second) must not keep its process there.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private readonly List<AppBase> _apps = [];

    /// <summary>The pieces of work not finished yet.</summary>
    public int Count
    {
        get
        {
            int running = 0;
            foreach (AppBase app in _apps) // not Sum: a settling host asks each frame, and allocates nothing
            {
                running += app.RunningWork;
            }

            return running;
        }
    }

    /// <summary>Keeps <paramref name="app"/>, whose window has closed, until what it was doing is done.</summary>
    public void Add(AppBase app)
    {
        if (app.RunningWork > 0)
        {
            _apps.Add(app);
        }
    }

    /// <summary>Carries on with what's ready to, and lets the apps with nothing left go.</summary>
    public void Run()
    {
        for (int i = _apps.Count - 1; i >= 0; i--)
        {
            _apps[i].ContinueWork();
            if (_apps[i].RunningWork == 0)
            {
                _apps.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Waits for all of it as the app quits, for <paramref name="limit"/> at most; false if some was still running.
    /// </summary>
    public bool Finish(TimeSpan limit)
    {
        long start = Stopwatch.GetTimestamp();
        Run();
        while (_apps.Count > 0)
        {
            if (Stopwatch.GetElapsedTime(start) >= limit)
            {
                Console.Error.WriteLine(
                    $"[gpu-cs] quit with {Count} command(s) still running after {limit.TotalSeconds:0.#} s. "
                    + "End a loop from OnClosed; keep the window open for longer work with OnCloseRequested.");
                return false;
            }

            Thread.Sleep(1);
            Run();
        }

        return true;
    }
}
