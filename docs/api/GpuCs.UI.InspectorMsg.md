# InspectorMsg

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: An inspector's message: what was asked, and for `InspectorAct.Go` the element to go to.

- `InspectorMsg(InspectorAct Act, int Id = -1)`: An inspector's message: what was asked, and for `InspectorAct.Go` the element to go to.
- `InspectorAct Act { get; init; }`
- `int Id { get; init; }`
- `void Deconstruct(out InspectorAct Act, out int Id)`
