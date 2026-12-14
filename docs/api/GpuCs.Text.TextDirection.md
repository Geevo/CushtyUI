# TextDirection

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Enum: Which way a paragraph runs, as CSS's `direction`: set, or from its first strong character (`TextDirection.Auto`, as HTML's `dir="auto"`, so a line of Arabic runs and aligns right to left). A page's text takes the theme's, left to right unless set; a `TextStyle` made by hand is Auto.

- `Auto`
- `LeftToRight`
- `RightToLeft`
