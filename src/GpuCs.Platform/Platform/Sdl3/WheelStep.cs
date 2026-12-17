namespace GpuCs.Platform.Sdl3;

/// <summary>How far a wheel notch scrolls, in logical pixels, from the lines the OS says a notch is.</summary>
public static class WheelStep
{
    /// <summary>The lines a notch scrolls where the OS doesn't say: Windows' default, and 48 px on every OS.</summary>
    public const uint DefaultLines = 3;

    /// <summary>A line, in logical pixels.</summary>
    public const float LinePixels = 16;

    /// <summary>Windows' WHEEL_PAGESCROLL: a notch scrolls a screen.</summary>
    public const uint PageScroll = uint.MaxValue;

    /// <summary>
    /// The pixels a notch scrolls: <paramref name="lines"/> lines, or most of <paramref name="page"/>, the window's
    /// height or width, where a notch is a screen; a line stays in view of what was there, as Page Down does.
    /// </summary>
    public static float NotchPixels(uint lines, float page)
    {
        if (lines == PageScroll)
        {
            return Math.Max(LinePixels, page - LinePixels);
        }

        return lines * LinePixels;
    }
}
