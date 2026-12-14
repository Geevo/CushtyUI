# Toast

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Readonly struct: One toast as `ToastState` holds it.

- `Toast(int Id, string Text, NoticeKind Kind, string? Action, double Timeout)`: One toast as `ToastState` holds it.
- `string? Action { get; init; }`: Its action button's label (such as "Undo"), or null for none.
- `int Id { get; init; }`: What `Show` returned.
- `NoticeKind Kind { get; init; }`: Its colour and icon; an `NoticeKind.Error` doesn't time out.
- `string Text { get; init; }`: What it says.
- `double Timeout { get; init; }`: Seconds it stays while not hovered or focused; 0 or less, until closed.
- `void Deconstruct(out int Id, out string Text, out NoticeKind Kind, out string? Action, out double Timeout)`
