using System.Diagnostics;
using System.Globalization;

namespace CushtyUI.Platform.Win32;

/// <summary>
/// Bench aids, as the SDL window has them: after <c>delay</c> seconds a thread posts input to the window <c>hz</c>
/// times a second for <c>seconds</c>, then asks the app to quit, so the session summary prints. The messages go
/// through the window's own queue like real ones, and the desktop's pointer and keyboard are left alone.
/// <para>CUSHTY_BENCH_WHEEL="x,y,hz,seconds,delay[,notches]": wheel steps at window point (x, y) in logical px, the
/// direction flipping every 1.5 s.</para>
/// <para>CUSHTY_BENCH_KEY="keycode,hz,seconds,delay": presses and releases a key (0x40000051 is Down).</para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed unsafe partial class Win32Window
{
    private void StartBenchFromEnvironment()
    {
        if (Environment.GetEnvironmentVariable("CUSHTY_BENCH_WHEEL") is { Length: > 0 } wheel)
        {
            StartBench(wheel, key: false);
        }
        else if (Environment.GetEnvironmentVariable("CUSHTY_BENCH_KEY") is { Length: > 0 } key)
        {
            StartBench(key, key: true);
        }
    }

    private void StartBench(string spec, bool key)
    {
        const uint WheelMessage = 0x020A;
        string[] parts = spec.Split(',');
        var invariant = CultureInfo.InvariantCulture;
        int at = key ? 1 : 2;
        int virtualKey = 0;
        if (key)
        {
            int code = parts[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.Parse(parts[0].AsSpan(2), NumberStyles.HexNumber, invariant)
                : int.Parse(parts[0], invariant);
            virtualKey = Win32Keys.ToVirtualKey(code);
        }

        // The wheel's point is on the screen: the window's logical point, scaled, from its client area's corner.
        float notches = !key && parts.Length > 5 ? float.Parse(parts[5], invariant) : 1;
        var screen = new NativePoint();
        if (!key)
        {
            float scale = Scale;
            screen.X = (int)(float.Parse(parts[0], invariant) * scale);
            screen.Y = (int)(float.Parse(parts[1], invariant) * scale);
            Win32.ClientToScreen(_hwnd, &screen);
        }

        double refreshRate = double.Parse(parts[at], invariant);
        double seconds = double.Parse(parts[at + 1], invariant);
        double delay = double.Parse(parts[at + 2], invariant);
        nint hwnd = _hwnd;
        nint where = (screen.Y << 16) | (screen.X & 0xFFFF);
        var thread = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(delay));
            int count = (int)(seconds * refreshRate);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                WaitUntil(start + (long)(i / refreshRate * Stopwatch.Frequency));
                // Times the input as the SDL window's bench does, when it's sent, not to a tick of the system's clock.
                Win32.PostMessageW(hwnd, MessageBenchTime, (nint)Stopwatch.GetTimestamp(), 0);
                if (key)
                {
                    Win32.PostMessageW(hwnd, MessageKeyDown, virtualKey, 1);
                    Win32.PostMessageW(hwnd, MessageKeyUp, virtualKey, unchecked((nint)0xC0000001));
                }
                else
                {
                    bool away = (int)(i / (1.5 * refreshRate)) % 2 != 0;
                    int delta = (int)((away ? notches : -notches) * 120);
                    Win32.PostMessageW(hwnd, WheelMessage, delta << 16, where);
                }
            }

            Thread.Sleep(500);
            Win32.PostMessageW(hwnd, MessageQuit, 0, 0);
        })
        {
            IsBackground = true,
            Name = "bench input",
        };
        thread.Start();
    }

    private static void WaitUntil(long due)
    {
        while (Stopwatch.GetTimestamp() < due)
        {
            double left = (due - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency;
            if (left > 0.002)
            {
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
    }
}
