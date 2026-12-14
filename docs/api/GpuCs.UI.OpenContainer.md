# OpenContainer

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: What the innermost open container is (`Ui.Parent`), for a control that adapts to the one it is described in.

- `OpenContainer(Roving Roving, Axis Direction, int ChildCount, TabLook TabLook, bool AccentPill, float? FixedHeight = null, ControlPart Part = None)`: What the innermost open container is (`Ui.Parent`), for a control that adapts to the one it is described in.
- `bool AccentPill { get; init; }`: Whether it is a segmented control whose pill is filled with the accent.
- `int ChildCount { get; init; }`: How many children it has been given so far this render.
- `Axis Direction { get; init; }`: The axis it lays its children along.
- `float? FixedHeight { get; init; }`: Its fixed height in logical px, or null when auto/fractional.
- `ControlPart Part { get; init; }`: The control part of the open container, if any.
- `Roving Roving { get; init; }`: How arrow keys move focus among its items.
- `TabLook TabLook { get; init; }`: How it looks, when it is a tab list.
- `void Deconstruct(out Roving Roving, out Axis Direction, out int ChildCount, out TabLook TabLook, out bool AccentPill, out float? FixedHeight, out ControlPart Part)`
