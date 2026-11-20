namespace GpuCs.UI;

/// <summary>
/// A switch drawn otherwise than the theme's: its track <see cref="Width"/> by <see cref="Height"/> (fully rounded),
/// a knob <see cref="Knob"/> across inset <see cref="Inset"/> from the track's edge, and their colours on and off.
/// A colour left at its default takes the theme's (the accent and track, the knob colour). The switch keeps a target
/// of at least 24 px round a small track, without filling it on hover unless <see cref="HoverFill"/> is given.
/// </summary>
public sealed record SwitchStyle
{
    public float Width { get; init; } = 36;

    public float Height { get; init; } = 20;

    public float Knob { get; init; } = 16;

    public float Inset { get; init; } = 2;

    public ColorF On { get; init; }

    public ColorF Off { get; init; }

    public ColorF KnobOn { get; init; }

    public ColorF KnobOff { get; init; }

    public ColorF HoverFill { get; init; }
}
