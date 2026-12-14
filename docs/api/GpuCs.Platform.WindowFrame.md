# WindowFrame

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Enum: Who draws a window's title bar and frame.

- `Custom`: None from the system: the app draws its title bar (`ui.TitleBar()` and `ui.WindowButtons()`). The window still moves, resizes from its edges, maximises on a double click of the bar and shows the system's window menu on a right click, as one with a system frame does.
- `System`: The system's title bar and frame.
