namespace GpuCs.UI;

// What a search found, shown where it is: the glow Reveal lights it with.
public static partial class UiComponents
{
    /// <summary>How long <c>Reveal</c> keeps its glow on what it shows before it fades, in seconds.</summary>
    public const double FoundSeconds = 1.6;

    /// <summary>
    /// The glow <c>Reveal</c> lights what a search found with: a soft ring of the accent just outside it, which over
    /// a text with no fill of its own tints it too.
    /// </summary>
    public static BoxShadow FoundGlow(Theme theme) =>
        new(0, 0, 8, theme.Accent.WithAlpha(0.6f), Spread: 4);
}
