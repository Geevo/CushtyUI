namespace GpuCs.Motion;

/// <summary>
/// One animated scalar channel. Holds the analytic spring segment currently in flight; retargeting
/// starts a new segment from the exact position and velocity of the old one at the retarget time,
/// so motion is C¹-continuous no matter when or how often the target changes.
/// </summary>
public struct SpringTrack
{
    /// <summary>Position threshold (in the channel's units) below which the spring is considered settled.</summary>
    public const double DefaultRestDelta = 0.001;

    private double _target;
    private double _x0;       // displacement from target at _startTime
    private double _v0;       // velocity at _startTime
    private double _startTime;
    private SpringSpec _spec;
    private bool _active;
    private double _restDelta;

    public SpringTrack(double value)
    {
        _target = value;
        _restDelta = DefaultRestDelta;
    }

    public readonly double Target => _target;
    public readonly bool IsActive => _active;

    /// <summary>Settle threshold in channel units. Velocity threshold is derived from it.</summary>
    public double RestDelta
    {
        readonly get => _restDelta == 0 ? DefaultRestDelta : _restDelta;
        set => _restDelta = value;
    }

    /// <summary>Samples position and velocity at absolute time <paramref name="time"/> (seconds).</summary>
    public readonly void Sample(double time, out double value, out double velocity)
    {
        if (!_active)
        {
            value = _target;
            velocity = 0;
            return;
        }

        Spring.Evaluate(_spec, _x0, _v0, time - _startTime, out double x, out velocity);
        value = _target + x;
    }

    public readonly double Value(double time)
    {
        Sample(time, out double value, out _);
        return value;
    }

    /// <summary>Jumps to <paramref name="value"/> with no motion.</summary>
    public void Snap(double value)
    {
        _target = value;
        _x0 = 0;
        _v0 = 0;
        _active = false;
    }

    /// <summary>
    /// Moves the value and the target by <paramref name="delta"/> together, keeping any motion: content moving under a
    /// scroller that must hold its place.
    /// </summary>
    public void Shift(double delta) => _target += delta;

    /// <summary>
    /// Animates toward <paramref name="target"/> starting at <paramref name="time"/>, preserving the
    /// current position and velocity at that instant.
    /// </summary>
    public void AnimateTo(double target, in SpringSpec spec, double time)
    {
        Sample(time, out double value, out double velocity);
        _target = target;
        _x0 = value - target;
        _v0 = velocity;
        _startTime = time;
        _spec = spec;
        _active = !IsAtRest(_x0, _v0);
        if (!_active)
        {
            _x0 = 0;
            _v0 = 0;
        }
    }

    /// <summary>
    /// Advances bookkeeping to <paramref name="time"/>. Returns true while still moving; once the spring
    /// is within <see cref="RestDelta"/> it snaps to the target and becomes inactive.
    /// </summary>
    public bool Update(double time)
    {
        if (!_active) return false;
        Spring.Evaluate(_spec, _x0, _v0, time - _startTime, out double x, out double v);
        if (IsAtRest(x, v))
        {
            _active = false;
            _x0 = 0;
            _v0 = 0;
            return false;
        }
        return true;
    }

    private readonly bool IsAtRest(double x, double v)
    {
        double delta = RestDelta;
        // Velocity threshold scales with ω₀ so slow and fast springs settle at comparable visual accuracy.
        double vDelta = delta * (_spec.Omega == 0 ? 10 : _spec.Omega);
        return Math.Abs(x) < delta && Math.Abs(v) < vDelta;
    }
}
