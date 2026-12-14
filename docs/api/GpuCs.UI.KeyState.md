# KeyState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Class: A key pressed while an element with `OnKey`, or something inside it, has the focus. The innermost handler runs first, then its ancestors', then shortcuts and the app's `OnKeyDown`. A key counts as handled unless `Update` (or `OnKey`) sets `KeyState.Handled` to false: then it goes on to the next one. Tab and Shift+Tab always move the focus and never come here, so a control can't trap it.

- `KeyState()`
- `bool Handled { get; set; }`: True when the message is delivered; set it to false to pass the key on.
- `int Key { get; internal set; }`: The key (`Keys`).
- `KeyModifiers Modifiers { get; internal set; }`
- `bool Repeat { get; internal set; }`: Held down: the system is repeating it.
- `bool Is(int key, KeyModifiers modifiers = None)`: True when this is `key` with exactly `modifiers`.
- `protected bool OnKey()`: Runs after the fields are filled, before the message goes to `Update`. Return false for a key this control doesn't use: no message is sent and the key goes on.
