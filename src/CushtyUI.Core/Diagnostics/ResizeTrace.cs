using System.Diagnostics;

namespace CushtyUI.Diagnostics;

/// <summary>
/// CUSHTY_TRACE_RESIZE=1: timestamped log of the live-resize path (OS window events → app update →
/// viewport command → surface reconfigure → present), on the performance counter's milliseconds, which every thread
/// and process shares (a screen capture taken outside the app sorts in with it), written out by
/// <see cref="TraceWriter"/> so no thread waits on the output. Diagnostics only: it allocates when enabled and
/// costs one static bool check when not.
/// </summary>
internal static class ResizeTrace
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("CUSHTY_TRACE_RESIZE") == "1";
    private static readonly Lock Gate = new();

    public static void Log(string thread, string message)
    {
        if (!Enabled)
        {
            return;
        }

        // The performance counter's milliseconds, which every process on the machine shares: a capture taken
        // outside the app lines up with it.
        double milliseconds = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        lock (Gate)
        {
            TraceWriter.Standard.WriteLine($"[resize] {milliseconds,9:F1} ms {thread,-6} {message}");
        }
    }
}
