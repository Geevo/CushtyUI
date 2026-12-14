# PathVerb

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Enum: A segment kind of a `VectorPath`.

- `Close`: Closes the subpath with a line back to its start.
- `Cubic`: A cubic Bézier: two control points and the end point.
- `Line`: A line to one point.
- `Move`: Starts a subpath at one point.
