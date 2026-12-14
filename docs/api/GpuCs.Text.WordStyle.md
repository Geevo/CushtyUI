# WordStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Enum: Which platform's word movement and selection a text field follows.

- `Linux`: Ctrl+Right to the next word's start; a double-click takes the word alone.
- `MacOS`: Option+Right to the end of the word; a double-click takes the word alone.
- `Windows`: Ctrl+Right to the next word's start; a double-click takes the word and the spaces after it.
