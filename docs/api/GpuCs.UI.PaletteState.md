# PaletteState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `CommandPalette`: whether it's open, what's typed in it and the commands taken lately. Keep one per window. `Open` it from a command (a button, a shortcut such as Ctrl+Shift+P) and `Close` it from the palette's close message; taking a command closes it.

- `PaletteState()`
- `int Active { get; }`: The command the keyboard is on (Enter takes it), as an index into `PaletteState.Matches`.
- `ComboState ComboState { get; }`: Underlying combo state used for keyboard navigation while the palette is open.
- `bool IsOpen { get; private set; }`: Whether it's shown.
- `string? LastTaken { get; private set; }`: The name of the command last taken, or null.
- `ReadOnlySpan<int> Matches { get; }`: The commands shown, as indexes into the list the palette was last given, best first: those taken lately, then the rest in order, while nothing is typed.
- `TextEditor Query { get; }`: What's typed: the commands are found by it.
- `static int RecentCount = 5`: Most commands taken lately that an empty palette lists first.
- `ReadOnlySpan<int> ShownCommands { get; }`: Indices of the currently matching commands, best first.
- `void Close()`: Hides the palette.
- `bool IsRecent(string name, string? group)`: Whether the command with `name` and `group` was recently used.
- `void Open()`: Shows the palette with nothing typed and the first command active.
- `void PrepareOpen<TMsg>(IReadOnlyList<PaletteCommand<TMsg>> commands)`: Filters `commands` if stale and prepares the open combo state.
- `static int Score(ReadOnlySpan<char> text, ReadOnlySpan<char> query, Span<bool> matched = default(Span<bool>))`: How well `query` matches `text`, ignoring case: below 0 if its letters don't all appear in order. The whole query at the start of a word ranks first, then anywhere, then its letters spread out, each better at the start of a word or next to the one before. `matched`, when as long as the text, says which letters matched.
- `void SyncClosed(object commands)`: Updates the bound command list while the palette is closed.
