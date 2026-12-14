# ColorState

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Sealed class: App-owned state of a `ColorField`: keep one instance per field and pass it on every render. The colour is kept as hue, saturation and brightness (so the hue stays put while the colour is grey) and alpha. The tree opens and closes the picker itself and delivers the field's message whenever the colour changes.

- `ColorState(ColorF color, bool alpha = false)`
- `float Alpha { get; }`: Opacity, 0 to 1 (1 without an alpha slider).
- `SliderState AlphaSliderState { get; }`: Slider state controlling the alpha channel (0..1).
- `float Brightness { get; private set; }`: Brightness (HSV value), 0 to 1.
- `ColorF Color { get; }`: The colour.
- `bool HasAlpha { get; }`: The picker has an alpha slider.
- `TextEditor Hex { get; }`: The hex text being edited (#RRGGBB, or #RRGGBBAA with alpha).
- `float Hue { get; }`: Hue in degrees, 0 to 360.
- `SliderState HueSliderState { get; }`: Slider state controlling the hue channel (0..360).
- `bool IsOpen { get; internal set; }`: The picker is open.
- `float Saturation { get; private set; }`: Saturation, 0 to 1.
- `void Close()`: Closes the picker.
- `bool Commit()`: Reads the hex text: a colour sets it; anything else puts the hex of the colour back.
- `static ColorF FromHsv(float hue, float saturation, float brightness, float alpha = 1)`: A colour from hue (degrees), saturation and brightness (0 to 1).
- `bool Set(ColorF color)`: Sets the colour; true if it changed. A grey keeps the hue it had.
- `void SyncHex()`: Syncs the hex editor text to the current colour when the editor is not focused.
- `static bool TryParseHex(ReadOnlySpan<char> text, bool alpha, out ColorF color)`: Reads #RGB, #RRGGBB or (with `alpha`) #RRGGBBAA, with or without the #.
- `static int WriteHex(ColorF color, bool alpha, Span<char> dest)`: Writes #RRGGBB (or #RRGGBBAA) into `dest` (9 chars at most); returns the length.
