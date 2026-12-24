namespace CushtyUI.Motion;

/// <summary>
/// One animated scalar channel. Holds the analytic spring segment currently in flight; retargeting
/// starts a new segment from the exact position and velocity of the old one at the retarget time,
/// so motion is C¹-continuous no matter when or how often the target changes.
/// </summary>
internal struct SpringTrack(double value)
{
    /// <summary>Position threshold (in the channel's units) below which the spring is considered settled.</summary>
    public const double DefaultRestDelta = 0.001;
    private double _x0;       // displacement from target at _startTime
    private double _v0;       // velocity at _startTime
    private double _startTime;
    private SpringSpec _spec;

    public double Target { get; private set; } = value;
    public bool IsActive { get; private set; }

    /// <summary>Settle threshold in channel units. Velocity threshold is derived from it.</summary>
    public double RestDelta { readonly get => field == 0 ? DefaultRestDelta : field; set; } = DefaultRestDelta;

    /// <summary>Samples position and velocity at absolute time <paramref name="time"/> (seconds).</summary>
    public readonly void Sample(double time, out double value, out double velocity)
    {
        if (!IsActive)
        {
            value = Target;
            velocity = 0;
            return;
        }

        Spring.Evaluate(_spec, _x0, _v0, time - _startTime, out double x, out velocity);
        value = Target + x;
    }

    /// <summary>The position at absolute time <paramref name="time"/> (seconds).</summary>
    public readonly double Value(double time)
    {
        if (!IsActive)
        {
            return Target;
        }

        Spring.Evaluate(_spec, _x0, _v0, time - _startTime, out double x, out _);
        return Target + x;
    }

    /// <summary>Jumps to <paramref name="value"/> with no motion.</summary>
    public void Snap(double value)
    {
        Target = value;
        _x0 = 0;
        _v0 = 0;
        IsActive = false;
    }

    /// <summary>
    /// Moves the value and the target by <paramref name="delta"/> together, keeping any motion: content moving under a
    /// scroller that must hold its place.
    /// </summary>
    public void Shift(double delta) => Target += delta;

    /// <summary>
    /// Animates toward <paramref name="target"/> starting at <paramref name="time"/>, preserving the
    /// current position and velocity at that instant.
    /// </summary>
    public void AnimateTo(double target, in SpringSpec spec, double time)
    {
        Sample(time, out double value, out double velocity);
        Target = target;
        _x0 = value - target;
        _v0 = velocity;
        _startTime = time;
        _spec = spec;
        IsActive = !IsAtRest(_x0, _v0);
        if (!IsActive)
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
        if (!IsActive)
        {
            return false;
        }

        Spring.Evaluate(_spec, _x0, _v0, time - _startTime, out double x, out double velocity);
        if (IsAtRest(x, velocity))
        {
            IsActive = false;
            _x0 = 0;
            _v0 = 0;
            return false;
        }

        return true;
    }

    private readonly bool IsAtRest(double x, double velocity)
    {
        double delta = RestDelta;
        // Velocity threshold scales with ω₀ so slow and fast springs settle at comparable visual accuracy.
        double vDelta = delta * (_spec.Omega == 0 ? 10 : _spec.Omega);
        return Math.Abs(x) < delta && Math.Abs(velocity) < vDelta;
    }
}
