using System.Diagnostics;
using System.Globalization;

namespace GpuCs.Desktop;

/// <summary>
/// When each step on the way to the first window finished, from the app's thread and the first window's render
/// thread, for the session summary's launch line: where the time from process start to the first frame goes.
/// </summary>
internal static class LaunchTimeline
{
    private const int MaxSteps = 16;
    private static readonly string[] Names = new string[MaxSteps];
    private static readonly long[] Times = new long[MaxSteps];
    private static int s_count;
    private static int s_closed;

    /// <summary>
    /// Notes that <paramref name="step"/> finished now; a literal, so nothing is allocated. Once the first window is
    /// shown (<see cref="Close"/>) a step isn't noted, so a second window's steps don't join the first's.
    /// </summary>
    public static void Mark(string step)
    {
        if (Volatile.Read(ref s_closed) != 0)
        {
            return;
        }

        int index = Interlocked.Increment(ref s_count) - 1;
        if (index < MaxSteps)
        {
            Names[index] = step;
            Volatile.Write(ref Times[index], Stopwatch.GetTimestamp());
        }
    }

    public static void Close() => Volatile.Write(ref s_closed, 1);

    /// <summary>
    /// The steps in the order they finished, each as the milliseconds since the one before it: "fonts 41, device 96,
    /// ...", then the first window's first frame and first frame with text. <paramref name="start"/> is the
    /// stopwatch time the first step is counted from, which is <paramref name="render"/>'s clock's start too.
    /// </summary>
    public static string Describe(long start, RenderLoop render)
    {
        int count = Math.Min(Volatile.Read(ref s_count), MaxSteps);
        var steps = new List<(long Time, string Name)>(count + 2);
        for (int i = 0; i < count; i++)
        {
            steps.Add((Volatile.Read(ref Times[i]), Names[i]));
        }

        AddPresent(steps, start, render.FirstPresentTime, "first frame");
        AddPresent(steps, start, render.FirstTextPresentTime, "first text");

        steps.Sort((first, second) => first.Time.CompareTo(second.Time));
        var text = new System.Text.StringBuilder();
        long previous = start;
        foreach ((long time, string name) in steps)
        {
            if (text.Length > 0)
            {
                text.Append(", ");
            }

            double milliseconds = (time - previous) * 1000.0 / Stopwatch.Frequency;
            text.Append(name).Append(' ').Append(milliseconds.ToString("F0", CultureInfo.InvariantCulture));
            previous = time;
        }

        return text.ToString();
    }

    private static void AddPresent(List<(long Time, string Name)> steps, long start, double seconds, string name)
    {
        if (!double.IsNaN(seconds))
        {
            steps.Add((start + (long)(seconds * Stopwatch.Frequency), name));
        }
    }
}
