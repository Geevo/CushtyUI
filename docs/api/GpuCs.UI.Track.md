# Track

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: A grid column or row: a fixed size in logical px, `Track.Auto` (fits the largest child in it, spanning children included) or a fraction (`Fr`) of the space left after the others.

- `Track(TrackKind Kind, float Value)`: A grid column or row: a fixed size in logical px, `Track.Auto` (fits the largest child in it, spanning children included) or a fraction (`Fr`) of the space left after the others.
- `static Track Auto { get; }`
- `TrackKind Kind { get; init; }`
- `float Value { get; init; }`
- `void Deconstruct(out TrackKind Kind, out float Value)`
- `static Track Fr(float fraction = 1)`
- `static Track Px(float px)`
