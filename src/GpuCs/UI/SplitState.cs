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
        DividerDrag = new Drag(this);
        DividerSteps = new Keys(this);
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

    /// <summary>
    /// The divider's pointer handling, for <c>OnDrag</c>: the divider stays under the point where it was taken.
    /// </summary>
    public PointerDrag DividerDrag { get; }

    /// <summary>
    /// The divider's keys, for <c>OnStep</c>: 10 px per arrow (Shift: 1 px), Home and End to the ends.
    /// </summary>
    public StepState DividerSteps { get; }

    internal bool Row = true; // the split runs left to right (set by the builder)

    private sealed class Drag(SplitState split) : PointerDrag
    {
        private float _start;

        protected override bool OnDrag()
        {
            if (Phase == DragPhase.Up)
            {
                return false;
            }

            if (Phase == DragPhase.Down)
            {
                _start = split.Shown;
            }

            return split.Set(_start + (split.Row ? Travel.X : Travel.Y));
        }
    }

    private sealed class Keys(SplitState split) : StepState
    {
        protected override bool OnStep()
        {
            float by = (Modifiers & Platform.KeyModifiers.Shift) != 0 ? 1 : 10;
            float position;
            if (ToStart)
            {
                position = split.MinFirst;
            }
            else if (ToEnd)
            {
                position = split.Max;
            }
            else if (!double.IsNaN(Target))
            {
                position = (float)Target;
            }
            else
            {
                position = split.Shown + (Steps * by);
            }

            return split.Set(position);
        }
    }

    /// <summary>Moves the divider (clamped to what the last layout allows); returns true if it moved.</summary>
    public bool Set(float position)
    {
        float clamped = Math.Clamp(MathF.Round(position), MinFirst, MathF.Max(MinFirst, Max));
        if (clamped == Shown && clamped == Position)
        {
            return false;
        }

        Position = clamped;
        Shown = clamped;
        return true;
    }
}
