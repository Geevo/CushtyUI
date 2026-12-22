namespace GpuCs.UI;

/// <summary>
/// A gradient fill's shape: linear along an angle, radial from the centre (to the corners or to the edges), diagonal
/// stripes, or a checkerboard. <see cref="Ring"/> isn't a fill: it draws an arc along the inside of the element's edge.
/// </summary>
public enum GradientKind : byte
{
    None,
    Linear,
    Radial,
    RadialToEdges,
    Stripes,
    Checker,
    /// <summary>
    /// An arc with round ends, as wide as the stripe width, along the inside of the edge of the element's largest
    /// centred square: clockwise from 12 o'clock through the angle (360 is all the way round), its colour going from
    /// the fill to the gradient's other colour along it. The rest of the box is left clear; a round border as wide
    /// draws the track under it. The angle springs like any gradient's.
    /// </summary>
    Ring,
    /// <summary>
    /// One slice of a ring or a pie chart: as <see cref="Ring"/>, but from an angle of its own and with square ends.
    /// </summary>
    RingSlice,
}

internal static class GradientKinds
{
    /// <summary>Draws an arc along the element's edge rather than filling its box.</summary>
    public static bool IsRing(this GradientKind kind) => kind is GradientKind.Ring or GradientKind.RingSlice;
}
