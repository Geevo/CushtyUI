# OpensAttribute

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `Attribute`: Marks a call that opens the container it makes, so what follows goes in it until its `using` ends (`Row`, a Card, a Table). Such a call returns a `Container`, the only type a `using` takes; the analyzer's GPUCS009 finds one made with no `using` to close it. For a helper of your own that returns a container still open, put it on the helper.

- `OpensAttribute()`
