# SampleWindow

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Sealed class: A fixed-capacity sample window with allocation-free percentile queries.

- `SampleWindow(int capacity = 4096)`: A fixed-capacity sample window with allocation-free percentile queries.
- `int Count { get; private set; }`
- `void Add(double value)`
- `void Clear()`
- `Percentiles Compute()`
