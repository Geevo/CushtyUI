# SetsNothingForNoneAttribute

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `Attribute`: Marks a setter that, given false or null, leaves the element as if it hadn't been called: `.Center(centred)`, `.Fill(tint)` with a `ColorF?`. GPUCS010 suggests one of these in place of an `if` round the setter. A setter whose false says something of its own (`Wrap(false)` on a paragraph, `Shrink(false)`, `FocusRing(false)`) isn't marked.

- `SetsNothingForNoneAttribute()`
