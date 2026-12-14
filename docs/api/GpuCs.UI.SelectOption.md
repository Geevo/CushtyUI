# SelectOption

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One option of a `Select`: a label, optionally a second line and an icon.

- `SelectOption(string Label, string? Secondary = null, VectorPath? Icon = null, bool Disabled = false)`: One option of a `Select`: a label, optionally a second line and an icon.
- `bool Disabled { get; init; }`
- `VectorPath? Icon { get; init; }`
- `string Label { get; init; }`
- `string? Secondary { get; init; }`
- `void Deconstruct(out string Label, out string? Secondary, out VectorPath? Icon, out bool Disabled)`
