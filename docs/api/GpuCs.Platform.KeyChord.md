# KeyChord

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Readonly struct: A key with modifiers, for `Shortcut(...)`: "Ctrl+S" is `new KeyChord(Keys.S, KeyModifiers.Ctrl)`. Matches a key press with exactly these modifiers.

- `KeyChord(int Key, KeyModifiers Modifiers = None)`: A key with modifiers, for `Shortcut(...)`: "Ctrl+S" is `new KeyChord(Keys.S, KeyModifiers.Ctrl)`. Matches a key press with exactly these modifiers.
- `bool IsNone { get; }`
- `int Key { get; init; }`
- `KeyModifiers Modifiers { get; init; }`
- `void Deconstruct(out int Key, out KeyModifiers Modifiers)`
- `int Format(Span<char> destination)`: Writes "Ctrl+Shift+S" into `destination` without allocating (32 chars is always enough) and returns its length: for menu rows.
- `bool Matches(int key, KeyModifiers modifiers)`
- `string ToAccelerator()`: GTK accelerator syntax, as AT-SPI reports key bindings: "<Control><Shift>s".
