# HarfBuzzShaper

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.Text.FreeType](GpuCs.Text.FreeType.md). Sealed class: HarfBuzz shaping with HarfBuzz's built-in OpenType font functions, plus the steps around it: the bidi algorithm (SheenBidi), splitting a paragraph into runs of one direction, script and font (falling back to other fonts for characters the requested one lacks), and line-break opportunities (libunibreak). One instance per thread; allocates nothing once its buffers have grown.

- `bool LastParagraphRtl { get; private set; }`
- `bool SupportsBidi { get; }`: False when SheenBidi could not be loaded: all text is then laid out left to right.
- `static bool SupportsDictionaryBreaking { get; }`: False when ICU could not be loaded: Thai, Lao, Khmer and Myanmar then break only at spaces.
- `bool SupportsLineBreaking { get; }`: False when libunibreak could not be loaded: lines then break at spaces only.
- `bool SupportsThaiBreaking { get; }`: False when ICU could not be loaded: Thai then breaks only at spaces.
- `bool CanRender(uint codepoint, FontId font)`: Whether a registered font has a glyph for `codepoint` (directly or by fallback).
- `void Dispose()`
- `DecorationMetrics GetDecorationMetrics(FontId font, float size)`
- `FontMetrics GetMetrics(FontId font, float size)`
- `void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)`
- `bool RefreshFonts()`: See `RefreshFallbacks`.
- `int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)`
- `int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)`
- `int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs)`
