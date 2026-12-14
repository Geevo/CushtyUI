# TreeRenderer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Static class: Shared virtualised tree builder used by both `GpuCs.Components` (`TreeView`) and the built-in `Inspector` so there is a single implementation of row layout, selection styling, and chevron motion.

- `Element<TMsg> Render<TMsg>(Ui<TMsg> ui, TreeState state, TreeRow[] rows, int count, TMsg changed, string callerFile = "", int callerLine = 0, string callerMember = "")`: Renders a virtualised tree over `rows`[0..`count`).
