# CodeToken

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Enum: What a run of source code is, for colouring it.

- `Comment`
- `Constant`: A literal in data (JSON, YAML, TOML): `true`, `false` and `null`.
- `Function`: A name followed by an opening parenthesis: a call or a declaration.
- `Keyword`
- `Number`
- `Operator`: A run of operator characters: `=>`, `*`, `===`, `&&`.
- `Plain`
- `Property`: A key in data (JSON, YAML, TOML): the name before its `:` or `=`, quoted or not.
- `Punctuation`
- `String`
- `Type`: A name starting with a capital letter: a type, as most languages name them.
