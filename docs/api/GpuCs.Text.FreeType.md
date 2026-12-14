# GpuCs.Text.FreeType

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

- [FontLibrary](GpuCs.Text.FreeType.FontLibrary.md), sealed class: The set of fonts an app can use, memory-mapped once and shared read-only by the application-thread shaper and the render-thread rasterizer (each keeps its own FreeType/HarfBuzz objects, so neither needs locks).
- [FreeTypeRasterizer](GpuCs.Text.FreeType.FreeTypeRasterizer.md), sealed class: FreeType rasterization (light hinting, 8-bit coverage, subpixel pen offsets).
- [HarfBuzzShaper](GpuCs.Text.FreeType.HarfBuzzShaper.md), sealed class: HarfBuzz shaping with HarfBuzz's built-in OpenType font functions, plus the steps around it: the bidi algorithm (SheenBidi), splitting a paragraph into runs of one direction, script and font (falling back to other fonts for characters the requested one lacks), and line-break opportunities (libunibreak).
- [UiFontFiles](GpuCs.Text.FreeType.UiFontFiles.md), record: The files of an app's own UI faces (`CreateDefault`): ids 0 to 4.
