# UiAppStats

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: What a `UiApp` has done so far, for benches and tests: its render passes, their time and allocations, and the hover and tooltip work the render thread caused. Read-only to the app.

- `UiAppStats()`
- `long AppRenderAllocatedBytes { get; internal set; }`: Of `UiAppStats.RenderAllocatedBytes`, what the app's own `Render` allocated (the rest is the tree: reconcile, layout, commands).
- `double AppRenderSeconds { get; internal set; }`: The time the app's own `Render` calls have taken so far, in seconds.
- `int HoverChangesFromScroll { get; internal set; }`: Hover refreshes that moved the hover to a different element.
- `int HoverRefreshes { get; internal set; }`: Hover re-hit-tests caused by render-thread scrolling (no re-render involved).
- `long LastUpdateAllocatedBytes { get; internal set; }`: Managed bytes allocated on the app thread by the last render + reconcile + layout pass.
- `double LastUpdateMs { get; internal set; }`: Wall time of the last render + reconcile + layout pass, in milliseconds.
- `long RenderAllocatedBytes { get; internal set; }`: Managed bytes allocated on the app thread by all render passes so far.
- `int RenderCount { get; internal set; }`: Number of render passes so far (scroll frames and springs never add to it).
- `int TooltipShownFor { get; internal set; }`: Visual id of the element whose tooltip is shown, or -1.
- `int WidthRequeries { get; internal set; }`: Passes described again because a container asked `Below` was laid out across a width it answered for.
- `int WindowShifts { get; internal set; }`: Re-renders caused by a virtualised list's realised window moving (scrolling a page, resizing).
