# SpringSpec

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Readonly struct: A damped harmonic spring described the way designers think about it: a perceptual `SpringSpec.Duration` (seconds) and a `SpringSpec.Bounce` in [-1, 1). Bounce 0 is critically damped, > 0 overshoots, < 0 is over-damped. Mass is fixed at 1; stiffness = (2π/duration)², damping ratio ζ = 1 - bounce (bounce ≥ 0) or 1 / (1 + bounce) (bounce < 0).

- `SpringSpec(double duration, double bounce = 0)`
- `double Bounce { get; }`
- `static SpringSpec Bouncy { get; }`: Visible, playful overshoot.
- `double Damping { get; }`
- `double Duration { get; }`
- `double Omega { get; }`: Undamped angular frequency ω₀ = √stiffness.
- `static SpringSpec Smooth { get; }`: Smooth, no overshoot. Good default for layout changes.
- `static SpringSpec Snappy { get; }`: Quick with a hint of overshoot. Good for direct manipulation feedback.
- `double Stiffness { get; }`
- `double Zeta { get; }`: Damping ratio ζ.
- `static SpringSpec Decay(double timeConstant)`: A fade that starts at full speed and slows as it lands, the way a light goes out: an exponential with time constant `timeConstant` (seconds; about 63% of the way there after one, 95% after three). A spring from rest eases in, holding near where it started for a while; this one doesn't. Made as a heavily over-damped spring (ζ = 5), whose fast part is gone within a few hundredths of the time constant.
