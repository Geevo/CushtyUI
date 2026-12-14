# PointerCursor

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Enum: Shapes of the mouse pointer.

- `Crosshair`: A crosshair, for picking a point precisely.
- `Default`
- `Grab`: An open hand, over something that can be picked up and dragged (the pointing hand where the system has none).
- `Grabbing`: A closed hand, while something is dragged (the move arrows where the system has none).
- `Move`: Arrows in four directions: something moves freely.
- `NotAllowed`: A circle with a slash: this can't be done here.
- `Pointer`: A pointing hand, over a link or something that acts on a click.
- `Progress`: Working in the background: the app still takes input.
- `ResizeDiagonalDown`: Arrows from top left to bottom right.
- `ResizeDiagonalUp`: Arrows from bottom left to top right.
- `ResizeHorizontal`: Left and right arrows: over a divider or column edge that moves sideways.
- `ResizeVertical`: Up and down arrows: over a divider that moves up and down.
- `Text`: An I-beam, over text that can be edited.
- `Wait`: Busy: the app can't take input now.
