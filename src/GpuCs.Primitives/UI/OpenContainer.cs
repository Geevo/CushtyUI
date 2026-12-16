namespace GpuCs.UI;

/// <summary>
/// What the innermost open container is (<see cref="Ui{TMsg}.Parent"/>), for a control that adapts to the one it is
/// described in.
/// </summary>
/// <param name="Roving">How arrow keys move focus among its items.</param>
/// <param name="Direction">The axis it lays its children along.</param>
/// <param name="ChildCount">How many children it has been given so far this render.</param>
/// <param name="TabLook">How it looks, when it is a tab list.</param>
/// <param name="AccentPill">Whether it is a segmented control whose pill is filled with the accent.</param>
/// <param name="FixedHeight">Its fixed height in logical px, or null when auto/fractional.</param>
/// <param name="Part">The control part of the open container, if any.</param>
/// <param name="Tag">What <see cref="Element{TMsg}.Tag"/> put on it, if anything.</param>
public readonly record struct OpenContainer(
    Roving Roving,
    Axis Direction,
    int ChildCount,
    TabLook TabLook,
    bool AccentPill,
    float? FixedHeight = null,
    ControlPart Part = ControlPart.None,
    object? Tag = null);
