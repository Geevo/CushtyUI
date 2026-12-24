namespace CushtyUI.Motion;

/// <summary>
/// Closed-form solution of x'' + 2ζω₀x' + ω₀²x = 0 (unit mass) where x is the displacement from
/// the target. Evaluation depends only on elapsed time, never on frame rate or step size.
/// </summary>
public static class Spring
{
    private const double CriticalEpsilon = 1e-6;

    /// <summary>
    /// Evaluates displacement and velocity at time <paramref name="time"/> (seconds since the spring started)
    /// given initial displacement <paramref name="x0"/> and initial velocity <paramref name="v0"/>.
    /// </summary>
    public static void Evaluate(
        in SpringSpec spec, double x0, double v0, double time, out double x, out double velocity)
    {
        if (time <= 0)
        {
            x = x0;
            velocity = v0;
            return;
        }

        double w0 = spec.Omega;
        double zeta = spec.Zeta;

        if (zeta < 1 - CriticalEpsilon)
        {
            // Under-damped: oscillates while decaying.
            double wd = w0 * Math.Sqrt(1 - (zeta * zeta));
            double decay = Math.Exp(-zeta * w0 * time);
            double cosineWeight = x0;
            double sineWeight = (v0 + (zeta * w0 * x0)) / wd;
            (double sin, double cos) = Math.SinCos(wd * time);
            double osc = (cosineWeight * cos) + (sineWeight * sin);
            x = decay * osc;
            velocity = decay * ((-zeta * w0 * osc) + (wd * ((sineWeight * cos) - (cosineWeight * sin))));
        }
        else if (zeta > 1 + CriticalEpsilon)
        {
            // Over-damped: sum of two decaying exponentials.
            double spread = Math.Sqrt((zeta * zeta) - 1);
            double r1 = -w0 * (zeta - spread);
            double r2 = -w0 * (zeta + spread);
            double c2 = (v0 - (r1 * x0)) / (r2 - r1);
            double c1 = x0 - c2;
            double e1 = Math.Exp(r1 * time);
            double e2 = Math.Exp(r2 * time);
            x = (c1 * e1) + (c2 * e2);
            velocity = (c1 * r1 * e1) + (c2 * r2 * e2);
        }
        else
        {
            // Critically damped: fastest approach without overshoot (for v0 = 0).
            double decay = Math.Exp(-w0 * time);
            double slope = v0 + (w0 * x0);
            x = (x0 + (slope * time)) * decay;
            velocity = (slope - (w0 * (x0 + (slope * time)))) * decay;
        }
    }
}
