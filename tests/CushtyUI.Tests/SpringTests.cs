using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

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
        double x = 120, velocity = -900; // displacement and velocity at t = 0
        const double Step = 1e-5;
        double maxError = 0;
        for (int step = 1; step <= 150_000; step++) // 1.5 s
        {
            (x, velocity) = Rk4(spec, x, velocity, Step);
            if (step % 1000 == 0)
            {
                Spring.Evaluate(spec, 120, -900, step * Step, out double ax, out double av);
                maxError = Math.Max(maxError, Math.Abs(ax - x));
                maxError = Math.Max(maxError, Math.Abs(av - velocity) * 0.01);
            }
        }

        await Assert.That(maxError).IsLessThan(1e-6);
    }

    private static (double, double) Rk4(SpringSpec spec, double x, double velocity, double step)
    {
        double stiffness = spec.Stiffness, damping = spec.Damping;
        double Acc(double xx, double vv) => -stiffness * xx - damping * vv;
        double k1x = velocity, k1v = Acc(x, velocity);
        double k2x = velocity + 0.5 * step * k1v, k2v = Acc(x + 0.5 * step * k1x, velocity + 0.5 * step * k1v);
        double k3x = velocity + 0.5 * step * k2v, k3v = Acc(x + 0.5 * step * k2x, velocity + 0.5 * step * k2v);
        double k4x = velocity + step * k3v, k4v = Acc(x + step * k3x, velocity + step * k3v);
        return (x + step / 6 * (k1x + 2 * k2x + 2 * k3x + k4x), velocity + step / 6 * (k1v + 2 * k2v + 2 * k3v + k4v));
    }

    [Test]
    public async Task CriticallyDampedSpringDoesNotOvershoot()
    {
        var track = new SpringTrack(0);
        track.AnimateTo(100, new SpringSpec(0.4, 0), time: 0);
        double max = 0;
        for (double time = 0; time < 3; time += 1 / 240.0)
        {
            max = Math.Max(max, track.Value(time));
        }

        await Assert.That(max).IsLessThanOrEqualTo(100.0000001);
        await Assert.That(track.Value(3)).IsEqualTo(100).Within(1e-3);
    }

    [Test]
    public async Task BouncySpringOvershoots()
    {
        var track = new SpringTrack(0);
        track.AnimateTo(100, new SpringSpec(0.5, 0.35), time: 0);
        double max = 0;
        for (double time = 0; time < 3; time += 1 / 240.0)
        {
            max = Math.Max(max, track.Value(time));
        }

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

        // A negative bounce is overdamped: slower to arrive than none, never past it.
        var overdamped = new SpringTrack(0);
        overdamped.AnimateTo(1, new SpringSpec(0.5, -0.5), 0);
        await Assert.That(1 - overdamped.Value(0.5)).IsGreaterThan(1 - track.Value(0.5));
        await Assert.That(overdamped.Value(3)).IsLessThanOrEqualTo(1.0000001);
    }

    public static IEnumerable<double> RefreshRates() => [30, 60, 90, 120, 144, 165, 240];

    // A variable refresh rate: each frame anywhere from 48 to 240 Hz.
    private const double Variable = 0;

    public static IEnumerable<double> RefreshRatesAndVariable() => [.. RefreshRates(), Variable];

    [Test]
    [MethodDataSource(nameof(RefreshRatesAndVariable))]
    public async Task SampledValuesAreIndependentOfRefreshRate(double hz)
    {
        // Same command timeline sampled at different display rates must agree at every sample:
        // values depend only on absolute time, never on how many frames were rendered.
        var spec = new SpringSpec(0.5, 0.3);
        var reference = Timeline(spec);
        var track = new SpringTrack(0);
        bool retargeted = false;
        var random = new Random(42);
        track.AnimateTo(200, spec, 0);
        double maxDiff = 0, maxSettledDiff = 0;
        for (double time = 0; time < 2;)
        {
            if (!retargeted && time >= 0.137)
            {
                track.AnimateTo(-50, spec, 0.137);
                retargeted = true;
            }

            track.Update(time);
            double diff = Math.Abs(track.Value(time) - reference(time));
            if (track.IsActive)
            {
                maxDiff = Math.Max(maxDiff, diff);
            }
            else
            {
                maxSettledDiff = Math.Max(maxSettledDiff, diff);
            }

            double rate = hz == Variable ? 48 + random.NextDouble() * (240 - 48) : hz;
            time += 1 / rate;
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
            double time = 0;
            while (track.Update(time))
            {
                time += 1 / hz;
            }

            settleTimes.Add(time);
        }
        // Each rate detects rest on its first frame after the analytic settle time: spread ≤ one 30 Hz frame.
        await Assert.That(settleTimes.Max() - settleTimes.Min()).IsLessThanOrEqualTo(1 / 30.0 + 1e-9);
    }

    private static Func<double, double> Timeline(SpringSpec spec)
    {
        // Reference: 0 -> 200 at t=0, retarget to -50 at t=0.137.
        var original = new SpringTrack(0);
        original.AnimateTo(200, spec, 0);
        var retargeted = original;
        retargeted.AnimateTo(-50, spec, 0.137);
        return time => time < 0.137 ? original.Value(time) : retargeted.Value(time);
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
        const double Tolerance = 1e-6;
        double right = track.Value(tr + Tolerance);
        await Assert.That(Math.Abs(right - xBefore - vBefore * Tolerance)).IsLessThan(1e-3);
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
            double time = frame * dt;
            if (frame % 3 == 0)
            {
                double stamp = time - dt * 0.5;
                track.Sample(stamp, out double x0, out double v0);
                track.AnimateTo(rng.NextDouble() * 1000 - 500, spec, stamp);
                track.Sample(stamp, out double x1, out double v1);
                maxJump = Math.Max(maxJump, Math.Abs(x1 - x0));
                maxVelocityJump = Math.Max(maxVelocityJump, Math.Abs(v1 - v0));
            }

            track.Update(time);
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
        var track = new SpringTrack(0) { RestDelta = CushtyUI.Compositing.Compositor.ColorRestDelta };
        track.AnimateTo(1, new SpringSpec(0.15, 0), 0);
        double time = 0, last = 0;
        while (track.IsActive && time < 2)
        {
            time += 1 / 240.0;
            last = track.Value(time);
            track.Update(time);
        }

        await Assert.That(track.IsActive).IsFalse();
        await Assert.That(1 - last).IsLessThan(0.5 / 255 + 1e-9);
        // About 201 ms; a quarter-step threshold took about 220 ms.
        await Assert.That(time).IsLessThan(0.205);
    }

    [Test]
    public async Task DecayStartsAtFullSpeedAndKeepsItsTimeConstant()
    {
        var spec = CushtyUI.Motion.SpringSpec.Decay(0.028);
        CushtyUI.Motion.Spring.Evaluate(spec, 1, 0, 0.028, out double x, out _);
        await Assert.That(x).IsEqualTo(Math.Exp(-1)).Within(0.02);
        CushtyUI.Motion.Spring.Evaluate(spec, 1, 0, 1.0 / 240, out x, out _);
        await Assert.That(x).IsLessThan(0.9); // a spring from rest would still be above 0.95
    }
}
