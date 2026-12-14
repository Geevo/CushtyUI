# WindowBounds

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Readonly struct: Where a window is and how big, in the units a window is opened with: its size in logical px, without a frame the system draws, and its top-left in screen coordinates, null where the platform doesn't say where windows are (Wayland). What an app saves to open the window there again next time.

- `WindowBounds(int? X, int? Y, int Width, int Height)`: Where a window is and how big, in the units a window is opened with: its size in logical px, without a frame the system draws, and its top-left in screen coordinates, null where the platform doesn't say where windows are (Wayland). What an app saves to open the window there again next time.
- `int Height { get; init; }`
- `int Width { get; init; }`
- `int? X { get; init; }`
- `int? Y { get; init; }`
- `void Deconstruct(out int? X, out int? Y, out int Width, out int Height)`
