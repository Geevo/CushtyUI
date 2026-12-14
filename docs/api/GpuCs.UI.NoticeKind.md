# NoticeKind

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: What a banner or toast tells: its colour, its icon and how it is announced.

- `Error`: Something that went wrong: read at once, as an alert. An error toast doesn't time out.
- `Info`: Information, in the accent colour; read politely.
- `Neutral`: Neither good nor bad, in the muted text colour: a badge for Away, Draft or Archived.
- `Success`: Something done; read politely.
- `Warning`: Something that asks for care; read politely.
