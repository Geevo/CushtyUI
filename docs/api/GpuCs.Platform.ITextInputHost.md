# ITextInputHost

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Platform](GpuCs.Platform.md). Interface: Text input services of the window (main thread): IME on/off, where the IME's candidate window goes, and the clipboard.

- `int GetClipboardHtml(ref char[] buffer)`: Reads HTML from the clipboard into `buffer`; returns the length, 0 when there is none.
- `int GetClipboardText(ref char[] buffer)`: Reads the clipboard into `buffer` (grown if needed); returns the length, 0 if empty.
- `int GetPrimarySelection(ref char[] buffer)`: Reads the primary selection into `buffer` (grown if needed); returns the length, 0 if empty.
- `void SetClipboard(ReadOnlySpan<char> text, ReadOnlySpan<char> html)`: Puts plain text and HTML on the clipboard together (apps that read HTML take it, others the text).
- `void SetClipboardText(ReadOnlySpan<char> text)`
- `void SetCursor(PointerCursor cursor)`: The pointer's shape over the window.
- `void SetPrimarySelection(ReadOnlySpan<char> text)`: Offers `text` as the primary selection, the text a middle click pastes on Linux: what was last selected, in this app or another. Nothing where there is none (Windows, macOS).
- `void SetTextInputArea(RectF area, float caretX)`: The focused field's area and the caret's x offset in it, in logical px: the IME puts its candidate window there.
- `void StartTextInput()`: Starts delivering `PlatformEventKind.TextInput`/`PlatformEventKind.TextEditing` (and shows an on-screen keyboard where there is one).
- `void StopTextInput()`
