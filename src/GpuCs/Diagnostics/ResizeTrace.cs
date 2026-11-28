using System.Diagnostics;

namespace GpuCs.Diagnostics;

/// <summary>
/// GPUCS_TRACE_RESIZE=1: timestamped log of the live-resize path (OS window events → app update →
/// viewport command → surface reconfigure → present), one clock for every thread, written out by
/// <see cref="TraceWriter"/> so no thread waits on the output. Diagnostics only: it allocates when enabled and
/// costs one static bool check when not.
/// </summary>
public static class ResizeTrace
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("GPUCS_TRACE_RESIZE") == "1";
    private static readonly long Start = Stopwatch.GetTimestamp();
    private static readonly Lock Gate = new();

    public static void Log(string thread, string message)
    {
        if (!Enabled)
        {
            return;
        }

        double milliseconds = Stopwatch.GetElapsedTime(Start).TotalMilliseconds;
        lock (Gate)
        {
            TraceWriter.Standard.WriteLine($"[resize] {milliseconds,9:F1} ms {thread,-6} {message}");
        }
    }
}
