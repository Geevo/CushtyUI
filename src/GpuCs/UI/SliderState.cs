namespace GpuCs.UI;

/// <summary>
/// App-owned value of a <see cref="Ui{TMsg}.Slider"/>: keep one instance per slider and pass it on
/// every render. The element tree writes <see cref="Value"/> as the user drags or presses keys.
/// </summary>
public sealed class SliderState
{
    private float _value;

    public SliderState(float min = 0, float max = 1, float value = 0, float step = 0)
    {
        if (!(max > min)) throw new ArgumentException("max must be greater than min.", nameof(max));
        Min = min;
        Max = max;
        Step = MathF.Max(0, step);
        _value = Snap(value);
    }

    public float Min { get; }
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
        float v = Snap(value);
        if (v == _value) return false;
        _value = v;
        return true;
    }

    private float Snap(float v)
    {
        if (float.IsNaN(v)) v = Min;
        if (Step > 0) v = Min + MathF.Round((v - Min) / Step) * Step;
        return Math.Clamp(v, Min, Max);
    }
}
