namespace GpuCs.UI;

/// <summary>
/// App-owned position of a <c>Split</c>'s divider: keep one instance per splitter and pass it on every render. The
/// split writes <see cref="Position"/> as the user drags the divider or presses keys.
/// </summary>
public sealed class SplitState : IValueSource
{
    /// <summary>
    /// <paramref name="position"/> is the size of the pane <paramref name="sized"/> names: the first by default, or
    /// the second, which then keeps its size as the window changes while the first takes the rest (a preview pane
    /// beside a list). Each pane stays between its minimum and its maximum (none by default); where they can't both
    /// hold, the minimums win.
    /// </summary>
    public SplitState(
        float position = 240,
        float minFirst = 80,
        float minSecond = 80,
        float maxFirst = float.PositiveInfinity,
        float maxSecond = float.PositiveInfinity,
        SplitPane sized = SplitPane.First)
    {
        Position = position;
        MinFirst = MathF.Max(0, minFirst);
        MinSecond = MathF.Max(0, minSecond);
        MaxFirst = MathF.Max(MinFirst, maxFirst);
        MaxSecond = MathF.Max(MinSecond, maxSecond);
        Sized = sized;
        DividerDrag = new Drag(this);
        DividerSteps = new Keys(this);
        Layout = new Panes(this);
    }

    /// <summary>
    /// The size along the split, in logical px, of the pane <see cref="Sized"/> names, as the user (or the app) last
    /// set it. Layout keeps it between the minimums and maximums, so a window too small for it shows less and the
    /// size comes back when the window grows.
    /// </summary>
    public float Position
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Layout?.Moved(); // not yet there while the state is made
            }
        }
    }

    /// <summary>Which pane <see cref="Position"/> sizes; the other takes the rest.</summary>
    public SplitPane Sized { get; }

    /// <summary>The first pane's smallest size.</summary>
    public float MinFirst { get; }

    /// <summary>The second pane's smallest size.</summary>
    public float MinSecond { get; }

    /// <summary>The first pane's largest size.</summary>
    public float MaxFirst { get; }

    /// <summary>The second pane's largest size.</summary>
    public float MaxSecond { get; }

    /// <summary>The first pane's size as last laid out: where the divider is.</summary>
    public float Shown { get; private set; }

    /// <summary>The smallest <see cref="Shown"/> the last layout allowed.</summary>
    public float Min { get; private set; }

    /// <summary>The largest <see cref="Shown"/> the last layout allowed.</summary>
    public float Max { get; private set; }

    // The room the two panes share in the last layout, the divider left out.
    private float _room;

    /// <summary>
    /// The divider's pointer handling, for <c>OnDrag</c>: the divider stays under the point where it was taken.
    /// </summary>
    public PointerDrag DividerDrag { get; }

    /// <summary>
    /// The divider's keys, for <c>OnStep</c>: 10 px per arrow (Shift: 1 px), Home and End to the ends.
    /// </summary>
    public StepState DividerSteps { get; }

    // Where the divider goes for this layout: the first pane's size, between what both panes' limits allow.
    private float Place(float room)
    {
        _room = room;
        float low = MathF.Max(MinFirst, room - MaxSecond);
        float high = MathF.Max(low, MathF.Min(MaxFirst, room - MinSecond));
        Min = low;
        Max = high;
        float first = Sized == SplitPane.First ? Position : room - Position;
        Shown = MathF.Round(Math.Clamp(first, low, high));
        return Shown;
    }

    internal bool Row = true; // the split runs left to right (set by the builder)

    internal Panes Layout { get; }

    double IValueSource.Value => Shown;

    double IValueSource.Minimum => Min;

    double IValueSource.Maximum => Max;

    double IValueSource.Step => KeyStep;

    private const float KeyStep = 10;

    /// <summary>Thickness of the divider along the split, in logical px (a 1 px line in the middle).</summary>
    internal const float DividerThickness = 6;

    // The first pane at the split's position (kept between the limits), the divider, then the second pane.
    internal sealed class Panes(SplitState split) : LayoutState
    {
        public void Moved() => Changed();

        protected override void OnLayout()
        {
            bool row = Direction == Axis.Row;
            float along = row ? Room.X : Room.Y;
            float position = split.Place(along - DividerThickness);
            float second = position + DividerThickness;
            Put(0, 0, position);
            Put(1, position, DividerThickness);
            Put(2, second, MathF.Max(0, along - second)); // a third pane has no room
        }

        private void Put(int child, float start, float length)
        {
            if (child >= Count)
            {
                return;
            }

            if (Direction == Axis.Row)
            {
                Place(child, start, 0, length, Room.Y);
            }
            else
            {
                Place(child, 0, start, Room.X, length);
            }
        }
    }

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
            float by = (Modifiers & Platform.KeyModifiers.Shift) != 0 ? 1 : KeyStep;
            float position;
            if (ToStart)
            {
                position = split.Min;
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

    /// <summary>
    /// Moves the divider to make the first pane <paramref name="position"/> long (clamped to what the last layout
    /// allows), keeping <see cref="Position"/> as the size of the pane it names; returns true if it moved.
    /// </summary>
    public bool Set(float position)
    {
        float clamped = Math.Clamp(MathF.Round(position), Min, MathF.Max(Min, Max));
        float size = Sized == SplitPane.First ? clamped : _room - clamped;
        if (clamped == Shown && size == Position)
        {
            return false;
        }

        Position = size;
        Shown = clamped;
        return true;
    }
}

/// <summary>Which pane of a split <see cref="SplitState.Position"/> sizes.</summary>
public enum SplitPane : byte
{
    /// <summary>The one at the start, or on top.</summary>
    First,
    /// <summary>The one at the end, or below.</summary>
    Second,
}
