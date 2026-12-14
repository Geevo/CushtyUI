# CommandAttribute

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `Attribute`: Makes `NameCommand` for this method, a `Command` that calls it: a property for a method with no parameters, or one taking a `UiContext`, and a method taking the value for one with a value (after the context, if it takes one). The class must be `partial`.

- `CommandAttribute()`
