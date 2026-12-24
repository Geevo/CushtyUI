namespace CushtyUI.Text.Fonts;

/// <summary>
/// A face as the auto-hinter reads a font: its Unicode character map, and each glyph's outline and horizontal
/// metrics in font units, at the face's design coordinates. The vertical metrics are left 0: they move only a
/// hinted glyph's vertical bearings, which nothing here draws with.
/// </summary>
internal sealed class FaceHintingFont(FontFace face) : IHintingFont
{
    private readonly FontGlyphOutline _outline = new();

    // Advances are read into an outline of their own, so the last glyph loaded keeps its overlap flag.
    private readonly FontGlyphOutline _advance = new();

    public int UnitsPerEm => face.UnitsPerEm;

    public int GlyphCount => face.GlyphCount;

    public bool HasUnicodeMap =>
        face.SelectedCharacterMap >= 0
        && face.CharacterMaps[face.SelectedCharacterMap].Kind == FontEncoding.Unicode;

    /// <summary>Whether the glyph loaded last says its contours overlap (<see cref="FontGlyphOutline.Overlap"/>).
    /// </summary>
    public bool Overlap => _outline.Overlap;

    public uint GlyphOf(uint character) => HasUnicodeMap ? face.GlyphIndex(character) : 0;

    public uint NextCharacter(uint character, out uint glyph)
    {
        glyph = 0;
        return HasUnicodeMap ? face.NextCharacter(character, out glyph) : 0;
    }

    public bool LoadUnscaled(uint glyph, GlyphOutline into)
    {
        if (face.LoadGlyph(glyph, _outline) != FontError.None)
        {
            return false;
        }

        into.Resize(_outline.Points, _outline.Contours);
        _outline.X.CopyTo(into.X);
        _outline.Y.CopyTo(into.Y);
        _outline.Tags.CopyTo(into.Tags);
        ReadOnlySpan<ushort> ends = _outline.ContourEnds;
        for (int contour = 0; contour < ends.Length; contour++)
        {
            into.ContourEnds[contour] = ends[contour];
        }

        into.Metrics = new GlyphMetrics
        {
            Width = _outline.Width,
            Height = _outline.Height,
            HoriBearingX = _outline.BearingX,
            HoriBearingY = _outline.BearingY,
            HoriAdvance = _outline.HorizontalAdvance,
        };
        into.LinearHoriAdvance = _outline.LinearHorizontalAdvance;
        into.LinearVertAdvance = 0;
        into.AdvanceX = _outline.HorizontalAdvance;
        into.AdvanceY = 0;
        into.LsbDelta = 0;
        into.RsbDelta = 0;
        return true;
    }

    // With HVAR, FreeType's tt_get_advances gives hmtx's advance varied by it: the linear advance.
    public bool TryGetAdvance(uint glyph, out long advance)
    {
        advance = 0;
        if (face.LoadGlyph(glyph, _advance) != FontError.None)
        {
            return false;
        }

        advance = _advance.LinearHorizontalAdvance;
        return true;
    }
}
