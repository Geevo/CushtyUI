# SvgViewBox

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Imaging](GpuCs.Imaging.md). Static class: SVG that states its size but no viewBox. Browsers take percentages (a background `rect width="100%"`, as mail often draws) against the stated size; SDL3_image's nanosvg takes them against the viewBox, finds none and draws nothing. Giving such an SVG the viewBox its size implies draws it as a browser does.

- `byte[]? Add(ReadOnlySpan<byte> data)`: The SVG with `viewBox="0 0 width height"` added, or null when it isn't SVG, already has a viewBox, or doesn't state its width and height in plain numbers or px.
