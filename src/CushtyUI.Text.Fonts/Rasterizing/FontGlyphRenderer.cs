// The folder groups the rasteriser; the namespace is the project's, as the other font code shares it.
#pragma warning disable IDE0130

// Follows FreeType 2.14.3's FT_Set_Char_Size and FT_Request_Metrics, and the path FT_Load_Glyph takes with
// FT_LOAD_RENDER | FT_LOAD_TARGET_LIGHT under a transform set by FT_Set_Transform (src/base/ftobjs.c), FreeType
// License; David Turner, Robert Wilhelm and Werner Lemberg.

namespace CushtyUI.Text.Fonts;

/// <summary>
/// Renders one face's glyphs at a size, as FreeType does with FT_Set_Char_Size at 72 dpi, FT_Set_Transform and
/// FT_Load_Glyph with FT_LOAD_RENDER | FT_LOAD_TARGET_LIGHT: a TrueType glyph auto-hinted in light mode, a CFF one
/// by the CFF hinter, then leaned and moved by the transform and rendered to 8-bit coverage. What it learns of the
/// face it keeps, so set the face's design coordinates before making it; once its buffers have grown, rendering
/// allocates nothing. A slant keeps the auto-hinter on, as FT_Load_Glyph's does. With
/// <see cref="GlyphHinting.Instructions"/> a TrueType glyph is hinted by the font's own instructions instead, where
/// it has them and the size is whole pixels; a face whose glyphs only come right by them (old CJK fonts that place
/// strokes by instructions) always is. Not thread safe.
/// </summary>
public sealed class FontGlyphRenderer
{
    private readonly FontFace _face;
    private readonly FaceHintingFont? _font;
    private readonly AutoHinter? _hinter;
    private readonly GlyphHinting _hinting;
    private readonly bool _tricky;
    private InstructionHinter? _instructions;
    private bool _instructionsChecked;
    private readonly GlyphOutline _hinted = new();
    private readonly FontGlyphOutline _cff = new();
    private OutlinePoint[] _points = new OutlinePoint[64];
    private int[] _ends = new int[16];

    // The size last asked for, in 26.6 pixels, and its scale and pixels per em as FT_Request_Metrics sets them.
    private long _height = -1;
    private long _scale;
    private int _ppem;

    /// <summary>
    /// A renderer for <paramref name="face"/>, at its design coordinates as they are now, its TrueType glyphs hinted
    /// as <paramref name="hinting"/> says.
    /// </summary>
    public FontGlyphRenderer(FontFace face, GlyphHinting hinting = GlyphHinting.Light)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
        _hinting = hinting;
        _tricky = InstructionHinter.IsTrickyFamily(face.FamilyName);
        if (face.OutlineFormat == FontOutlineFormat.TrueType)
        {
            _font = new FaceHintingFont(face);
            _hinter = new AutoHinter(_font);
        }
    }

    /// <summary>The face rendered.</summary>
    public FontFace Face => _face;

    /// <summary>
    /// Renders glyph <paramref name="glyph"/> at <paramref name="pixelSize"/> pixels per em, leaned by
    /// <paramref name="slant"/> (the transform's xy, 16.16: 0 upright) and moved right by
    /// <paramref name="offsetX"/> pixels. False where FreeType's FT_Load_Glyph gives an error; a glyph with no
    /// outline (a space) renders empty.
    /// </summary>
    /// <param name="bitmap">The coverage, valid until <paramref name="rasterizer"/> renders again.</param>
    public bool TryRender(
        uint glyph, float pixelSize, long slant, float offsetX, OutlineRasterizer rasterizer, out GlyphBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(rasterizer);
        bitmap = default;
        if ((_face.FaceFlags & FontFaceFlags.Scalable) == 0 || !SetSize(pixelSize))
        {
            return false;
        }

        long deltaX = (long)MathF.Round(offsetX * 64);
        bool overlap;
        int points;
        int contours;
        if (_hinter is not null)
        {
            InstructionHinter? instructions = Instructions();
            if (instructions is not null && instructions.LoadGlyph(glyph, _hinted))
            {
                overlap = instructions.Overlap;
            }
            else if (_hinter.LoadGlyph(glyph, _scale, _scale, _hinted))
            {
                overlap = _font!.Overlap;
            }
            else
            {
                return false;
            }

            points = _hinted.PointCount;
            contours = _hinted.ContourCount;
            Grow(points, contours);
            Place(_hinted.X.AsSpan(0, points), _hinted.Y.AsSpan(0, points), slant, deltaX);
            _hinted.ContourEnds.AsSpan(0, contours).CopyTo(_ends);
        }
        else
        {
            if (_face.LoadHintedGlyph(glyph, _scale, _scale, _cff) != FontError.None)
            {
                return false;
            }

            points = _cff.Points;
            contours = _cff.Contours;
            overlap = false;
            Grow(points, contours);
            Place(_cff.X, _cff.Y, slant, deltaX);
            ReadOnlySpan<ushort> ends = _cff.ContourEnds;
            for (int contour = 0; contour < contours; contour++)
            {
                _ends[contour] = ends[contour];
            }
        }

        ReadOnlySpan<byte> tags = _hinter is not null ? _hinted.Tags.AsSpan(0, points) : _cff.Tags;
        var outline = new OutlineSpans(
            _points.AsSpan(0, points), tags, _ends.AsSpan(0, contours), overlap: overlap);
        return rasterizer.Render(outline, _ppem, out bitmap) == RasterError.None;
    }

    // The font's instructions set to the size, where they're asked for and can hint it, or the font is one whose
    // glyphs are built by them: null for light hinting.
    private InstructionHinter? Instructions()
    {
        if (!_tricky && (_hinting != GlyphHinting.Instructions || (_height & 63) != 0))
        {
            return null;
        }

        if (!_instructionsChecked)
        {
            _instructionsChecked = true;
            InstructionHinter? hinter = InstructionHinter.Create(_face);
            _instructions = hinter is { HasInstructions: true } ? hinter : null;
        }

        return _instructions is not null && _instructions.SetSize(_height) ? _instructions : null;
    }

    // FT_Set_Char_Size(face, 0, height, 72, 72): a nominal request, at least a pixel, scaled by the em.
    private bool SetSize(float pixelSize)
    {
        long height = Math.Max(64, (long)MathF.Round(pixelSize * 64));
        if (height == _height)
        {
            return _ppem > 0;
        }

        _height = height;
        int unitsPerEm = _face.UnitsPerEm;
        long ppem = (height + 32) >> 6;
        if (unitsPerEm <= 0 || ppem > ushort.MaxValue)
        {
            _ppem = 0;
            return false;
        }

        _scale = FixedMath.DivFix(height, unitsPerEm);
        _ppem = (int)ppem;
        return true;
    }

    private void Grow(int points, int contours)
    {
        if (_points.Length < points)
        {
            _points = new OutlinePoint[Math.Max(points, _points.Length * 2)];
        }

        if (_ends.Length < contours)
        {
            _ends = new int[Math.Max(contours, _ends.Length * 2)];
        }
    }

    // FT_Outline_Transform by (1 slant / 0 1) then FT_Outline_Translate, as the smooth renderer's transform_glyph.
    private void Place(ReadOnlySpan<long> xs, ReadOnlySpan<long> ys, long slant, long deltaX)
    {
        Span<OutlinePoint> points = _points.AsSpan(0, xs.Length);
        for (int point = 0; point < points.Length; point++)
        {
            long x = xs[point];
            long y = ys[point];
            if (slant != 0)
            {
                x = unchecked(x + FixedMath.MulFix(y, slant));
            }

            points[point] = new OutlinePoint(unchecked((int)(x + deltaX)), unchecked((int)y));
        }
    }
}
