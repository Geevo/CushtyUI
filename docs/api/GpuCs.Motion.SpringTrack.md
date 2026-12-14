# SpringTrack

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Struct: One animated scalar channel. Holds the analytic spring segment currently in flight; retargeting starts a new segment from the exact position and velocity of the old one at the retarget time, so motion is C¹-continuous no matter when or how often the target changes.

- `SpringTrack(double value)`: One animated scalar channel. Holds the analytic spring segment currently in flight; retargeting starts a new segment from the exact position and velocity of the old one at the retarget time, so motion is C¹-continuous no matter when or how often the target changes.
- `static double DefaultRestDelta = 0.001`: Position threshold (in the channel's units) below which the spring is considered settled.
- `bool IsActive { readonly get; private set; }`
- `double RestDelta { readonly get; set; }`: Settle threshold in channel units. Velocity threshold is derived from it.
- `double Target { readonly get; private set; }`
- `void AnimateTo(double target, in SpringSpec spec, double time)`: Animates toward `target` starting at `time`, preserving the current position and velocity at that instant.
- `readonly void Sample(double time, out double value, out double velocity)`: Samples position and velocity at absolute time `time` (seconds).
- `void Shift(double delta)`: Moves the value and the target by `delta` together, keeping any motion: content moving under a scroller that must hold its place.
- `void Snap(double value)`: Jumps to `value` with no motion.
- `bool Update(double time)`: Advances bookkeeping to `time`. Returns true while still moving; once the spring is within `SpringTrack.RestDelta` it snaps to the target and becomes inactive.
- `readonly double Value(double time)`
