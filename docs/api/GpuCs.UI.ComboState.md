# ComboState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: App-owned state of a `ComboBox`: keep one instance per field and pass it on every render with the suggestions for its text, which the app filters. Typing delivers the field's message with `ComboState.Event``ComboEvent.Edited` and opens the list; Down and Up move through it while the text keeps the focus, and Enter or a click takes a suggestion into the text. Escape closes the list, and with it closed clears the text.

- `ComboState(bool mustMatch = false)`: App-owned state of a `ComboBox`: keep one instance per field and pass it on every render with the suggestions for its text, which the app filters. Typing delivers the field's message with `ComboState.Event``ComboEvent.Edited` and opens the list; Down and Up move through it while the text keeps the focus, and Enter or a click takes a suggestion into the text. Escape closes the list, and with it closed clears the text.
- `int Active { get; internal set; }`: The suggestion the keyboard is on (Enter takes it), or -1 while the keys are in the text.
- `TextEditor Editor { get; }`: The text being typed.
- `ComboEvent Event { get; internal set; }`: What happened last.
- `bool IsOpen { get; internal set; }`: The list of suggestions is open (it shows when there are any).
- `bool MustMatch { get; set; }`: Only a suggestion can be accepted; other text goes back to `ComboState.Value`.
- `int Picked { get; internal set; }`: The index, in the suggestions of that render, of the suggestion last taken; -1 for free text.
- `string Value { get; private set; }`: The accepted text: the last suggestion taken or free text committed.
- `void BindSuggestions(IReadOnlyList<string> suggestions)`: Binds the current render's filtered suggestions and clamps `ComboState.Active`.
- `void Close()`: Closes the list.
- `void SetValue(string value)`: Sets the text and the accepted value, without an event.
