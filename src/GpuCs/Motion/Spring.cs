namespace GpuCs.Motion;

/// <summary>
/// Closed-form solution of x'' + 2ζω₀x' + ω₀²x = 0 (unit mass) where x is the displacement from
/// the target. Evaluation depends only on elapsed time, never on frame rate or step size.
/// </summary>
public static class Spring
{
    private const double CriticalEpsilon = 1e-6;

    /// <summary>
    /// Evaluates displacement and velocity at time <paramref name="t"/> (seconds since the spring started)
    /// given initial displacement <paramref name="x0"/> and initial velocity <paramref name="v0"/>.
    /// </summary>
    public static void Evaluate(in SpringSpec spec, double x0, double v0, double t, out double x, out double v)
    {
        if (t <= 0)
        {
            x = x0;
            v = v0;
            return;
        }

        double w0 = spec.Omega;
        double zeta = spec.Zeta;

        if (zeta < 1 - CriticalEpsilon)
        {
            // Under-damped: oscillates while decaying.
            double wd = w0 * Math.Sqrt(1 - zeta * zeta);
            double decay = Math.Exp(-zeta * w0 * t);
            double a = x0;
            double b = (v0 + zeta * w0 * x0) / wd;
            (double sin, double cos) = Math.SinCos(wd * t);
            double osc = a * cos + b * sin;
            x = decay * osc;
            v = decay * (-zeta * w0 * osc + wd * (b * cos - a * sin));
        }
        else if (zeta > 1 + CriticalEpsilon)
        {
            // Over-damped: sum of two decaying exponentials.
            double s = Math.Sqrt(zeta * zeta - 1);
            double r1 = -w0 * (zeta - s);
            double r2 = -w0 * (zeta + s);
            double c2 = (v0 - r1 * x0) / (r2 - r1);
            double c1 = x0 - c2;
            double e1 = Math.Exp(r1 * t);
            double e2 = Math.Exp(r2 * t);
            x = c1 * e1 + c2 * e2;
            v = c1 * r1 * e1 + c2 * r2 * e2;
        }
        else
        {
            // Critically damped: fastest approach without overshoot (for v0 = 0).
            double decay = Math.Exp(-w0 * t);
            double b = v0 + w0 * x0;
            x = (x0 + b * t) * decay;
            v = (b - w0 * (x0 + b * t)) * decay;
        }
    }
}
