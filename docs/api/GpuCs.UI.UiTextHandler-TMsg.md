# UiTextHandler<TMsg>

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: Formats `ui.Text($"...")` directly into the `Ui` character arena.

- `UiTextHandler(int literalLength, int formattedCount, Container<TMsg> container)`
- `UiTextHandler(int literalLength, int formattedCount, Element<TMsg> element)`
- `UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host)`
- `UiTextHandler(int literalLength, int formattedCount, IUiHost<TMsg> host, IFormatProvider? provider)`
- `UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui)`
- `UiTextHandler(int literalLength, int formattedCount, Ui<TMsg> ui, IFormatProvider? provider)`
- `void AppendFormatted(ReadOnlySpan<char> value)`
- `void AppendFormatted(string? value)`
- `void AppendFormatted<T>(T value)`
- `void AppendFormatted<T>(T value, string? format)`
- `void AppendLiteral(string value)`
