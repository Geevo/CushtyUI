# FontId

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text](GpuCs.Text.md). Readonly struct: Index of a font registered with the host's font library. 0 = regular, 1 = bold by convention.

- `FontId(int Value)`: Index of a font registered with the host's font library. 0 = regular, 1 = bold by convention.
- `static FontId Bold { get; }`
- `static FontId BoldItalic { get; }`
- `static FontId Italic { get; }`: Registered by `FontLibrary.CreateDefault` (the regular font if no italic is found).
- `static FontId Monospace { get; }`: The system's monospace face, registered by `FontLibrary.CreateDefault` (Noto Sans Mono, Liberation Mono, DejaVu Sans Mono, Consolas or Menlo; the regular font where none is found): for code, checksums and columns of figures, as CSS's `ui-monospace`.
- `static FontId MonospaceBold { get; }`: The monospace family's bold, registered by `FontLibrary.CreateDefault` (its regular where it has none).
- `static FontId MonospaceBoldItalic { get; }`
- `static FontId MonospaceItalic { get; }`: The monospace family's italic (its regular leaned where it has none, as Noto Sans Mono).
- `static FontId Regular { get; }`
- `int Value { get; init; }`
- `void Deconstruct(out int Value)`
- `FontId WithBold()`: The bold counterpart of the default fonts, keeping the family: the UI's or the monospace one (other fonts become `FontId.Bold`).
- `FontId WithItalic()`: The italic counterpart of the default fonts, keeping the family: the UI's or the monospace one (other fonts are returned unchanged).
