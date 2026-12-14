# SetsIdAttribute

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `Attribute`: Marks a call that gives the element it makes an id from its own arguments (`TableRow` by its row), so the analyzer's GPUCS004 doesn't ask for an `Id()` when it is made in a loop. For a helper of your own that makes one element and gives it an id, put it on the helper.

- `SetsIdAttribute()`
