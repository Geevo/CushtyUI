# SwitchStyle

Written by `dotnet run --project eng/ApiDocs` from the libraries' doc comments: change a comment, not this.

In [GpuCs.UI](GpuCs.UI.md). Record: A switch drawn otherwise than the theme's: its track `SwitchStyle.Width` by `SwitchStyle.Height` (fully rounded), a knob `SwitchStyle.Knob` across inset `SwitchStyle.Inset` from the track's edge, and their colours on and off. A colour left at its default takes the theme's (the accent and track, the knob colour). The switch keeps a target of at least 24 px round a small track, without filling it on hover unless `SwitchStyle.HoverFill` is given.

- `SwitchStyle()`
- `float Height { get; init; }`
- `ColorF HoverFill { get; init; }`
- `float Inset { get; init; }`
- `float Knob { get; init; }`
- `ColorF KnobOff { get; init; }`
- `ColorF KnobOn { get; init; }`
- `ColorF Off { get; init; }`
- `ColorF On { get; init; }`
- `float Width { get; init; }`
