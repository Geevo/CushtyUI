# ISemanticActions

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Interface: What an assistive technology (a screen reader, a test driver) can do to elements, by visual id. Called on the app thread between event batches; each returns false if the element is gone or can't do it.

- `bool Activate(int visualId)`: Does what a click does: presses a button or menu item, toggles a checkbox or switch.
- `bool Expand(int visualId, bool expand)`: Expands (true) or collapses (false) an expandable element: a click on it if it is in the other state.
- `bool Focus(int visualId)`: Moves keyboard focus to a focusable element.
- `bool ReplaceText(int visualId, int start, int end, string text)`: Replaces a text field's characters from `start` to `end` (UTF-16) with `text`, as typing or deleting there would: an undoable edit that keeps the rest, formatting included. False if it isn't a text field.
- `bool ScrollIntoView(int visualId)`: Scrolls each scroller the element is in so it shows (AT-SPI's ScrollTo, UIA's ScrollIntoView).
- `bool Select(int visualId, int anchor, int caret)`: Sets a text field's selection (UTF-16 indexes; equal for a plain caret).
- `bool SelectItem(int visualId, bool selected)`: Adds a list's item to its selection (true) or takes it out (false), the rest kept, as Ctrl+click does on a table's row (UIA's AddToSelection and RemoveFromSelection). False if its list selects one item only.
- `bool SetText(int visualId, string text)`: Replaces a text field's text (an undoable edit).
- `bool SetValue(int visualId, double value)`: Sets a slider's value (clamped and stepped as the slider does).
- `bool Step(int visualId, int steps)`: Moves a slider or other stepped control one step forward (+1) or back (-1), as an arrow key would.
