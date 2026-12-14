# TextEditor

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Sealed class: The editable state behind a `TextField`: text, caret, selection, IME composition and undo history. The application owns it (it is app state, like any other) and passes it to `ui.TextField(editor)` every render; the element tree routes keyboard, text and pointer input to the focused one. Every buffer is reused, so editing allocates nothing once its buffers have reached their high-water marks.

- `TextEditor(int capacity = 64)`: The editable state behind a `TextField`: text, caret, selection, IME composition and undo history. The application owns it (it is app state, like any other) and passes it to `ui.TextField(editor)` every render; the element tree routes keyboard, text and pointer input to the focused one. Every buffer is reused, so editing allocates nothing once its buffers have reached their high-water marks.
- `TextEditor(string text)`
- `int Anchor { get; private set; }`
- `bool CanRedo { get; }`
- `bool CanUndo { get; }`
- `int Caret { get; private set; }`: Caret position (UTF-16 index). The selection runs between `TextEditor.Anchor` and the caret.
- `bool EnterSends { get; set; }`: In a `TextEditor.Multiline` editor, Enter is the app's (its `OnKey`: send a message, run a command) and Shift+Enter starts a new line, as in a chat's message box. Off, Enter starts a new line.
- `TextFilter Filter { get; set; }`: Which characters typing and pasting put in (`SetText` takes anything).
- `bool HasSelection { get; }`
- `bool KeepsUndo { get; set; }`: False: no undo history is kept, and what there was is forgotten (its characters cleared). A password field turns it off, so what was typed and deleted doesn't stay in memory.
- `int Length { get; }`
- `int MaxLength { get; set; }`: Characters beyond this are not inserted.
- `static int MaxUndo = 500`: Undo steps kept; the oldest are forgotten beyond this.
- `bool Multiline { get; set; }`: Newlines are kept (Enter inserts one). Single-line fields turn pasted line breaks into spaces.
- `ReadOnlySpan<char> Preedit { get; }`: Uncommitted IME composition shown at the caret (not part of `TextEditor.Text`).
- `int PreeditCursor { get; private set; }`: Cursor inside the composition (UTF-16 index into `TextEditor.Preedit`).
- `ReadOnlySpan<char> SelectedText { get; }`
- `int SelectionEnd { get; }`
- `int SelectionStart { get; }`
- `bool Suggesting { get; set; }`: A list of suggestions is open for the text at the caret (a message box's commands or files): Up, Down, Enter and Tab go to the field's `OnKey`, to move through the list and pick from it, rather than moving the caret, starting a line or leaving the field. Escape goes there too, as it does to any field with an `OnKey`. Turn it off when the list closes.
- `ReadOnlySpan<char> Text { get; }`: The text (a view of a reused buffer: copy it if you keep it).
- `int TextVersion { get; private set; }`: Bumped only when `TextEditor.Text` changes.
- `string Value { get; set; }`: The text as a string, for app code (validation, saving, sending). It is made once per change of the text and kept, so reading it again allocates nothing; `TextEditor.Text` never allocates. Setting it is `SetText`: the caret goes to the end and the undo history is forgotten.
- `int Version { get; private set; }`: Bumped by every change to text, caret, selection or composition.
- `static bool Accepts(TextFilter filter, char character)`: True if `character` passes `filter`.
- `void DeleteBackward(bool word = false)`: Backspace: deletes the selection, else the character (or with `word`, the word) before the caret.
- `void DeleteForward(bool word = false)`: Delete: deletes the selection, else the character (or word) after the caret.
- `void Insert(ReadOnlySpan<char> text)`: Types `text` over the selection. Consecutive typing undoes word by word.
- `void Move(CaretMove move, bool extend = false)`
- `void MoveTo(int index, bool extend = false)`
- `static int NextStop(ReadOnlySpan<char> text, int index)`: The grapheme cluster boundary after `index` in `text`.
- `static int NextWordStart(ReadOnlySpan<char> text, int index)`: Start of the word after the one at `index`, like Ctrl+Right on Windows and Linux: past the rest of this word and the spaces after it, stopping at the start of the next line.
- `static int NormalizeNewlines(Span<char> text)`: Turns each CRLF and lone CR in `text` into LF, in place, and returns the new length: Windows' clipboard holds CRLF, which SDL hands on as it is, so a paste would keep a CR on each line.
- `static int PreviousStop(ReadOnlySpan<char> text, int index)`: The grapheme cluster boundary before `index` in `text`.
- `bool Redo()`
- `void ReplaceSpelling(in Misspelling misspelling, string replacement)`: Replaces a misspelled word with `replacement` (a suggestion), as one undo step.
- `void Select(int anchor, int caret)`
- `void SelectAll()`
- `void SelectWord(int index)`: Selects the word (or run of spaces/punctuation) around `index`.
- `void SetPreedit(ReadOnlySpan<char> text, int cursor)`: Sets the IME composition (shown at the caret, replacing the selection on commit). Empty ends it.
- `void SetText(ReadOnlySpan<char> text)`: Replaces everything, puts the caret at the end and forgets the undo history.
- `static int SnapStop(ReadOnlySpan<char> text, int index)`: The grapheme cluster boundary nearest at or before `index` (i itself if it is one).
- `Misspelling? SpellingAt(int index)`: The misspelled word at (or just before) `index`, with up to five suggestions; null if that word is spelled right, or the field isn't checked. For a context menu: pass the caret, or the index under the press.
- `bool Undo()`
- `static (int Start, int End) WordAt(ReadOnlySpan<char> text, int index)`: The word, or run of spaces or punctuation, around `index` within its line, by Unicode's word boundaries (`WordBoundaries`), as a double-click takes it on this platform.
- `static (int Start, int End) WordAt(ReadOnlySpan<char> text, int index, WordStyle style)`: The word, or run of spaces or punctuation, around `index` within its line, as a double-click takes it in `style`: on Windows a word takes the spaces after it.
- `static int WordEnd(ReadOnlySpan<char> text, int index)`: End of the word after `index` (skipping spaces first), like Option+Right.
- `int WordEnd(int index)`: End of the word after `index` (skipping spaces first), like Option+Right.
- `static int WordRight(ReadOnlySpan<char> text, int index)`: Where Ctrl+Right (Option+Right on macOS) goes from `index` on this platform.
- `static int WordRight(ReadOnlySpan<char> text, int index, WordStyle style)`: Where Ctrl+Right, Option+Right on macOS, goes from `index` in a style.
- `int WordRight(int index)`: Where Ctrl+Right (Option+Right on macOS) goes from `index` on this platform.
- `static int WordStart(ReadOnlySpan<char> text, int index)`: Start of the word before `index` (skipping spaces first), like Ctrl+Left.
- `int WordStart(int index)`: Start of the word before `index` (skipping spaces first), like Ctrl+Left.
