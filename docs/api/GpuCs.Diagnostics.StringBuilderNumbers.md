# StringBuilderNumbers

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Diagnostics](GpuCs.Diagnostics.md). Static class: Allocation-free number formatting into a `StringBuilder`. Interpolated appends (`sb.Append($"{x:F2}")`) allocated 24 B per numeric hole in measurements here; TryFormat into a stack buffer allocates nothing.

- `StringBuilder AppendNumber<T>(this StringBuilder builder, T value, string? format = null, int width = 0)`
