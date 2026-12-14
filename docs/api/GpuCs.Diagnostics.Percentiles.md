# Percentiles

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Readonly struct: Percentile summary of a window of samples (milliseconds unless noted).

- `Percentiles(int Count, double P50, double P95, double P99, double Max)`: Percentile summary of a window of samples (milliseconds unless noted).
- `int Count { get; init; }`
- `double Max { get; init; }`
- `double P50 { get; init; }`
- `double P95 { get; init; }`
- `double P99 { get; init; }`
- `void AppendTo(StringBuilder builder)`: Same text as `ToString`, without allocating.
- `void Deconstruct(out int Count, out double P50, out double P95, out double P99, out double Max)`
