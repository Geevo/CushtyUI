# Command

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: What a click, a change or a key does: a method of a page, and the value it's called with. Mark the method `[Command]` and the build makes the command for it, `SaveCommand` for `Save()` and `SelectCommand(section)` for `Select(Section section)`; a control takes it where it took a message, `ui.Button(SaveCommand, "Save")`, `.OnClick(SelectCommand(section))`. An app whose messages are commands derives from `UiApp`, which calls each one as it comes.

- `bool IsSet { get; }`: Whether this is a command or the default value, which does nothing.
- `string? Name { get; }`: The method this command calls, as `Named` gave it; null for one never named.
- `static Command ForApp<TApp, TValue>(Action<TApp, UiContext, TValue> handler, TValue value)`: A command for the app itself, whichever instance runs it: a bridge from an app's own messages, `implicit operator Command(Msg msg) => Command.ForApp<MyApp, Msg>(Handle, msg)`.
- `void Invoke(UiContext ui, object app)`: Calls the command. `app` is the target of a command made by `ForApp`. The default command does nothing.
- `static THandler Named<THandler>(THandler handler, string name)`: Gives `handler` a name a report can use, `InboxPage.Archive`; the build does it for each `[Command]` method, once, as its handler is made.
- `static Command Of<TTarget, TFirst, TSecond>(TTarget target, Action<TTarget, TFirst, TSecond> handler, TFirst first, TSecond second)`: A command that calls `handler` on `target` with two values: together up to 8 bytes (two ints), or one a reference and the other up to 8 bytes.
- `static Command Of<TTarget, TFirst, TSecond>(TTarget target, Action<TTarget, UiContext, TFirst, TSecond> handler, TFirst first, TSecond second)`: A command that calls `handler` on `target` with the window's context and two values, as `Of`.
- `static Command Of<TTarget, TValue>(TTarget target, Action<TTarget, TValue> handler, TValue value)`: A command that calls `handler` on `target` with `value`.
- `static Command Of<TTarget, TValue>(TTarget target, Action<TTarget, UiContext, TValue> handler, TValue value)`: A command that calls `handler` on `target` with the window's context and `value`.
- `static Command Of<TTarget>(TTarget target, Action<TTarget, UiContext> handler)`: A command that calls `handler` on `target` with the window's context.
- `static Command Of<TTarget>(TTarget target, Action<TTarget> handler)`: A command that calls `handler` on `target`.
- `TValue Value<TValue>()`: The value the command carries, read back as `TValue` (a test, a drop target).
