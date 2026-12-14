# IUiHost<TMsg>

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Interface: A type that owns or borrows a `Ui` during a render pass, so interpolated string handlers such as `UiTextHandler` can write directly into its character arena with zero allocations.

- `Ui<TMsg> CurrentUi { get; }`: The active builder for the current render pass.
