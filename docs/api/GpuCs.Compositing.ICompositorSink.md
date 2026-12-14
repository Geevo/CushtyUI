# ICompositorSink

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Interface: Destination for compositor commands (the app→render queue, or a compositor directly in tests).

- `void Send(in CompositorCommand command)`
