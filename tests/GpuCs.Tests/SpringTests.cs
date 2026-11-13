using GpuCs.Motion;

namespace GpuCs.Tests;

public class SpringTests
{
    public static IEnumerable<(double Duration, double Bounce)> Specs() =>
    [
        (0.5, 0), (0.3, 0.15), (0.5, 0.35), (0.6, 0.6), (0.8, -0.4), (0.4, -0.8),
    ];

    [Test]
    [MethodDataSource(nameof(Specs))]
    public async Task AnalyticSolutionMatchesNumericalIntegration(double duration, double bounce)
    {
        // Integrate x'' = -k x - c x' with fine RK4 and compare against the closed form.
        var spec = new SpringSpec(duration, bounce);
        double x = 120, v = -900; // displacement and velocity at t = 0
        const double dt = 1e-5;
        double maxError = 0;
        for (int step = 1; step <= 150_000; step++) // 1.5 s
        {
            (x, v) = Rk4(spec, x, v, dt);
            if (step % 1000 == 0)
            {
                Spring.Evaluate(spec, 120, -900, step * dt, out double ax, out double av);
                maxError = Math.Max(maxError, Math.Abs(ax - x));
                maxError = Math.Max(maxError, Math.Abs(av - v) * 0.01);
            }
        }
        await Assert.That(maxError).IsLessThan(1e-6);
    }

    private static (double, double) Rk4(SpringSpec s, double x, double v, double h)
    {
        double k = s.Stiffness, c = s.Damping;
        double Acc(double xx, double vv) => -k * xx - c * vv;
        double k1x = v, k1v = Acc(x, v);
        double k2x = v + 0.5 * h * k1v, k2v = Acc(x + 0.5 * h * k1x, v + 0.5 * h * k1v);
        double k3x = v + 0.5 * h * k2v, k3v = Acc(x + 0.5 * h * k2x, v + 0.5 * h * k2v);
        double k4x = v + h * k3v, k4v = Acc(x + h * k3x, v + h * k3v);
        return (x + h / 6 * (k1x + 2 * k2x + 2 * k3x + k4x), v + h / 6 * (k1v + 2 * k2v + 2 * k3v + k4v));
    }

    [Test]
    public async Task DurationAndBounceMapToSwiftUIStyleParameters()
    {
        var s = new SpringSpec(0.5, 0.25);
        await Assert.That(s.Stiffness).IsEqualTo(Math.Pow(2 * Math.PI / 0.5, 2)).Within(1e-9);
        await Assert.That(s.Zeta).IsEqualTo(0.75).Within(1e-12);
        await Assert.That(new SpringSpec(0.5, -0.5).Zeta).IsEqualTo(2.0).Within(1e-12);
    }

    [Test]
    public async Task CriticallyDampedSpringDoesNotOvershoot()
    {
        var track = new SpringTrack(0);
        track.AnimateTo(100, new SpringSpec(0.4, 0), time: 0);
        double max = 0;
        for (double t = 0; t < 3; t += 1 / 240.0) max = Math.Max(max, track.Value(t));
        await Assert.That(max).IsLessThanOrEqualTo(100.0000001);
        await Assert.That(track.Value(3)).IsEqualTo(100).Within(1e-3);
    }

    [Test]
    public async Task BouncySpringOvershoots()
    {
        var track = new SpringTrack(0);
        track.AnimateTo(100, new SpringSpec(0.5, 0.35), time: 0);
        double max = 0;
        for (double t = 0; t < 3; t += 1 / 240.0) max = Math.Max(max, track.Value(t));
        await Assert.That(max).IsGreaterThan(105);
    }

    [Test]
    public async Task SpringSettlesNearItsPerceptualDuration()
    {
        // Perceptual duration (SwiftUI semantics): with bounce 0 at t = duration the remaining travel is
        // (1 + 2π)e^(−2π) ≈ 1.4%, i.e. visually finished.
        var track = new SpringTrack(0);
        track.AnimateTo(1, new SpringSpec(0.5, 0), 0);
        await Assert.That(1 - track.Value(0.5)).IsEqualTo((1 + 2 * Math.PI) * Math.Exp(-2 * Math.PI)).Within(1e-9);
        await Assert.That(Math.Abs(1 - track.Value(0.25))).IsGreaterThan(0.1);
    }

    public static IEnumerable<double> RefreshRates() => [30, 60, 90, 120, 144, 165, 240];

    [Test]
    [MethodDataSource(nameof(RefreshRates))]
    public async Task SampledValuesAreIndependentOfRefreshRate(double hz)
    {
        // Same command timeline sampled at different display rates must agree at every sample:
        // values depend only on absolute time, never on how many frames were rendered.
        var spec = new SpringSpec(0.5, 0.3);
        var reference = Timeline(spec);
        var track = new SpringTrack(0);
        bool retargeted = false;
        track.AnimateTo(200, spec, 0);
        double maxDiff = 0, maxSettledDiff = 0;
        for (double t = 0; t < 2; t += 1 / hz)
        {
            if (!retargeted && t >= 0.137) { track.AnimateTo(-50, spec, 0.137); retargeted = true; }
            track.Update(t);
            double diff = Math.Abs(track.Value(t) - reference(t));
            if (track.IsActive) maxDiff = Math.Max(maxDiff, diff);
            else maxSettledDiff = Math.Max(maxSettledDiff, diff);
        }
        await Assert.That(maxDiff).IsLessThan(1e-9);
        await Assert.That(maxSettledDiff).IsLessThan(SpringTrack.DefaultRestDelta);
    }

    [Test]
    public async Task SettleTimeIsTheSameAcrossRefreshRates()
    {
        var spec = new SpringSpec(0.4, 0.2);
        var settleTimes = new List<double>();
        foreach (double hz in RefreshRates())
        {
            var track = new SpringTrack(0);
            track.AnimateTo(300, spec, 0);
            double t = 0;
            while (track.Update(t)) t += 1 / hz;
            settleTimes.Add(t);
        }
        // Each rate detects rest on its first frame after the analytic settle time: spread ≤ one 30 Hz frame.
        await Assert.That(settleTimes.Max() - settleTimes.Min()).IsLessThanOrEqualTo(1 / 30.0 + 1e-9);
    }

    [Test]
    public async Task VariableRefreshRateMatchesFixedRate()
    {
        var spec = new SpringSpec(0.35, 0.15);
        var reference = Timeline(spec);
        var track = new SpringTrack(0);
        track.AnimateTo(200, spec, 0);
        bool retargeted = false;
        var rng = new Random(42);
        double t = 0, maxDiff = 0, maxSettledDiff = 0;
        while (t < 2)
        {
            if (!retargeted && t >= 0.137) { track.AnimateTo(-50, spec, 0.137); retargeted = true; }
            track.Update(t);
            double diff = Math.Abs(track.Value(t) - reference(t));
            if (track.IsActive) maxDiff = Math.Max(maxDiff, diff);
            else maxSettledDiff = Math.Max(maxSettledDiff, diff);
            t += 1 / (48 + rng.NextDouble() * (240 - 48)); // VRR: 48–240 Hz jitter
        }
        await Assert.That(maxDiff).IsLessThan(1e-9);
        await Assert.That(maxSettledDiff).IsLessThan(SpringTrack.DefaultRestDelta);
    }

    private static Func<double, double> Timeline(SpringSpec spec)
    {
        // Reference: 0 -> 200 at t=0, retarget to -50 at t=0.137.
        var a = new SpringTrack(0);
        a.AnimateTo(200, spec, 0);
        var b = a;
        b.AnimateTo(-50, spec, 0.137);
        return t => t < 0.137 ? a.Value(t) : b.Value(t);
    }

    [Test]
    [MethodDataSource(nameof(Specs))]
    public async Task RetargetPreservesPositionAndVelocity(double duration, double bounce)
    {
        var spec = new SpringSpec(duration, bounce);
        var track = new SpringTrack(0);
        track.AnimateTo(500, spec, 0);
        double tr = duration * 0.3;
        track.Sample(tr, out double xBefore, out double vBefore);

        track.AnimateTo(-200, new SpringSpec(0.25, 0.1), tr);
        track.Sample(tr, out double xAfter, out double vAfter);
        await Assert.That(xAfter).IsEqualTo(xBefore).Within(1e-9);
        await Assert.That(vAfter).IsEqualTo(vBefore).Within(1e-9);

        // Also continuous in the limit: tiny steps either side of the retarget differ only by ~v·dt.
        const double eps = 1e-6;
        double right = track.Value(tr + eps);
        await Assert.That(Math.Abs(right - xBefore - vBefore * eps)).IsLessThan(1e-3);
    }

    [Test]
    public async Task RapidRetargetingNeverJumps()
    {
        // Retarget every 3 frames at 120 Hz (stamped between frames) to random targets; at each
        // retarget instant position and velocity must be identical before and after.
        var rng = new Random(7);
        var spec = new SpringSpec(0.3, 0.2);
        var track = new SpringTrack(0);
        double dt = 1 / 120.0, maxJump = 0, maxVelocityJump = 0;
        for (int frame = 1; frame < 600; frame++)
        {
            double t = frame * dt;
            if (frame % 3 == 0)
            {
                double stamp = t - dt * 0.5;
                track.Sample(stamp, out double x0, out double v0);
                track.AnimateTo(rng.NextDouble() * 1000 - 500, spec, stamp);
                track.Sample(stamp, out double x1, out double v1);
                maxJump = Math.Max(maxJump, Math.Abs(x1 - x0));
                maxVelocityJump = Math.Max(maxVelocityJump, Math.Abs(v1 - v0));
            }
            track.Update(t);
        }
        await Assert.That(maxJump).IsLessThan(1e-9);
        await Assert.That(maxVelocityJump).IsLessThan(1e-6);
    }

    [Test]
    public async Task SettledTrackIsInactiveAndExact()
    {
        var track = new SpringTrack(0);
        track.AnimateTo(42, SpringSpec.Snappy, 0);
        await Assert.That(track.IsActive).IsTrue();
        await Assert.That(track.Update(5)).IsFalse();
        await Assert.That(track.IsActive).IsFalse();
        await Assert.That(track.Value(5)).IsEqualTo(42);
        await Assert.That(track.Value(1000)).IsEqualTo(42);
    }

    [Test]
    public async Task AnimatingToCurrentValueAtRestDoesNotActivate()
    {
        var track = new SpringTrack(10);
        track.AnimateTo(10, SpringSpec.Smooth, 0);
        await Assert.That(track.IsActive).IsFalse();
    }

    [Test]
    public async Task InvalidSpecsAreRejected()
    {
        await Assert.That(() => new SpringSpec(0, 0)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new SpringSpec(0.5, 1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new SpringSpec(0.5, -1)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task ColourFadesSettleWithinHalfAnEightBitStep()
    {
        // A 0.15 s interaction fade, stepped at 240 Hz. It must stop as soon as the remaining error is under
        // half an 8-bit step (invisible), and never snap by more than that.
        var track = new SpringTrack(0) { RestDelta = GpuCs.Compositing.Compositor.ColorRestDelta };
        track.AnimateTo(1, new SpringSpec(0.15, 0), 0);
        double t = 0, last = 0;
        while (track.IsActive && t < 2)
        {
            t += 1 / 240.0;
            last = track.Value(t);
            track.Update(t);
        }
        await Assert.That(track.IsActive).IsFalse();
        await Assert.That(1 - last).IsLessThan(0.5 / 255 + 1e-9);
        // About 201 ms; a quarter-step threshold took about 220 ms.
        await Assert.That(t).IsLessThan(0.205);
    }
}
