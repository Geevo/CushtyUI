# ColorF

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs](GpuCs.md). Readonly struct: Straight (non-premultiplied) RGBA colour, components in 0..1, sRGB-encoded.

- `ColorF(float R, float G, float B, float A = 1)`: Straight (non-premultiplied) RGBA colour, components in 0..1, sRGB-encoded.
- `float A { get; init; }`
- `float B { get; init; }`
- `static ColorF Black { get; }`
- `float G { get; init; }`
- `float Luminance { get; }`: WCAG's relative luminance of the colour, 0 for black to 1 for white, ignoring alpha.
- `float R { get; init; }`
- `static ColorF Transparent { get; }`
- `static ColorF White { get; }`
- `float Contrast(ColorF other)`: WCAG's contrast ratio between this colour and `other`, 1 to 21, ignoring alpha: text wants 4.5, or 3 from 24 px or for a control's edge.
- `void Deconstruct(out float R, out float G, out float B, out float A)`
- `static ColorF FromOklab(float lightness, float greenRed, float blueYellow, float alpha = 1)`: A colour from Oklab (see `ToOklab`), clamped into sRGB.
- `static ColorF FromRgb(uint rgb, float alpha = 1)`
- `static ColorF Hex(ReadOnlySpan<char> text)`: "#rgb", "#rrggbb" or "#rrggbbaa" (the # is optional); throws `FormatException` otherwise.
- `ColorF Mix(ColorF other, float amount)`: A step `amount` (0 to 1) from this colour towards `other`, in sRGB as CSS's color-mix does by default.
- `static ColorF Over(ColorF under, ColorF top)`: `top` laid over `under`: the hover or pressed look of a filled control, `ColorF.Over(theme.Accent, theme.Hover)`, as the built-in buttons do it.
- `ColorF ReadableOn(ColorF background, float minContrast = 4.5)`: This colour, as little lighter or darker as it takes to reach `minContrast` against `background`, keeping its hue and chroma in Oklab: the accent as text on a dark page, a tag's colour on its own tint, an avatar's fill under white initials (`fill.ReadableOn(ColorF.White)`). A colour that already reads is returned as it is; one that can't reach it either way comes back as black or white, whichever is further.
- `(float L, float A, float B, float Alpha) ToOklab()`: The colour in Oklab: lightness 0 to 1, and the a and b axes (about -0.4 to 0.4), with its alpha.
- `Vector4 ToVector4()`
- `static bool TryParseHex(ReadOnlySpan<char> text, bool alpha, out ColorF color)`: Reads #RGB, #RRGGBB or (with `alpha`) #RRGGBBAA, with or without the #.
- `static bool TryParseHex(ReadOnlySpan<char> text, out ColorF color)`: Reads "#rgb", "#rrggbb" or "#rrggbbaa", with or without the #.
- `ColorF WithAlpha(float alpha)`: This colour with another alpha.
- `static int WriteHex(ColorF color, bool alpha, Span<char> dest)`: Writes #RRGGBB (or #RRGGBBAA) into `dest` (9 chars at most); returns the length.
