# ScrollFollowMode

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Compositing](GpuCs.Compositing.md). Enum: Looping motions the compositor runs by itself (a spinner turning, an indeterminate progress bar sliding, typing dots bouncing in turn).

- `Children`: Its children move with it, as the scroller's own do: a table's header over its body.
- `PinEnd`: It stays at the scroller's end: a column pinned at the end.
- `PinStart`: It stays at the scroller's start however far that scrolls: a column pinned at the start.
- `Sticky`: Down the scroller's other axis: it scrolls until it reaches the scroller's top (the first limit, how far down the content it's laid out), is held there, and goes on once it has been held as far as the second limit (its section's end): a group's header.
- `Under`: It scrolls, clipped to between the columns pinned at the start and those at the end.
