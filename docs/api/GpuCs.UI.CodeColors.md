# CodeColors

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Struct: The colours code is highlighted in, one for each `CodeToken`.

- `CodeColors(ColorF Plain, ColorF Keyword, ColorF String, ColorF Number, ColorF Comment, ColorF Function, ColorF Type, ColorF Punctuation)`: The colours code is highlighted in, one for each `CodeToken`.
- `ColorF Comment { readonly get; set; }`
- `ColorF Constant { readonly get; init; }`: `true`, `false` and `null` in data (JSON, YAML, TOML); unset, they take `CodeColors.Number`'s colour, as the literals they are.
- `ColorF Function { readonly get; set; }`
- `readonly bool IsSet { get; }`: Whether explicit syntax colours have been configured.
- `ColorF Keyword { readonly get; set; }`
- `ColorF Number { readonly get; set; }`
- `ColorF Operator { readonly get; init; }`: Operators (`=>`, `*`); unset, they take `CodeColors.Punctuation`'s colour.
- `ColorF Plain { readonly get; set; }`
- `ColorF Property { readonly get; init; }`: Keys in data (JSON, YAML, TOML); unset, they take `CodeColors.Plain`'s colour.
- `ColorF Punctuation { readonly get; set; }`
- `ColorF String { readonly get; set; }`
- `ColorF Type { readonly get; set; }`
- `readonly void Deconstruct(out ColorF Plain, out ColorF Keyword, out ColorF String, out ColorF Number, out ColorF Comment, out ColorF Function, out ColorF Type, out ColorF Punctuation)`
- `static CodeColors For(Theme theme)`: GitHub's colours, light and dark, with the theme's text for plain code.
- `readonly ColorF Of(CodeToken token)`
