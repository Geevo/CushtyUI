namespace GpuCs.UI;

/// <summary>
/// A switch drawn otherwise than the theme's: its track <see cref="Width"/> by <see cref="Height"/> (fully rounded),
/// a knob <see cref="Knob"/> across inset <see cref="Inset"/> from the track's edge, and their colours on and off.
/// A colour left at its default takes the theme's (the accent and track, the knob colour). The switch keeps a target
/// of at least 24 px round a small track, without filling it on hover unless <see cref="HoverFill"/> is given.
/// </summary>
public sealed record SwitchStyle
{
    /// <summary>The track's width, logical px.</summary>
    public float Width { get; init; } = 36;

    /// <summary>The track's height, logical px.</summary>
    public float Height { get; init; } = 20;

    /// <summary>How far across the knob is, logical px.</summary>
    public float Knob { get; init; } = 16;

    /// <summary>From the track's edge to the knob, logical px.</summary>
    public float Inset { get; init; } = 2;

    /// <summary>The track's colour while it's on; unset, the theme's accent.</summary>
    public ColorF On { get; init; }

    /// <summary>The track's colour while it's off; unset, <see cref="Theme.Track"/>.</summary>
    public ColorF Off { get; init; }

    /// <summary>The knob's colour while it's on; unset, <see cref="Theme.Knob"/>.</summary>
    public ColorF KnobOn { get; init; }

    /// <summary>The knob's colour while it's off; unset, <see cref="Theme.Knob"/>.</summary>
    public ColorF KnobOff { get; init; }

    /// <summary>A tint behind the whole switch while the pointer is on it; unset, none.</summary>
    public ColorF HoverFill { get; init; }
}
