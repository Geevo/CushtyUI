using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CushtyUI.Hosting;

/// <summary>
/// How long ago the process started, for the summary's launch times: from the system's own record of the start, on
/// Windows its creation time and on Linux /proc. Not through <see cref="Process"/> and the local clock there, which
/// bring time zones, calendars and the registry into every executable (about 200 KB) for one subtraction.
/// </summary>
internal static partial class ProcessAge
{
    /// <summary>The seconds since the process started, or 0 where the system doesn't say.</summary>
    public static double Seconds()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return OnWindows();
            }

            if (OperatingSystem.IsLinux())
            {
                return OnLinux();
            }

            return (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
            or InvalidOperationException or NotSupportedException)
        {
            return 0;
        }
    }

    // FILETIMEs: 100 ns ticks, both in UTC.
    private static unsafe double OnWindows()
    {
        const double TicksPerSecond = 10_000_000;
        long created;
        long exited;
        long kernel;
        long user;
        if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user))
        {
            return 0;
        }

        long now;
        GetSystemTimePreciseAsFileTime(&now);
        return (now - created) / TicksPerSecond;
    }

    // /proc/self/stat's 22nd field is when the process started, in clock ticks since boot; /proc/uptime's first the
    // seconds since boot, on the same clock. The command, field 2, is in brackets and may hold spaces, so the fields
    // are counted from its closing bracket. Linux's clock tick for these files (USER_HZ) is 100 on every architecture.
    private static double OnLinux()
    {
        const double TicksPerSecond = 100;
        const int StartField = 22;
        string stat = File.ReadAllText("/proc/self/stat");
        // Fields from the third on, after the command's closing bracket.
        string[] fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        long startTicks = long.Parse(fields[StartField - 3], CultureInfo.InvariantCulture);
        string uptime = File.ReadAllText("/proc/uptime");
        double sinceBoot = double.Parse(uptime.AsSpan(0, uptime.IndexOf(' ')), CultureInfo.InvariantCulture);
        return Math.Max(0, sinceBoot - (startTicks / TicksPerSecond));
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetProcessTimes(
        nint process, long* creation, long* exit, long* kernel, long* user);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial void GetSystemTimePreciseAsFileTime(long* time);
}
