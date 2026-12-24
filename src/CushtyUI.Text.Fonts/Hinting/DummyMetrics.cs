// Follows FreeType 2.14.3's src/autofit/afdummy.c (FreeType License; David Turner, Robert Wilhelm and Werner
// Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>The dummy writing system: glyphs are scaled and not hinted.</summary>
internal sealed class DummyMetrics(FaceGlobals globals, int style) : StyleMetrics(globals, style)
{
    /// <summary>The dummy style has nothing to work out.</summary>
    public override int Initialize() => 0;

    /// <summary>af_dummy_hints_init.</summary>
    public override void InitializeHints(GlyphHints hints)
    {
        hints.Rescale(this);
        hints.XScale = Scaler.XScale;
        hints.YScale = Scaler.YScale;
        hints.XDelta = Scaler.XDelta;
        hints.YDelta = Scaler.YDelta;
    }

    /// <summary>af_dummy_hints_apply: the outline scaled through the hints and back.</summary>
    public override bool Apply(uint glyph, GlyphHints hints, GlyphOutline outline)
    {
        hints.Reload(outline);
        hints.Save(outline);
        return true;
    }
}
