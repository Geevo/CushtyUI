namespace CushtyUI.Motion;

/// <summary>
/// A damped harmonic spring described the way designers think about it: a perceptual
/// <see cref="Duration"/> (seconds) and a <see cref="Bounce"/> in [-1, 1).
/// Bounce 0 is critically damped, &gt; 0 overshoots, &lt; 0 is over-damped.
/// Mass is fixed at 1; stiffness = (2π/duration)², damping ratio ζ = 1 - bounce (bounce ≥ 0)
/// or 1 / (1 + bounce) (bounce &lt; 0).
/// </summary>
public readonly record struct SpringSpec
{
    /// <summary>About how long it takes to arrive, in seconds.</summary>
    public double Duration { get; }
    /// <summary>
    /// How far it overshoots: 0 arrives without overshooting, towards 1 swings more, below 0 arrives more slowly.
    /// </summary>
    public double Bounce { get; }

    /// <summary>Undamped angular frequency ω₀ = √stiffness.</summary>
    public double Omega { get; }

    /// <summary>Damping ratio ζ.</summary>
    public double Zeta { get; }

    /// <summary>
    /// A spring that takes about <paramref name="duration"/> seconds, more than 0, with a <paramref name="bounce"/>
    /// between -1 and 1, neither included.
    /// </summary>
    public SpringSpec(double duration, double bounce = 0)
    {
        if (!(duration > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be > 0.");
        }

        if (bounce is <= -1 or >= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bounce), "Bounce must be in (-1, 1).");
        }

        Duration = duration;
        Bounce = bounce;
        Omega = 2 * Math.PI / duration;
        Zeta = bounce >= 0 ? 1 - bounce : 1 / (1 + bounce);
    }

    /// <summary>The spring's stiffness, for a mass of 1.</summary>
    public double Stiffness => Omega * Omega;
    /// <summary>The spring's damping, for a mass of 1.</summary>
    public double Damping => 2 * Zeta * Omega;

    /// <summary>
    /// A fade that starts at full speed and slows as it lands, the way a light goes out: an exponential with time
    /// constant <paramref name="timeConstant"/> (seconds; about 63% of the way there after one, 95% after three).
    /// A spring from rest eases in, holding near where it started for a while; this one doesn't. Made as a heavily
    /// over-damped spring (ζ = 5), whose fast part is gone within a few hundredths of the time constant.
    /// </summary>
    public static SpringSpec Decay(double timeConstant)
    {
        if (!(timeConstant > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(timeConstant), "Time constant must be > 0.");
        }

        const double Zeta = 5;
        double omega = 1 / (timeConstant * (Zeta - Math.Sqrt((Zeta * Zeta) - 1)));
        return new SpringSpec(2 * Math.PI / omega, (1 / Zeta) - 1);
    }

    /// <summary>Smooth, no overshoot. Good default for layout changes.</summary>
    public static SpringSpec Smooth => new(0.5, 0);

    /// <summary>Quick with a hint of overshoot. Good for direct manipulation feedback.</summary>
    public static SpringSpec Snappy => new(0.35, 0.15);

    /// <summary>Visible, playful overshoot.</summary>
    public static SpringSpec Bouncy => new(0.5, 0.35);
}
