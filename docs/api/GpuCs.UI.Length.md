# Length

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A width or height. Implicitly converts from a float (logical pixels).

- `Length(SizeKind Kind, float Value)`: A width or height. Implicitly converts from a float (logical pixels).
- `static Length Auto { get; }`
- `SizeKind Kind { get; init; }`
- `float Value { get; init; }`
- `void Deconstruct(out SizeKind Kind, out float Value)`
- `static Length Fill(float weight = 1)`
- `static Length Px(float value)`
