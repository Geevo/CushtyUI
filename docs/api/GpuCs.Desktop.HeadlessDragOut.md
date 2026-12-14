# HeadlessDragOut

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Sealed class: A drag out a headless app began: what it carries, and `End` to finish it as a target would, as the system does on another thread.

- `HeadlessDragOut(DragOutData data, Action<DragOutResult> ended)`: A drag out a headless app began: what it carries, and `End` to finish it as a target would, as the system does on another thread.
- `DragOutData Data { get; }`
- `DragOutResult? Result { get; private set; }`: How it ended, once it has.
- `void End(DragOutResult result)`: Ends the drag as a target that did `result` would, once.
