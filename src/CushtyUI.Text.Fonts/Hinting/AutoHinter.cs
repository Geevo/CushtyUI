// Follows FreeType 2.14.3's src/autofit/afloader.c (af_loader_load_glyph) and the parts of src/base/ftobjs.c's
// FT_Load_Glyph round it that light auto-hinting runs (FreeType License; David Turner, Robert Wilhelm and Werner
// Lemberg).

namespace CushtyUI.Text.Fonts;

/// <summary>
/// FreeType's auto-hinter in light mode, for one font: loads a glyph's outline scaled and fitted vertically to the
/// pixel grid, as FT_Load_Glyph with FT_LOAD_TARGET_LIGHT gives it where the auto-hinter runs, and without
/// FT_LOAD_RENDER. What it learns of the font (blue zones, standard widths, each glyph's script) it keeps, so a
/// glyph after the first of its script costs only its own hinting, and once warm loading allocates nothing.
/// </summary>
internal sealed class AutoHinter(IHintingFont font)
{
    private readonly FaceGlobals _globals = new(font);
    private readonly GlyphHints _hints = new();

    public IHintingFont Font { get; } = font;

    /// <summary>
    /// The writing system glyph <paramref name="glyph"/> is hinted in, once its style's metrics are made.
    /// </summary>
    public WritingSystem WritingSystemOf(uint glyph) =>
        _globals.GetMetrics(glyph) is { } metrics
            ? AutoHinterTables.Styles[metrics.Style].System
            : WritingSystem.Dummy;

    /// <summary>
    /// Whether FreeType auto-hints under this 16.16 transform: none but slants and turns by quarter turns, so
    /// the hinted dimension stays vertical or horizontal.
    /// </summary>
    public static bool HintsUnder(long xx, long xy, long yx, long yy) => (yx == 0 && xx != 0) || (xx == 0 && yx != 0);

    /// <summary>
    /// Loads glyph <paramref name="glyph"/> hinted at the size given by its 16.16 scales from font units to 26.6
    /// pixels (FT_Size_Metrics' x_scale and y_scale), into <paramref name="into"/>: the outline in 26.6, its
    /// metrics, advance, linear advances and side bearing deltas. False where FreeType's gives an error, and
    /// then what <paramref name="into"/> holds is not to be used.
    /// </summary>
    public bool LoadGlyph(uint glyph, long xScale, long yScale, GlyphOutline into)
    {
        StyleMetrics? metrics = _globals.GetMetrics(glyph);
        if (metrics is null)
        {
            return false;
        }

        var scaler = new HintScaler { XScale = xScale, YScale = yScale };
        metrics.Scale(scaler);
        metrics.InitializeHints(_hints);
        if (!Font.LoadUnscaled(glyph, into))
        {
            return false;
        }

        into.LsbDelta = 0;
        into.RsbDelta = 0;
        long pp1x = _hints.XDelta;
        long pp2x = FixedMath.MulFix(into.Metrics.HoriAdvance, _hints.XScale) + _hints.XDelta;
        if (into.PointCount != 0)
        {
            if (!metrics.Apply(glyph, _hints, into))
            {
                return false;
            }

            // Light mode keeps whole pixel advances and says how far the sides moved.
            long unroundedLeft = pp1x;
            long unroundedRight = pp2x;
            pp1x = FixedMath.PixRound(unroundedLeft);
            pp2x = FixedMath.PixRound(unroundedRight);
            into.LsbDelta = pp1x - unroundedLeft;
            into.RsbDelta = pp2x - unroundedRight;
        }

        SetHintedMetrics(into, metrics, pp1x, pp2x);
        into.AdvanceX = into.Metrics.HoriAdvance;
        into.AdvanceY = 0;
        into.LinearHoriAdvance = FixedMath.MulDiv(into.LinearHoriAdvance, xScale, 64);
        into.LinearVertAdvance = FixedMath.MulDiv(into.LinearVertAdvance, yScale, 64);
        return true;
    }

    /// <summary>The Hint_Metrics part of af_loader_load_glyph: the metrics of the hinted outline.</summary>
    private static void SetHintedMetrics(GlyphOutline outline, StyleMetrics metrics, long pp1x, long pp2x)
    {
        ref GlyphMetrics slot = ref outline.Metrics;
        long verticalX = FixedMath.MulFix(slot.VertBearingX - slot.HoriBearingX, metrics.Scaler.XScale);
        long verticalY = FixedMath.MulFix(slot.VertBearingY - slot.HoriBearingY, metrics.Scaler.YScale);
        if (pp1x != 0)
        {
            outline.Translate(-pp1x, 0);
        }

        outline.GetControlBox(out long xMin, out long yMin, out long xMax, out long yMax);
        xMin = FixedMath.PixFloor(xMin);
        yMin = FixedMath.PixFloor(yMin);
        xMax = FixedMath.PixCeil(xMax);
        yMax = FixedMath.PixCeil(yMax);
        slot.Width = unchecked(xMax - xMin);
        slot.Height = unchecked(yMax - yMin);
        slot.HoriBearingX = xMin;
        slot.HoriBearingY = yMax;
        slot.VertBearingX = FixedMath.PixFloor(unchecked(xMin + verticalX));
        slot.VertBearingY = FixedMath.PixFloor(unchecked(yMax + verticalY));
        if (slot.HoriAdvance != 0)
        {
            slot.HoriAdvance = pp2x - pp1x;
        }

        slot.VertAdvance = FixedMath.MulFix(slot.VertAdvance, metrics.Scaler.YScale);
        slot.HoriAdvance = FixedMath.PixRound(slot.HoriAdvance);
        slot.VertAdvance = FixedMath.PixRound(slot.VertAdvance);
    }

    /// <summary>
    /// What FT_Load_Glyph does after hinting under a transform set by FT_Set_Transform (a 16.16 matrix and a
    /// 26.6 delta) that isn't the identity with no delta: the outline is transformed and moved, and the advance
    /// transformed.
    /// </summary>
    public static void Transform(GlyphOutline outline, long xx, long xy, long yx, long yy, long deltaX, long deltaY)
    {
        bool identity = xx == 0x10000 && xy == 0 && yx == 0 && yy == 0x10000;
        if (identity && deltaX == 0 && deltaY == 0)
        {
            return;
        }

        outline.Transform(xx, xy, yx, yy);
        outline.Translate(deltaX, deltaY);
        long advanceX = outline.AdvanceX;
        long advanceY = outline.AdvanceY;
        outline.AdvanceX = FixedMath.MulFix(advanceX, xx) + FixedMath.MulFix(advanceY, xy);
        outline.AdvanceY = FixedMath.MulFix(advanceX, yx) + FixedMath.MulFix(advanceY, yy);
    }
}
