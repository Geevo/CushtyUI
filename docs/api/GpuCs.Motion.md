# GpuCs.Motion

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [AnimationClock](GpuCs.Motion.AnimationClock.md), abstract class: The single time source for animation.
- [ManualAnimationClock](GpuCs.Motion.ManualAnimationClock.md), sealed class, from `AnimationClock`: Deterministic clock for tests and offline rendering.
- [Spring](GpuCs.Motion.Spring.md), static class: Closed-form solution of x'' + 2ζω₀x' + ω₀²x = 0 (unit mass) where x is the displacement from the target.
- [SpringSpec](GpuCs.Motion.SpringSpec.md), readonly struct: A damped harmonic spring described the way designers think about it: a perceptual `SpringSpec.Duration` (seconds) and a `SpringSpec.Bounce` in [-1, 1).
- [SpringTrack](GpuCs.Motion.SpringTrack.md), struct: One animated scalar channel.
- [SystemAnimationClock](GpuCs.Motion.SystemAnimationClock.md), sealed class, from `AnimationClock`: Real-time monotonic clock backed by `Stopwatch`.
