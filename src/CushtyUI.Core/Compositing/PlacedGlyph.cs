namespace CushtyUI.Compositing;

/// <summary>A glyph of a text visual's run, as it's sent to the compositor and kept there.</summary>
internal struct PlacedGlyph
{
    /// <summary>The glyph's id in the run's font.</summary>
    public uint Glyph;
    /// <summary>From where the visual starts, on the baseline, logical px.</summary>
    public float X, Y;
    /// <summary>Its own colour, 0xRRGGBB + 1, or 0 for the visual's text colour (whose alpha it takes).</summary>
    public uint Ink;
}
