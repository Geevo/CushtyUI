using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>A glyph's ink box at the font's scale, hb_glyph_extents_t: y up, the height negative.</summary>
internal record struct GlyphExtents(int XBearing, int YBearing, int Width, int Height);

public sealed partial class ShapingFont
{
    private FontGlyphOutline? _outline;
    private int _glyphTable = -1;
    private int _locationTable;
    private bool _longLocations;
    private int _glyphVariations = -1;

    /// <summary>
    /// A glyph's extents as HarfBuzz's own font functions give them, hb_ot_get_glyph_extents (Follows HarfBuzz
    /// 14.1.0's src/hb-ot-font.cc, src/OT/glyf/GlyphHeader.hh, src/OT/glyf/glyf.hh and src/hb-ot-cff1-table.cc,
    /// Old MIT License): glyf's header box with hmtx's bearing, or the box of the outline's points when varied or
    /// in CFF. Bitmap and colour glyphs are measured by their outlines.
    /// </summary>
    internal bool TryGetGlyphExtents(ReadOnlySpan<byte> data, uint glyph, out GlyphExtents extents)
    {
        extents = default;
        SfntDirectory? directory = Face.Directory;
        if (directory is null)
        {
            return false;
        }

        if (_glyphTable == -1)
        {
            FindGlyphTable(data, directory);
        }

        if (_glyphTable != OpenType.Null)
        {
            if (glyph >= (uint)GlyphCount)
            {
                return false;
            }

            if (!HasNonzeroCoordinates)
            {
                return TryGetHeaderExtents(data, glyph, out extents);
            }
        }
        else if (!directory.TryFind(SfntTag.Cff, out _) && !directory.TryFind(SfntTag.Cff2, out _))
        {
            return false;
        }

        _outline ??= new FontGlyphOutline();
        if (Face.LoadGlyph(glyph, _outline) != FontError.None)
        {
            return false;
        }

        return TryGetOutlineExtents(out extents);
    }

    // gvar.has_data: a table there with a major version.
    private bool HasGlyphVariations(ReadOnlySpan<byte> data)
    {
        if (_glyphVariations == -1)
        {
            bool found = Face.Directory is { } directory &&
                directory.TryFind(SfntTag.GlyphVariations, out SfntTable gvar) && gvar.Length >= 2 &&
                OpenType.U16(data, (int)gvar.Offset) != 0;
            _glyphVariations = found ? 1 : 0;
        }

        return _glyphVariations == 1;
    }

    // glyf's get_advance_with_var_unscaled: the varied phantom points' distance, half an em where the glyph won't
    // load.
    private uint PhantomAdvance(uint glyph)
    {
        if (glyph >= (uint)GlyphCount)
        {
            return 0;
        }

        _outline ??= new FontGlyphOutline();
        if (Face.LoadGlyph(glyph, _outline) != FontError.None)
        {
            return (uint)UnitsPerEm / 2;
        }

        return (uint)Math.Clamp(_outline.HorizontalAdvance, 0, int.MaxValue);
    }

    private void FindGlyphTable(ReadOnlySpan<byte> data, SfntDirectory directory)
    {
        _glyphTable = OpenType.Null;
        if (directory.TryFind(SfntTag.Glyphs, out SfntTable glyf) &&
            directory.TryFind(SfntTag.Locations, out SfntTable loca) &&
            directory.TryFind(SfntTag.Head, out SfntTable head))
        {
            _glyphTable = (int)glyf.Offset;
            _locationTable = (int)loca.Offset;
            _longLocations = OpenType.S16(data, (int)head.Offset + 50) != 0;
        }
    }

    // GlyphHeader::get_extents_without_var_scaled: the header's box, its left edge hmtx's bearing.
    private bool TryGetHeaderExtents(ReadOnlySpan<byte> data, uint glyph, out GlyphExtents extents)
    {
        extents = default;
        uint start;
        uint end;
        if (_longLocations)
        {
            start = OpenType.U32(data, _locationTable + (int)(glyph * 4));
            end = OpenType.U32(data, _locationTable + (int)((glyph + 1) * 4));
        }
        else
        {
            start = OpenType.U16(data, _locationTable + (int)(glyph * 2)) * 2u;
            end = OpenType.U16(data, _locationTable + (int)((glyph + 1) * 2)) * 2u;
        }

        if (end <= start || end - start < 10)
        {
            return true;
        }

        int header = _glyphTable + (int)start;
        if (OpenType.S16(data, header) == 0)
        {
            return true;
        }

        int xMin = OpenType.S16(data, header + 2);
        int yMin = OpenType.S16(data, header + 4);
        int xMax = OpenType.S16(data, header + 6);
        int yMax = OpenType.S16(data, header + 8);
        int bearing = glyph < (uint)_bearingCount ? LeftSideBearing(data, glyph) : 0;

        extents = Scale(bearing, Math.Max(yMin, yMax), Math.Max(xMin, xMax) - Math.Min(xMin, xMax),
            Math.Min(yMin, yMax) - Math.Max(yMin, yMax));
        return true;
    }

    private int LeftSideBearing(ReadOnlySpan<byte> data, uint glyph)
    {
        if (glyph < (uint)_longMetricCount)
        {
            return OpenType.S16(data, _metrics + (int)(glyph * 4) + 2);
        }

        return OpenType.S16(data, _metrics + (_longMetricCount * 4) + (int)((glyph - (uint)_longMetricCount) * 2));
    }

    // The box of the outline's points, on and off the curve, rounded and scaled as glyf's and CFF's extents are.
    private bool TryGetOutlineExtents(out GlyphExtents extents)
    {
        extents = default;
        FontGlyphOutline outline = _outline!;
        if (outline.Points == 0)
        {
            return true;
        }

        long minX = long.MaxValue;
        long minY = long.MaxValue;
        long maxX = long.MinValue;
        long maxY = long.MinValue;
        for (int i = 0; i < outline.Points; i++)
        {
            minX = Math.Min(minX, outline.X[i]);
            maxX = Math.Max(maxX, outline.X[i]);
            minY = Math.Min(minY, outline.Y[i]);
            maxY = Math.Max(maxY, outline.Y[i]);
        }

        int xBearing = minX >= maxX ? 0 : (int)minX;
        int width = minX >= maxX ? 0 : (int)(maxX - minX);
        int yBearing = minY >= maxY ? 0 : (int)maxY;
        int height = minY >= maxY ? 0 : (int)(minY - maxY);
        extents = Scale(xBearing, yBearing, width, height);
        return true;
    }

    // hb_font_t::scale_glyph_extents: each corner scaled, then the size between them.
    private GlyphExtents Scale(int xBearing, int yBearing, int width, int height)
    {
        int x1 = ScaleUnitsX(xBearing);
        int y1 = ScaleUnitsY(yBearing);
        int x2 = ScaleUnitsX(xBearing + width);
        int y2 = ScaleUnitsY(yBearing + height);
        return new GlyphExtents(x1, y1, x2 - x1, y2 - y1);
    }
}
