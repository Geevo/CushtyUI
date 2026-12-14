# TableDensity

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Enum: How close a `TableState`'s rows sit: their height, and the header's and the cells' padding.

- `Compact`: Rows of 24 px, cells padded 6 px: more rows in the room, for a dense list.
- `Large`: Rows of 40 px, cells padded 12 px: room for a control in a cell, or a touch screen.
- `Standard`: Rows of 28 px, cells padded 8 px each side.
