# UiApp

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Abstract class, from `UiApp<Command>`: An app whose messages are `Command`s: each is called as it comes, and the window renders again.

- `protected UiApp()`
- `protected void Update(UiContext ui, Command command)`
