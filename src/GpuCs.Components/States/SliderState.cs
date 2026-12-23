namespace GpuCs.UI;

/// <summary>
/// App-owned value of a <c>Slider</c>: keep one instance per slider and pass it on
/// every render. The slider writes <see cref="Value"/> as the user drags or presses keys.
/// </summary>
public sealed class SliderState
{
    private float _value;

    /// <summary>
    /// A slider from <paramref name="min"/> to <paramref name="max"/>, which must be greater, at <paramref
    /// name="value"/>. With a <paramref name="step"/> it stops only at multiples of it from the minimum; 0 is
    /// continuous.
    /// </summary>
    public SliderState(float min = 0, float max = 1, float value = 0, float step = 0)
    {
        if (!(max > min))
        {
            throw new ArgumentException("max must be greater than min.", nameof(max));
        }

        Min = min;
        Max = max;
        Step = MathF.Max(0, step);
        _value = Snap(value);
        Drag = new KnobDrag(this);
        Steps = new KnobSteps(this);
    }

    /// <summary>
    /// The slider's pointer handling, for <c>OnDrag</c>: the knob's centre follows the pointer along the element's
    /// width, inset by half a knob at each end. Use it to give a slider of your own look the same feel.
    /// </summary>
    public PointerDrag Drag { get; }

    /// <summary>
    /// Whether the pointer holds the slider, from the press until it lets go. A slider moved by the pointer runs its
    /// command once more as it's let go, so work too slow for every step waits for that:
    /// <c>if (!_volume.Held) { Save(); }</c> in the command. A key or a screen reader moves it without holding it.
    /// </summary>
    public bool Held { get; private set; }

    /// <summary>
    /// The slider's keys, for <c>OnStep</c>: <see cref="KeyStep"/> per arrow, ten per Page key, Home and End to the
    /// ends.
    /// </summary>
    public StepState Steps { get; }

    /// <summary>The knob's diameter the drag insets the track by (<c>Ui.SliderKnob</c>).</summary>
    public const float KnobSize = 16;

    private sealed class KnobDrag(SliderState slider) : PointerDrag
    {
        private bool _moved; // since the press

        protected override bool OnDrag()
        {
            // Taking hold and letting go re-render, whether or not the value moved: the knob is a droplet while held.
            if (slider.Held != Held)
            {
                Redraw();
            }

            slider.Held = Held;
            if (Phase == DragPhase.Up)
            {
                return _moved;
            }

            _moved &= Phase != DragPhase.Down;

            float travel = Size.X - KnobSize;
            float fraction = travel > 0 ? Math.Clamp((Along - (KnobSize / 2)) / travel, 0, 1) : 0;
            bool changed = slider.Set(slider.Min + (fraction * (slider.Max - slider.Min)));
            _moved |= changed;
            return changed;
        }
    }

    private sealed class KnobSteps(SliderState slider) : StepState
    {
        protected override bool OnStep() =>
            slider.Set((float)Apply(slider.Value, slider.Min, slider.Max, slider.KeyStep));
    }

    /// <summary>The value at the slider's start.</summary>
    public float Min { get; }
    /// <summary>The value at the slider's end.</summary>
    public float Max { get; }

    /// <summary>Values snap to multiples of this from <see cref="Min"/> (0 = continuous).</summary>
    public float Step { get; }

    /// <summary>The current value, clamped to [Min, Max] and snapped to <see cref="Step"/>.</summary>
    public float Value
    {
        get => _value;
        set => _value = Snap(value);
    }

    /// <summary>Position of the value along the track, 0 to 1.</summary>
    public float Fraction => (_value - Min) / (Max - Min);

    /// <summary>The step arrow keys move by: <see cref="Step"/>, or 1/100 of the range if continuous.</summary>
    public float KeyStep => Step > 0 ? Step : (Max - Min) / 100;

    /// <summary>Sets the value; returns true if it changed.</summary>
    public bool Set(float value)
    {
        float snapped = Snap(value);
        if (snapped == _value)
        {
            return false;
        }

        _value = snapped;
        return true;
    }

    // Puts the value where it's given, within the range but off the steps: a colour set exactly keeps its hue and
    // alpha, which the slider's steps would move.
    internal void Place(float value) => _value = float.IsNaN(value) ? Min : Math.Clamp(value, Min, Max);

    private float Snap(float value)
    {
        if (float.IsNaN(value))
        {
            value = Min;
        }

        if (Step > 0)
        {
            // The steps from Min, and Max itself when a step doesn't land on it: 0 to 10 in threes takes 9 or 10,
            // whichever is nearer, so the end the slider shows can be reached.
            float lastStep = Min + (MathF.Floor((Max - Min) / Step) * Step);
            if (value > lastStep)
            {
                value = value - lastStep < Max - value ? lastStep : Max;
            }
            else
            {
                value = Min + (MathF.Round((value - Min) / Step) * Step);
            }
        }

        return Math.Clamp(value, Min, Max);
    }
}
