# ComboEvent

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What last happened to a combo box or chip field (see `ComboState.Event`).

- `ChipAdded`: A chip field gained a chip (the last in `ChipState.Chips`).
- `ChipRefused`: A chip field was asked for a chip it has: `ChipState.Refused` is its text, left in the field.
- `ChipRemoved`: A chip field lost a chip: `ChipState.Removed` is its text.
- `Committed`: Text that isn't a suggestion was accepted (Enter, or focus leaving): `ComboState.Value`.
- `Edited`: The text was edited: filter the suggestions for `ComboState.Editor`'s text.
- `None`
- `Picked`: A suggestion was taken: `ComboState.Picked` is its index, `ComboState.Value` its text.
