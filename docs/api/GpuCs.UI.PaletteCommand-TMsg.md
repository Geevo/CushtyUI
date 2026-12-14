# PaletteCommand<TMsg>

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One command in a `CommandPalette`: its name, what taking it sends, and how it's shown and found.

- `PaletteCommand(string Name, TMsg Run, string? Group = null, KeyChord Shortcut = default(KeyChord), VectorPath? Icon = null, string? Keywords = null, string? Detail = null)`: One command in a `CommandPalette`: its name, what taking it sends, and how it's shown and found.
- `string? Detail { get; init; }`: Shown faint at the row's end, before its keys: a session's "5m ago". Not searched; read after the name where there's no group.
- `string? Group { get; init; }`: Shown muted beside the name, "View".
- `VectorPath? Icon { get; init; }`: Drawn before the name.
- `string? Keywords { get; init; }`: Other words it's found by, "wrap lines soft": matched as the name is, ranked after it.
- `string Name { get; init; }`: What it's called and found by, "Toggle word wrap".
- `TMsg Run { get; init; }`: Sent when it's taken (Enter on it, or a click).
- `KeyChord Shortcut { get; init; }`: Shown at the row's end as the keys that run it elsewhere; the palette doesn't bind it.
- `void Deconstruct(out string Name, out TMsg Run, out string? Group, out KeyChord Shortcut, out VectorPath? Icon, out string? Keywords, out string? Detail)`
