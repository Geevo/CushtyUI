# ChipState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class, from `ComboState`: App-owned state of a `ChipField`: the chips, and the text being typed for the next one with its suggestions (as `ComboState`). Enter, a comma or taking a suggestion makes the text a chip; Backspace in an empty text selects the last chip and again removes it; Left and Right move between chips.

- `ChipState()`
- `bool AllowDuplicates { get; set; }`: Whether the same chip (ignoring case) may be added twice. Off: it's refused.
- `List<string> Chips { get; }`: The chips, in order. The app may change it between renders.
- `string Refused { get; internal set; }`: The chip last refused as already there (for `ComboEvent.ChipRefused`).
- `string Removed { get; internal set; }`: The chip last removed (for `ComboEvent.ChipRemoved`).
- `int SelectedChip { get; internal set; }`: The chip selected by Backspace or the arrows (the next Backspace removes it), or -1. It follows its chip when the app changes `ChipState.Chips`: with one before it removed it's one less, and with it removed, -1.
- `string RemoveButtonLabel(string label)`: Cached accessible name (`"Remove ..."`) for a chip's remove button.
