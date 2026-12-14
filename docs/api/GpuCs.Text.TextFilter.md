# TextFilter

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Enum: Which characters a `TextEditor` takes (typed, pasted or dropped); others are left out.

- `Hex`: Hexadecimal digits and `#`: a colour being typed.
- `None`: Anything.
- `Number`: Digits, a sign and a decimal point or comma: a number being typed.
