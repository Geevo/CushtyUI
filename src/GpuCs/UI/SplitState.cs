namespace GpuCs.UI;

/// <summary>
/// App-owned position of a <see cref="Ui{TMsg}.Split"/>'s divider: keep one instance per splitter and pass it on
/// every render. The element tree writes <see cref="Position"/> as the user drags the divider or presses keys.
/// </summary>
public sealed class SplitState
{
    public SplitState(float position = 240, float minFirst = 80, float minSecond = 80)
    {
        Position = position;
        MinFirst = MathF.Max(0, minFirst);
        MinSecond = MathF.Max(0, minSecond);
    }

    /// <summary>
    /// The first pane's size along the split, in logical px, as the user (or the app) last set it. Layout keeps it
    /// between the minimums, so a window too small for it shows <see cref="Shown"/> instead and the size comes back
    /// when the window grows.
    /// </summary>
    public float Position { get; set; }

    /// <summary>The first pane's smallest size.</summary>
    public float MinFirst { get; }

    /// <summary>The second pane's smallest size.</summary>
    public float MinSecond { get; }

    /// <summary>The first pane's size as last laid out.</summary>
    public float Shown { get; internal set; }

    /// <summary>The largest <see cref="Shown"/> the last layout allowed (the second pane at its minimum).</summary>
    public float Max { get; internal set; }

    internal float Grab; // where the divider was taken, from its leading edge

    /// <summary>Moves the divider (clamped to what the last layout allows); returns true if it moved.</summary>
    internal bool Set(float position)
    {
        float p = Math.Clamp(MathF.Round(position), MinFirst, MathF.Max(MinFirst, Max));
        if (p == Shown && p == Position) return false;
        Position = p;
        Shown = p;
        return true;
    }
}
