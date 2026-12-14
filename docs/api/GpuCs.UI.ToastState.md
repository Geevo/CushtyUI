# ToastState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned toasts for `Toasts`: keep one instance per window and pass it on every render. `Show` adds a toast; the element tree runs their timers (paused while the pointer is over the stack or the focus is in it), and each one that closes, times out or has its action pressed sets `ToastState.Event` and `ToastState.Target` and delivers the stack's message. Showing, closing and timing out allocate nothing once the toast list has grown (the strings are the app's).

- `ToastState(int maxVisible = 3)`: App-owned toasts for `Toasts`: keep one instance per window and pass it on every render. `Show` adds a toast; the element tree runs their timers (paused while the pointer is over the stack or the focus is in it), and each one that closes, times out or has its action pressed sets `ToastState.Event` and `ToastState.Target` and delivers the stack's message. Showing, closing and timing out allocate nothing once the toast list has grown (the strings are the app's).
- `int Count { get; private set; }`: Toasts held, waiting and leaving ones included.
- `ToastEvent Event { get; internal set; }`: What happened last: an action, a close or a timeout, to the toast `ToastState.Target`.
- `int FirstVisibleIndex { get; }`: Index of the oldest toast currently shown (skipping overflowed ones).
- `int MaxVisible { get; }`: How many toasts show at once.
- `int Target { get; internal set; }`: The id of the toast `ToastState.Event` happened to.
- `Toast this[int index] { get; }`: The toast at `index` (0 is the oldest).
- `bool Contains(int id)`: True while the toast `id` is held (showing, waiting or leaving).
- `bool Dismiss(int id)`: Closes the toast `id` (it shrinks away) without an event; false if it isn't showing.
- `Toast GetToast(int index)`: The toast at `index`.
- `bool HasEntered(int index)`: Whether the toast at `index` has completed its entry frame.
- `bool IsLeaving(int index)`: Whether the toast at `index` is currently animating out.
- `int Show(string text, NoticeKind kind = Info, string? action = null, double timeout = 5)`: Shows a toast below the others: `text` in `kind`'s colour, an action button labelled `action` if given, and a close button. It times out after `timeout` seconds (not counting while hovered or focused) unless it is an error or the timeout is 0. Returns its id.
