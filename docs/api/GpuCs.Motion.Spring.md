# Spring

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Motion](GpuCs.Motion.md). Static class: Closed-form solution of x'' + 2ζω₀x' + ω₀²x = 0 (unit mass) where x is the displacement from the target. Evaluation depends only on elapsed time, never on frame rate or step size.

- `void Evaluate(in SpringSpec spec, double x0, double v0, double time, out double x, out double velocity)`: Evaluates displacement and velocity at time `time` (seconds since the spring started) given initial displacement `x0` and initial velocity `v0`.
