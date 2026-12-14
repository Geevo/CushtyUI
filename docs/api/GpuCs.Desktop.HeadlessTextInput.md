# HeadlessTextInput

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Desktop](GpuCs.Desktop.md). Sealed class: Text input for a headless host: records what the app asked for and keeps an in-memory clipboard.

- `HeadlessTextInput()`
- `bool Active { get; private set; }`
- `RectF Area { get; private set; }`
- `float CaretX { get; private set; }`
- `string Clipboard { get; set; }`
- `string ClipboardHtml { get; set; }`: The clipboard's HTML, beside `HeadlessTextInput.Clipboard` ("" when only plain text was put there).
- `PointerCursor Cursor { get; private set; }`: The pointer shape the app last asked for.
- `string PrimarySelection { get; set; }`: The primary selection: what the app last offered, or what a test put there as another app would. Kept as characters, so offering it allocates nothing.
- `int GetClipboardHtml(ref char[] buffer)`
- `int GetClipboardText(ref char[] buffer)`
- `int GetPrimarySelection(ref char[] buffer)`
- `void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)`
- `void SetClipboardText(ReadOnlySpan<char> text)`
- `void SetCursor(PointerCursor cursor)`
- `void SetPrimarySelection(ReadOnlySpan<char> text)`
- `void SetTextInputArea(RectF area, float caretX)`
- `void StartTextInput()`
- `void StopTextInput()`
