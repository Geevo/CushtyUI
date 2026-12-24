// The folder groups the COLR painter; the namespace is the project's, as the rasteriser does.
#pragma warning disable IDE0130

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// A painted COLR v0/v1 glyph: premultiplied BGRA32 pixels, top row first, matching CushtyUI's ColorGlyphPainter
/// output. The pixel span is valid until the painter paints again.
/// </summary>
public readonly ref struct FontColorGlyph(
    int left, int top, int width, int height, int stride, ReadOnlySpan<byte> pixels)
{
    /// <summary>Left offset in whole pixels from the pen origin.</summary>
    public int Left { get; } = left;

    /// <summary>Top offset in whole pixels above the baseline.</summary>
    public int Top { get; } = top;

    /// <summary>Width in pixels.</summary>
    public int Width { get; } = width;

    /// <summary>Height in pixel rows.</summary>
    public int Height { get; } = height;

    /// <summary>Bytes per row in <see cref="Pixels"/>.</summary>
    public int Stride { get; } = stride;

    /// <summary>Premultiplied BGRA32 pixels, top row first.</summary>
    public ReadOnlySpan<byte> Pixels { get; } = pixels;
}

/// <summary>
/// Paints OpenType COLR v0 and COLR v1 colour glyphs (with CPAL palettes and optional variations) to premultiplied
/// BGRA32 bitmaps, matching HarfBuzz's harfbuzz-raster (hb-raster-paint.cc and hb-raster-image.cc, MIT).
/// Reuses all surfaces, clip masks, outlines and scratch arrays so warm paints allocate nothing. Not thread safe.
/// </summary>
public sealed class FontColorPainter
{
    private const int MaxDepth = 64;
    private const int MaxGraphEdgeCount = 2048;
    private const int MaxTransformDepth = 128;
    private const int MaxSurfaceDimension = 4096;

    // ft_glyphslot_preset_bitmap's limits on a glyph's bitmap, past which a clip glyph is empty.
    private const long MaxGlyphSide = 0x10000;
    private const long MaxGlyphEdge = 0x1000000;
    private const int GradientLutSize = 256;
    private const int GradientLutMinPixels = 64 * 64;
    private const ushort ForegroundColorIndex = 0xFFFF;

    private readonly OutlineRasterizer _rasterizer = new();
    private readonly FontGlyphOutline _outline = new();
    private OutlinePoint[] _transformedPoints = [];
    private int[] _contourEnds = [];

    // The part of a glyph inside the clip, as the rasteriser draws it for a glyph clip.
    private byte[] _glyphMask = [];

    private readonly Affine2x3[] _transformStack = new Affine2x3[MaxTransformDepth];
    private int _transformDepth;

    private readonly uint[]?[] _surfaceStack = new uint[]?[MaxDepth + 2];
    private int _surfaceDepth;
    private readonly List<uint[]> _surfacePool = [];

    private readonly ClipMask?[] _clipStack = new ClipMask?[MaxDepth + 4];
    private int _clipDepth;
    private readonly List<ClipMask> _clipPool = [];

    private readonly long[] _visitedPaints = new long[MaxDepth];
    private int _visitedPaintCount;
    private readonly uint[] _visitedGlyphs = new uint[MaxDepth];
    private int _visitedGlyphCount;

    private ColorStop[] _stops = new ColorStop[16];
    private PreparedStop[] _prepared = new PreparedStop[16];
    private readonly uint[] _lut = new uint[GradientLutSize];
    private byte[] _outputBytes = [];

    private int _surfaceXOrigin;
    private int _surfaceYOrigin;
    private int _surfaceWidth;
    private int _surfaceHeight;
    private int _edgesLeft;

    /// <summary>
    /// Paints <paramref name="glyph"/> of <paramref name="face"/> at <paramref name="pixelSize"/> with pen offset
    /// <paramref name="subpixelX"/>, trimmed to the non-transparent bounding box, matching CushtyUI master's
    /// ColorGlyphPainter.TryPaint. Returns false when the glyph has no COLR paint.
    /// </summary>
    public bool TryPaint(
        FontFace face,
        uint glyph,
        float pixelSize,
        float subpixelX,
        out FontColorGlyph image,
        int paletteIndex = 0,
        uint foregroundBgra = 0xFF000000)
    {
        ArgumentNullException.ThrowIfNull(face);
        image = default;
        if (!face.HasColorPaint(glyph) || face.UnitsPerEm <= 0 || pixelSize <= 0f)
        {
            return false;
        }

        int unitsPerEm = face.UnitsPerEm;
        double scale = pixelSize / unitsPerEm;

        // Union clip box or outline extents with the same generous em box ColorGlyphPainter.cs uses, then trim.
        double x0 = -0.25 * unitsPerEm;
        double x1 = 1.25 * unitsPerEm;
        double y0 = -0.35 * unitsPerEm;
        double y1 = 1.1 * unitsPerEm;

        ReadOnlySpan<byte> file = face.FileSpan;
        ColorGlyphTable colr = face.ColorGlyphs!;
        ReadOnlySpan<int> coords = face.HarfBuzzVariationCoordinates;
        if (colr.TryGetClipBox(file, glyph, coords, out float clipX0, out float clipY0, out float clipX1,
            out float clipY1))
        {
            x0 = Math.Min(x0, clipX0);
            x1 = Math.Max(x1, clipX1);
            y0 = Math.Min(y0, clipY0);
            y1 = Math.Max(y1, clipY1);
        }
        else if (face.LoadGlyph(glyph, _outline) == FontError.None && _outline.PointCount > 0)
        {
            x0 = Math.Min(x0, _outline.BearingX);
            x1 = Math.Max(x1, _outline.BearingX + _outline.Width);
            y1 = Math.Max(y1, _outline.BearingY);
            y0 = Math.Min(y0, _outline.BearingY - _outline.Height);
        }

        int left = (int)Math.Floor((x0 * scale) + subpixelX) - 1;
        int right = (int)Math.Ceiling((x1 * scale) + subpixelX) + 1;
        int top = (int)Math.Ceiling(y1 * scale) + 1;
        int bottom = (int)Math.Floor(y0 * scale) - 1;
        int width = right - left;
        int height = top - bottom;
        if (width <= 0 || height <= 0 || width > MaxSurfaceDimension || height > MaxSurfaceDimension)
        {
            return false;
        }

        var baseTransform = new Affine2x3((float)scale, 0f, 0f, (float)scale, subpixelX, 0f);
        if (!PaintInternal(face, glyph, left, bottom, width, height, baseTransform, paletteIndex, foregroundBgra,
            trim: true, out image))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Paints <paramref name="glyph"/> onto an explicit pixel grid [<paramref name="xOrigin"/>,
    /// <paramref name="xOrigin"/>+<paramref name="width"/>) x [<paramref name="yOrigin"/>,
    /// <paramref name="yOrigin"/>+<paramref name="height"/>) with the given base transform, without trimming.
    /// Output rows are top-to-bottom premultiplied BGRA32.
    /// </summary>
    public bool TryPaintCanvas(
        FontFace face,
        uint glyph,
        int xOrigin,
        int yOrigin,
        int width,
        int height,
        float xx,
        float yx,
        float xy,
        float yy,
        float dx,
        float dy,
        out FontColorGlyph image,
        int paletteIndex = 0,
        uint foregroundBgra = 0xFF000000)
    {
        ArgumentNullException.ThrowIfNull(face);
        image = default;
        if (!face.HasColorPaint(glyph) || width <= 0 || height <= 0
            || width > MaxSurfaceDimension || height > MaxSurfaceDimension)
        {
            return false;
        }

        var baseTransform = new Affine2x3(xx, yx, xy, yy, dx, dy);
        return PaintInternal(face, glyph, xOrigin, yOrigin, width, height, baseTransform, paletteIndex, foregroundBgra,
            trim: false, out image);
    }

    private bool PaintInternal(
        FontFace face,
        uint glyph,
        int xOrigin,
        int yOrigin,
        int width,
        int height,
        Affine2x3 baseTransform,
        int paletteIndex,
        uint foregroundBgra,
        bool trim,
        out FontColorGlyph image)
    {
        image = default;
        ColorPaletteTable? cpal = face.ColorPalettes;
        ColorGlyphTable? colr = face.ColorGlyphs;
        if (cpal is null || colr is null)
        {
            return false;
        }

        _surfaceXOrigin = xOrigin;
        _surfaceYOrigin = yOrigin;
        _surfaceWidth = width;
        _surfaceHeight = height;
        _transformDepth = 0;
        _surfaceDepth = 0;
        _clipDepth = 0;
        _visitedPaintCount = 0;
        _visitedGlyphCount = 0;
        _edgesLeft = MaxGraphEdgeCount;

        uint[] root = AcquireSurface();
        _surfaceStack[_surfaceDepth++] = root;
        _transformStack[_transformDepth++] = baseTransform;

        ClipMask rootClip = AcquireClip();
        rootClip.InitFull(width, height);
        _clipStack[_clipDepth++] = rootClip;

        ReadOnlySpan<byte> file = face.FileSpan;
        ReadOnlySpan<int> coords = face.HarfBuzzVariationCoordinates;

        try
        {
            if (colr.TryFindV1Paint(file, glyph, out long paintOffset))
            {
                _visitedGlyphs[_visitedGlyphCount++] = glyph;
                bool hasClip = colr.TryGetClipBox(file, glyph, coords, out float cx0, out float cy0, out float cx1,
                    out float cy1);
                if (hasClip)
                {
                    PushClipRectangle(cx0, cy0, cx1, cy1);
                }

                PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, paintOffset, depth: 0);
                if (hasClip)
                {
                    PopClip();
                }

                _visitedGlyphCount--;
            }
            else if (colr.TryFindV0Layers(file, glyph, out int firstLayer, out int layerCount))
            {
                for (int i = 0; i < layerCount; i++)
                {
                    if (!colr.TryGetV0Layer(file, firstLayer + i, out uint layerGlyph, out ushort colorIndex))
                    {
                        break;
                    }

                    uint color = ResolveColor(file, cpal, paletteIndex, foregroundBgra, colorIndex, 1f);
                    PushClipGlyph(face, layerGlyph);
                    PaintSolidColor(color);
                    PopClip();
                }
            }
            else
            {
                return false;
            }

            image = FinalizeOutput(root, xOrigin, yOrigin, width, height, trim);
            return true;
        }
        finally
        {
            while (_clipDepth > 0)
            {
                ClipMask? clip = _clipStack[--_clipDepth];
                _clipStack[_clipDepth] = null;
                if (clip is not null)
                {
                    ReleaseClip(clip);
                }
            }

            while (_surfaceDepth > 0)
            {
                uint[]? surf = _surfaceStack[--_surfaceDepth];
                _surfaceStack[_surfaceDepth] = null;
                if (surf is not null)
                {
                    ReleaseSurface(surf);
                }
            }
        }
    }

    private FontColorGlyph FinalizeOutput(
        uint[] root, int xOrigin, int yOrigin, int width, int height, bool trim)
    {
        int stride = width * 4;
        int totalBytes = stride * height;
        if (_outputBytes.Length < totalBytes)
        {
            _outputBytes = new byte[totalBytes];
        }

        // Flip bottom-to-top surface into top-to-bottom BGRA bytes, tracking non-transparent bounds: a pixel is
        // transparent when its top byte, its alpha, is 0, so below 0x01000000.
        int minX = width;
        int minY = height;
        int maxX = -1;
        int maxY = -1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> row = root.AsSpan((height - 1 - y) * width, width);
            Span<byte> output = _outputBytes.AsSpan(y * stride, stride);
            if (BitConverter.IsLittleEndian)
            {
                MemoryMarshal.AsBytes(row).CopyTo(output);
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(output[(x * 4)..], row[x]);
                }
            }

            int first = row.IndexOfAnyInRange(0x01000000u, uint.MaxValue);
            if (first >= 0)
            {
                minX = Math.Min(minX, first);
                maxX = Math.Max(maxX, row.LastIndexOfAnyInRange(0x01000000u, uint.MaxValue));
                minY = Math.Min(minY, y);
                maxY = y;
            }
        }

        int top = yOrigin + height;
        if (!trim)
        {
            return new FontColorGlyph(xOrigin, top, width, height, stride, _outputBytes.AsSpan(0, totalBytes));
        }

        if (maxX < 0)
        {
            return new FontColorGlyph(0, 0, 0, 0, 0, []);
        }

        int trimmedWidth = maxX - minX + 1;
        int trimmedHeight = maxY - minY + 1;
        int start = (minY * stride) + (minX * 4);
        int length = ((trimmedHeight - 1) * stride) + (trimmedWidth * 4);
        return new FontColorGlyph(
            xOrigin + minX,
            top - minY,
            trimmedWidth,
            trimmedHeight,
            stride,
            _outputBytes.AsSpan(start, length));
    }

    // ---- COLR v1 Paint Tree Traversal ----

    private void PaintNode(
        FontFace face,
        ReadOnlySpan<byte> file,
        ColorGlyphTable colr,
        ColorPaletteTable cpal,
        ReadOnlySpan<int> coords,
        int paletteIndex,
        uint foregroundBgra,
        long offset,
        int depth)
    {
        if (depth >= MaxDepth || _edgesLeft <= 0 || offset < colr.TableOffset || offset >= colr.TableLimit)
        {
            return;
        }

        _edgesLeft--;

        for (int i = 0; i < _visitedPaintCount; i++)
        {
            if (_visitedPaints[i] == offset)
            {
                return;
            }
        }

        _visitedPaints[_visitedPaintCount++] = offset;
        try
        {
            int at = (int)offset;
            long limit = colr.TableLimit;
            byte format = file[at];
            switch (format)
            {
                case 1:
                    PaintColrLayers(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth);
                    break;

                case 2:
                case 3:
                    PaintSolid(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        variable: format == 3);
                    break;

                case 4:
                case 5:
                    PaintLinearGradient(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        variable: format == 5);
                    break;

                case 6:
                case 7:
                    PaintRadialGradient(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        variable: format == 7);
                    break;

                case 8:
                case 9:
                    PaintSweepGradient(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        variable: format == 9);
                    break;

                case 10:
                    PaintGlyph(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth);
                    break;

                case 11:
                    PaintColrGlyph(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth);
                    break;

                case 12:
                case 13:
                    PaintTransform(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth,
                        variable: format == 13);
                    break;

                case 14:
                case 15:
                    PaintTranslate(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth,
                        variable: format == 15);
                    break;

                case 16:
                case 17:
                    PaintScale(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth,
                        variable: format == 17);
                    break;

                case 18:
                case 19:
                    PaintScaleAroundCenter(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        depth, variable: format == 19);
                    break;

                case 20:
                case 21:
                    PaintScaleUniform(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        depth, variable: format == 21);
                    break;

                case 22:
                case 23:
                    PaintScaleUniformAroundCenter(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset,
                        limit, depth, variable: format == 23);
                    break;

                case 24:
                case 25:
                    PaintRotate(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth,
                        variable: format == 25);
                    break;

                case 26:
                case 27:
                    PaintRotateAroundCenter(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        depth, variable: format == 27);
                    break;

                case 28:
                case 29:
                    PaintSkew(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth,
                        variable: format == 29);
                    break;

                case 30:
                case 31:
                    PaintSkewAroundCenter(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit,
                        depth, variable: format == 31);
                    break;

                case 32:
                    PaintComposite(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset, limit, depth);
                    break;
            }
        }
        finally
        {
            _visitedPaintCount--;
        }
    }

    private void PaintColrLayers(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth)
    {
        if (offset + 6 > limit)
        {
            return;
        }

        int at = (int)offset;
        int numLayers = file[at + 1];
        uint firstLayer = BigEndian.UInt32(file, at + 2);
        for (int i = 0; i < numLayers; i++)
        {
            if (colr.TryGetV1LayerPaint(file, firstLayer + (uint)i, out long layerPaint))
            {
                PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, layerPaint, depth + 1);
            }
        }
    }

    private void PaintSolid(
        ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, bool variable)
    {
        int size = variable ? 9 : 5;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        ushort colorIndex = BigEndian.UInt16(file, at + 1);
        float alpha = ReadF2Dot14(file, at + 3);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 5);
            alpha += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
        }

        uint color = ResolveColor(file, cpal, paletteIndex, foregroundBgra, colorIndex, alpha);
        PaintSolidColor(color);
    }

    private void PaintLinearGradient(
        ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, bool variable)
    {
        int size = variable ? 20 : 16;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint colorLineRel = BigEndian.UInt24(file, at + 1);
        float x0 = BigEndian.Int16(file, at + 4);
        float y0 = BigEndian.Int16(file, at + 6);
        float x1 = BigEndian.Int16(file, at + 8);
        float y1 = BigEndian.Int16(file, at + 10);
        float x2 = BigEndian.Int16(file, at + 12);
        float y2 = BigEndian.Int16(file, at + 14);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 16);
            x0 += colr.GetVarDelta(file, varBase, 0, coords);
            y0 += colr.GetVarDelta(file, varBase, 1, coords);
            x1 += colr.GetVarDelta(file, varBase, 2, coords);
            y1 += colr.GetVarDelta(file, varBase, 3, coords);
            x2 += colr.GetVarDelta(file, varBase, 4, coords);
            y2 += colr.GetVarDelta(file, varBase, 5, coords);
        }

        if (!ReadColorLine(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + colorLineRel, limit,
            variable, out ColorExtendMode extend, out int stopCount))
        {
            return;
        }

        RenderLinearGradient(stopCount, extend, x0, y0, x1, y1, x2, y2);
    }

    private void PaintRadialGradient(
        ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, bool variable)
    {
        int size = variable ? 20 : 16;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint colorLineRel = BigEndian.UInt24(file, at + 1);
        float x0 = BigEndian.Int16(file, at + 4);
        float y0 = BigEndian.Int16(file, at + 6);
        float r0 = BigEndian.UInt16(file, at + 8);
        float x1 = BigEndian.Int16(file, at + 10);
        float y1 = BigEndian.Int16(file, at + 12);
        float r1 = BigEndian.UInt16(file, at + 14);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 16);
            x0 += colr.GetVarDelta(file, varBase, 0, coords);
            y0 += colr.GetVarDelta(file, varBase, 1, coords);
            r0 += colr.GetVarDelta(file, varBase, 2, coords);
            x1 += colr.GetVarDelta(file, varBase, 3, coords);
            y1 += colr.GetVarDelta(file, varBase, 4, coords);
            r1 += colr.GetVarDelta(file, varBase, 5, coords);
        }

        if (!ReadColorLine(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + colorLineRel, limit,
            variable, out ColorExtendMode extend, out int stopCount))
        {
            return;
        }

        RenderRadialGradient(stopCount, extend, x0, y0, r0, x1, y1, r1);
    }

    private void PaintSweepGradient(
        ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, bool variable)
    {
        int size = variable ? 16 : 12;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint colorLineRel = BigEndian.UInt24(file, at + 1);
        float cx = BigEndian.Int16(file, at + 4);
        float cy = BigEndian.Int16(file, at + 6);
        float startAngle = ReadF2Dot14(file, at + 8);
        float endAngle = ReadF2Dot14(file, at + 10);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 12);
            cx += colr.GetVarDelta(file, varBase, 0, coords);
            cy += colr.GetVarDelta(file, varBase, 1, coords);
            startAngle += colr.GetVarDelta(file, varBase, 2, coords) / 16384f;
            endAngle += colr.GetVarDelta(file, varBase, 3, coords) / 16384f;
        }

        if (!ReadColorLine(file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + colorLineRel, limit,
            variable, out ColorExtendMode extend, out int stopCount))
        {
            return;
        }

        RenderSweepGradient(stopCount, extend, cx, cy, (startAngle + 1f) * MathF.PI, (endAngle + 1f) * MathF.PI);
    }

    private void PaintGlyph(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth)
    {
        if (offset + 6 > limit)
        {
            return;
        }

        int at = (int)offset;
        uint paintRel = BigEndian.UInt24(file, at + 1);
        uint gid = BigEndian.UInt16(file, at + 4);
        PushClipGlyph(face, gid);
        if (paintRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + paintRel, depth + 1);
        }

        PopClip();
    }

    private void PaintColrGlyph(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth)
    {
        if (offset + 3 > limit || _visitedGlyphCount >= MaxDepth)
        {
            return;
        }

        uint gid = BigEndian.UInt16(file, (int)offset + 1);
        for (int i = 0; i < _visitedGlyphCount; i++)
        {
            if (_visitedGlyphs[i] == gid)
            {
                return;
            }
        }

        if (!colr.TryFindV1Paint(file, gid, out long targetPaint))
        {
            return;
        }

        _visitedGlyphs[_visitedGlyphCount++] = gid;
        bool hasClip = colr.TryGetClipBox(file, gid, coords, out float cx0, out float cy0, out float cx1,
            out float cy1);
        if (hasClip)
        {
            PushClipRectangle(cx0, cy0, cx1, cy1);
        }

        try
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, targetPaint, depth + 1);
        }
        finally
        {
            if (hasClip)
            {
                PopClip();
            }

            _visitedGlyphCount--;
        }
    }

    private void PaintTransform(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        if (offset + 7 > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        uint affineRel = BigEndian.UInt24(file, at + 4);
        long affineAt = offset + affineRel;
        int affineSize = variable ? 28 : 24;
        if (affineRel == 0 || affineAt + affineSize > limit)
        {
            return;
        }

        int mat = (int)affineAt;
        float xx = BigEndian.Int32(file, mat) / 65536f;
        float yx = BigEndian.Int32(file, mat + 4) / 65536f;
        float xy = BigEndian.Int32(file, mat + 8) / 65536f;
        float yy = BigEndian.Int32(file, mat + 12) / 65536f;
        float dx = BigEndian.Int32(file, mat + 16) / 65536f;
        float dy = BigEndian.Int32(file, mat + 20) / 65536f;
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, mat + 24);
            xx += colr.GetVarDelta(file, varBase, 0, coords) / 65536f;
            yx += colr.GetVarDelta(file, varBase, 1, coords) / 65536f;
            xy += colr.GetVarDelta(file, varBase, 2, coords) / 65536f;
            yy += colr.GetVarDelta(file, varBase, 3, coords) / 65536f;
            dx += colr.GetVarDelta(file, varBase, 4, coords) / 65536f;
            dy += colr.GetVarDelta(file, varBase, 5, coords) / 65536f;
        }

        PushTransform(new Affine2x3(xx, yx, xy, yy, dx, dy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintTranslate(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 12 : 8;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float dx = BigEndian.Int16(file, at + 4);
        float dy = BigEndian.Int16(file, at + 6);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 8);
            dx += colr.GetVarDelta(file, varBase, 0, coords);
            dy += colr.GetVarDelta(file, varBase, 1, coords);
        }

        PushTransform(Affine2x3.Translation(dx, dy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintScale(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 12 : 8;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float sx = ReadF2Dot14(file, at + 4);
        float sy = ReadF2Dot14(file, at + 6);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 8);
            sx += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            sy += colr.GetVarDelta(file, varBase, 1, coords) / 16384f;
        }

        PushTransform(Affine2x3.Scaling(sx, sy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintScaleAroundCenter(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 16 : 12;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float sx = ReadF2Dot14(file, at + 4);
        float sy = ReadF2Dot14(file, at + 6);
        float cx = BigEndian.Int16(file, at + 8);
        float cy = BigEndian.Int16(file, at + 10);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 12);
            sx += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            sy += colr.GetVarDelta(file, varBase, 1, coords) / 16384f;
            cx += colr.GetVarDelta(file, varBase, 2, coords);
            cy += colr.GetVarDelta(file, varBase, 3, coords);
        }

        PushTransform(Affine2x3.ScalingAroundCenter(sx, sy, cx, cy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintScaleUniform(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 10 : 6;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float scale = ReadF2Dot14(file, at + 4);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 6);
            scale += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
        }

        PushTransform(Affine2x3.Scaling(scale, scale));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintScaleUniformAroundCenter(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 14 : 10;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float scale = ReadF2Dot14(file, at + 4);
        float cx = BigEndian.Int16(file, at + 6);
        float cy = BigEndian.Int16(file, at + 8);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 10);
            scale += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            cx += colr.GetVarDelta(file, varBase, 1, coords);
            cy += colr.GetVarDelta(file, varBase, 2, coords);
        }

        PushTransform(Affine2x3.ScalingAroundCenter(scale, scale, cx, cy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintRotate(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 10 : 6;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float angle = ReadF2Dot14(file, at + 4);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 6);
            angle += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
        }

        PushTransform(Affine2x3.Rotation(angle * MathF.PI));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintRotateAroundCenter(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 14 : 10;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float angle = ReadF2Dot14(file, at + 4);
        float cx = BigEndian.Int16(file, at + 6);
        float cy = BigEndian.Int16(file, at + 8);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 10);
            angle += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            cx += colr.GetVarDelta(file, varBase, 1, coords);
            cy += colr.GetVarDelta(file, varBase, 2, coords);
        }

        PushTransform(Affine2x3.RotationAroundCenter(angle * MathF.PI, cx, cy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintSkew(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 12 : 8;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float skewX = ReadF2Dot14(file, at + 4);
        float skewY = ReadF2Dot14(file, at + 6);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 8);
            skewX += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            skewY += colr.GetVarDelta(file, varBase, 1, coords) / 16384f;
        }

        PushTransform(Affine2x3.Skewing(-skewX * MathF.PI, skewY * MathF.PI));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintSkewAroundCenter(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth,
        bool variable)
    {
        int size = variable ? 16 : 12;
        if (offset + size > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        float skewX = ReadF2Dot14(file, at + 4);
        float skewY = ReadF2Dot14(file, at + 6);
        float cx = BigEndian.Int16(file, at + 8);
        float cy = BigEndian.Int16(file, at + 10);
        if (variable)
        {
            uint varBase = BigEndian.UInt32(file, at + 12);
            skewX += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
            skewY += colr.GetVarDelta(file, varBase, 1, coords) / 16384f;
            cx += colr.GetVarDelta(file, varBase, 2, coords);
            cy += colr.GetVarDelta(file, varBase, 3, coords);
        }

        PushTransform(Affine2x3.SkewingAroundCenter(-skewX * MathF.PI, skewY * MathF.PI, cx, cy));
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopTransform();
    }

    private void PaintComposite(
        FontFace face, ReadOnlySpan<byte> file, ColorGlyphTable colr, ColorPaletteTable cpal,
        ReadOnlySpan<int> coords, int paletteIndex, uint foregroundBgra, long offset, long limit, int depth)
    {
        if (offset + 8 > limit)
        {
            return;
        }

        int at = (int)offset;
        uint srcRel = BigEndian.UInt24(file, at + 1);
        byte modeByte = file[at + 4];
        uint backdropRel = BigEndian.UInt24(file, at + 5);
        ColorCompositeMode mode = modeByte <= (byte)ColorCompositeMode.HslLuminosity
            ? (ColorCompositeMode)modeByte
            : ColorCompositeMode.Clear;

        PushGroup();
        if (backdropRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + backdropRel, depth + 1);
        }

        PushGroup();
        if (srcRel != 0)
        {
            PaintNode(face, file, colr, cpal, coords, paletteIndex, foregroundBgra, offset + srcRel, depth + 1);
        }

        PopGroup(mode);
        PopGroup(ColorCompositeMode.SrcOver);
    }

    // ---- ColorLine & Gradients ----

    private bool ReadColorLine(
        ReadOnlySpan<byte> file,
        ColorGlyphTable colr,
        ColorPaletteTable cpal,
        ReadOnlySpan<int> coords,
        int paletteIndex,
        uint foregroundBgra,
        long offset,
        long limit,
        bool variable,
        out ColorExtendMode extend,
        out int stopCount)
    {
        extend = ColorExtendMode.Pad;
        stopCount = 0;
        if (offset < colr.TableOffset || offset + 3 > limit)
        {
            return false;
        }

        int at = (int)offset;
        byte extendByte = file[at];
        extend = extendByte <= (byte)ColorExtendMode.Reflect ? (ColorExtendMode)extendByte : ColorExtendMode.Pad;
        int count = BigEndian.UInt16(file, at + 1);
        int recordSize = variable ? 10 : 6;
        if (count == 0 || offset + 3 + ((long)count * recordSize) > limit)
        {
            return false;
        }

        if (_stops.Length < count)
        {
            _stops = new ColorStop[count];
        }

        int cursor = at + 3;
        for (int i = 0; i < count; i++)
        {
            float stopOffset = ReadF2Dot14(file, cursor);
            ushort colorIndex = BigEndian.UInt16(file, cursor + 2);
            float alpha = ReadF2Dot14(file, cursor + 4);
            if (variable)
            {
                uint varBase = BigEndian.UInt32(file, cursor + 6);
                stopOffset += colr.GetVarDelta(file, varBase, 0, coords) / 16384f;
                alpha += colr.GetVarDelta(file, varBase, 1, coords) / 16384f;
            }

            uint bgra = ResolveColor(file, cpal, paletteIndex, foregroundBgra, colorIndex, alpha);
            _stops[i] = new ColorStop(stopOffset, bgra);
            cursor += recordSize;
        }

        stopCount = count;
        return true;
    }

    private void NormalizeColorLine(int count, out float minOffset, out float maxOffset)
    {
        // Stable insertion sort by offset (0 allocations).
        for (int i = 1; i < count; i++)
        {
            ColorStop key = _stops[i];
            int before = i - 1;
            while (before >= 0 && _stops[before].Offset > key.Offset)
            {
                _stops[before + 1] = _stops[before];
                before--;
            }

            _stops[before + 1] = key;
        }

        minOffset = _stops[0].Offset;
        maxOffset = _stops[count - 1].Offset;
        if (minOffset != maxOffset)
        {
            float span = maxOffset - minOffset;
            for (int i = 0; i < count; i++)
            {
                _stops[i] = new ColorStop((_stops[i].Offset - minOffset) / span, _stops[i].Bgra);
            }
        }

        if (_prepared.Length < count)
        {
            _prepared = new PreparedStop[count];
        }

        for (int i = 0; i < count; i++)
        {
            uint bgra = _stops[i].Bgra;
            float alpha = (bgra >> 24) / 255f;
            _prepared[i] = new PreparedStop(
                _stops[i].Offset,
                alpha,
                ((bgra >> 16) & 0xFF) / 255f * alpha,
                ((bgra >> 8) & 0xFF) / 255f * alpha,
                (bgra & 0xFF) / 255f * alpha,
                ColorCompositor.ColorToPremulPixel(bgra));
        }
    }

    // evaluate_color_line, from the stops NormalizeColorLine prepared.
    private uint EvaluateColorLine(int count, float position, ColorExtendMode extend)
    {
        PreparedStop[] stops = _prepared;
        if (count == 1)
        {
            return stops[0].Premul;
        }

        float normalized = NormalizeGradientT(position, extend);
        if (normalized <= stops[0].Offset)
        {
            return stops[0].Premul;
        }

        if (normalized >= stops[count - 1].Offset)
        {
            return stops[count - 1].Premul;
        }

        int index = 0;
        for (; index < count - 1; index++)
        {
            if (normalized < stops[index + 1].Offset)
            {
                break;
            }
        }

        PreparedStop first = stops[index];
        PreparedStop second = stops[index + 1];
        float range = second.Offset - first.Offset;
        float factor = range > 0f ? (normalized - first.Offset) / range : 0f;
        float alpha = first.A + (factor * (second.A - first.A));
        float red = first.R + (factor * (second.R - first.R));
        float green = first.G + (factor * (second.G - first.G));
        float blue = first.B + (factor * (second.B - first.B));
        return ColorCompositor.PackPixel(
            (byte)((blue * 255f) + 0.5f),
            (byte)((green * 255f) + 0.5f),
            (byte)((red * 255f) + 0.5f),
            (byte)((alpha * 255f) + 0.5f));
    }

    private static float NormalizeGradientT(float value, ColorExtendMode extend)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        if (extend == ColorExtendMode.Pad)
        {
            return Math.Clamp(value, 0f, 1f);
        }

        if (extend == ColorExtendMode.Repeat)
        {
            value -= MathF.Floor(value);
            return value < 0f ? value + 1f : value;
        }

        if (value < 0f)
        {
            value = -value;
        }

        int period = (int)MathF.Floor(value);
        float frac = value - period;
        return (period & 1) != 0 ? 1f - frac : frac;
    }

    private void BuildGradientLut(int count)
    {
        for (int i = 0; i < GradientLutSize; i++)
        {
            float position = (float)i / (GradientLutSize - 1);
            _lut[i] = EvaluateColorLine(count, position, ColorExtendMode.Pad);
        }
    }

    private uint LookupGradientLut(float position, ColorExtendMode extend)
    {
        float normalized = NormalizeGradientT(position, extend);
        int index = (int)((normalized * (GradientLutSize - 1)) + 0.5f);
        return _lut[index];
    }

    private void RenderLinearGradient(
        int stopCount, ColorExtendMode extend, float x0, float y0, float x1, float y1, float x2, float y2)
    {
        ClipMask clip = _clipStack[_clipDepth - 1]!;
        if (clip.MinX >= clip.MaxX || clip.MinY >= clip.MaxY)
        {
            return;
        }

        NormalizeColorLine(stopCount, out float minOffset, out float maxOffset);
        bool useLut = (long)(clip.MaxX - clip.MinX) * (clip.MaxY - clip.MinY) >= GradientLutMinPixels;
        if (useLut)
        {
            BuildGradientLut(stopCount);
        }

        // Reduce 3-point anchor to 2-point gradient axis.
        float q2x = x2 - x0;
        float q2y = y2 - y0;
        float q1x = x1 - x0;
        float q1y = y1 - y0;
        float lengthSquared = (q2x * q2x) + (q2y * q2y);
        float lx1 = x1;
        float ly1 = y1;
        if (lengthSquared >= 0.000001f)
        {
            float along = ((q2x * q1x) + (q2y * q1y)) / lengthSquared;
            lx1 = x1 - (along * q2x);
            ly1 = y1 - (along * q2y);
        }

        float gx0 = x0 + (minOffset * (lx1 - x0));
        float gy0 = y0 + (minOffset * (ly1 - y0));
        float gx1 = x0 + (maxOffset * (lx1 - x0));
        float gy1 = y0 + (maxOffset * (ly1 - y0));

        if (!TryInvertCurrentTransform(out Affine2x3 inv))
        {
            return;
        }

        float dx = gx1 - gx0;
        float dy = gy1 - gy0;
        float denom = (dx * dx) + (dy * dy);
        if (denom < 1e-10f)
        {
            return;
        }

        float invDenom = 1f / denom;
        uint[] surf = _surfaceStack[_surfaceDepth - 1]!;
        bool isRect = clip.IsRect;
        byte[] coverage = clip.Alpha;
        int stride = clip.Stride;
        int minX = clip.MinX;
        int maxX = clip.MaxX;
        int minY = clip.MinY;
        int maxY = clip.MaxY;
        int width = _surfaceWidth;
        int ox = _surfaceXOrigin;
        int oy = _surfaceYOrigin;

        for (int py = minY; py < maxY; py++)
        {
            int rowStart = py * width;
            int clipRowStart = py * stride;
            float gx = (inv.Xx * (minX + ox + 0.5f)) + (inv.Xy * (py + oy + 0.5f)) + inv.X0;
            float gy = (inv.Yx * (minX + ox + 0.5f)) + (inv.Yy * (py + oy + 0.5f)) + inv.Y0;
            for (int px = minX; px < maxX; px++)
            {
                if (!isRect)
                {
                    byte clipAlpha = coverage[clipRowStart + px];
                    if (clipAlpha != 0)
                    {
                        float projT = (((gx - gx0) * dx) + ((gy - gy0) * dy)) * invDenom;
                        uint src = useLut
                            ? LookupGradientLut(projT, extend)
                            : EvaluateColorLine(stopCount, projT, extend);
                        src = ColorCompositor.AlphaMul(src, clipAlpha);
                        surf[rowStart + px] = ColorCompositor.SrcOver(src, surf[rowStart + px]);
                    }
                }
                else
                {
                    float projT = (((gx - gx0) * dx) + ((gy - gy0) * dy)) * invDenom;
                    uint src = useLut
                        ? LookupGradientLut(projT, extend)
                        : EvaluateColorLine(stopCount, projT, extend);
                    surf[rowStart + px] = ColorCompositor.SrcOver(src, surf[rowStart + px]);
                }

                gx += inv.Xx;
                gy += inv.Yx;
            }
        }
    }

    private void RenderRadialGradient(
        int stopCount, ColorExtendMode extend, float x0, float y0, float r0, float x1, float y1, float r1)
    {
        ClipMask clip = _clipStack[_clipDepth - 1]!;
        if (clip.MinX >= clip.MaxX || clip.MinY >= clip.MaxY)
        {
            return;
        }

        NormalizeColorLine(stopCount, out float minOffset, out float maxOffset);
        bool useLut = (long)(clip.MaxX - clip.MinX) * (clip.MaxY - clip.MinY) >= GradientLutMinPixels;
        if (useLut)
        {
            BuildGradientLut(stopCount);
        }

        float cx0 = x0 + (minOffset * (x1 - x0));
        float cy0 = y0 + (minOffset * (y1 - y0));
        float cr0 = r0 + (minOffset * (r1 - r0));
        float cx1 = x0 + (maxOffset * (x1 - x0));
        float cy1 = y0 + (maxOffset * (y1 - y0));
        float cr1 = r0 + (maxOffset * (r1 - r0));

        if (!TryInvertCurrentTransform(out Affine2x3 inv))
        {
            return;
        }

        float cdx = cx1 - cx0;
        float cdy = cy1 - cy0;
        float dr = cr1 - cr0;
        float quadA = (cdx * cdx) + (cdy * cdy) - (dr * dr);

        uint[] surf = _surfaceStack[_surfaceDepth - 1]!;
        bool isRect = clip.IsRect;
        byte[] coverage = clip.Alpha;
        int stride = clip.Stride;
        int minX = clip.MinX;
        int maxX = clip.MaxX;
        int minY = clip.MinY;
        int maxY = clip.MaxY;
        int width = _surfaceWidth;
        int ox = _surfaceXOrigin;
        int oy = _surfaceYOrigin;

        for (int py = minY; py < maxY; py++)
        {
            int rowStart = py * width;
            int clipRowStart = py * stride;
            float gx = (inv.Xx * (minX + ox + 0.5f)) + (inv.Xy * (py + oy + 0.5f)) + inv.X0;
            float gy = (inv.Yx * (minX + ox + 0.5f)) + (inv.Yy * (py + oy + 0.5f)) + inv.Y0;
            for (int px = minX; px < maxX; px++)
            {
                byte clipAlpha = isRect ? (byte)255 : coverage[clipRowStart + px];
                if (clipAlpha != 0)
                {
                    float dpx = gx - cx0;
                    float dpy = gy - cy0;
                    float quadB = -2f * ((dpx * cdx) + (dpy * cdy) + (cr0 * dr));
                    float quadC = (dpx * dpx) + (dpy * dpy) - (cr0 * cr0);

                    bool valid = true;
                    float gradT = 0f;
                    if (MathF.Abs(quadA) > 1e-10f)
                    {
                        float disc = (quadB * quadB) - (4f * quadA * quadC);
                        if (disc < 0f)
                        {
                            valid = false;
                        }
                        else
                        {
                            // The larger root, the one nearer the outer circle, unless its radius is negative.
                            float root = MathF.Sqrt(disc);
                            gradT = (-quadB + root) / (2f * quadA);
                            if (cr0 + (gradT * dr) < 0f)
                            {
                                gradT = (-quadB - root) / (2f * quadA);
                            }
                        }
                    }
                    else
                    {
                        if (MathF.Abs(quadB) < 1e-10f)
                        {
                            valid = false;
                        }
                        else
                        {
                            gradT = -quadC / quadB;
                        }
                    }

                    if (valid)
                    {
                        uint src = useLut
                            ? LookupGradientLut(gradT, extend)
                            : EvaluateColorLine(stopCount, gradT, extend);
                        if (!isRect)
                        {
                            src = ColorCompositor.AlphaMul(src, clipAlpha);
                        }

                        surf[rowStart + px] = ColorCompositor.SrcOver(src, surf[rowStart + px]);
                    }
                }

                gx += inv.Xx;
                gy += inv.Yx;
            }
        }
    }

    private void RenderSweepGradient(
        int stopCount, ColorExtendMode extend, float cx, float cy, float startAngle, float endAngle)
    {
        ClipMask clip = _clipStack[_clipDepth - 1]!;
        if (clip.MinX >= clip.MaxX || clip.MinY >= clip.MaxY)
        {
            return;
        }

        NormalizeColorLine(stopCount, out float minOffset, out float maxOffset);
        bool useLut = (long)(clip.MaxX - clip.MinX) * (clip.MaxY - clip.MinY) >= GradientLutMinPixels;
        if (useLut)
        {
            BuildGradientLut(stopCount);
        }

        float a0 = startAngle + (minOffset * (endAngle - startAngle));
        float a1 = startAngle + (maxOffset * (endAngle - startAngle));
        float angleRange = a1 - a0;
        if (MathF.Abs(angleRange) < 1e-10f || !TryInvertCurrentTransform(out Affine2x3 inv))
        {
            return;
        }

        float invAngleRange = 1f / angleRange;
        uint[] surf = _surfaceStack[_surfaceDepth - 1]!;
        bool isRect = clip.IsRect;
        byte[] coverage = clip.Alpha;
        int stride = clip.Stride;
        int minX = clip.MinX;
        int maxX = clip.MaxX;
        int minY = clip.MinY;
        int maxY = clip.MaxY;
        int width = _surfaceWidth;
        int ox = _surfaceXOrigin;
        int oy = _surfaceYOrigin;

        for (int py = minY; py < maxY; py++)
        {
            int rowStart = py * width;
            int clipRowStart = py * stride;
            float gx = (inv.Xx * (minX + ox + 0.5f)) + (inv.Xy * (py + oy + 0.5f)) + inv.X0;
            float gy = (inv.Yx * (minX + ox + 0.5f)) + (inv.Yy * (py + oy + 0.5f)) + inv.Y0;
            for (int px = minX; px < maxX; px++)
            {
                byte clipAlpha = isRect ? (byte)255 : coverage[clipRowStart + px];
                if (clipAlpha != 0)
                {
                    float angle = MathF.Atan2(gy - cy, gx - cx);
                    if (angle < 0f)
                    {
                        angle += MathF.Tau;
                    }

                    float gradT = (angle - a0) * invAngleRange;
                    uint src = useLut
                        ? LookupGradientLut(gradT, extend)
                        : EvaluateColorLine(stopCount, gradT, extend);
                    if (!isRect)
                    {
                        src = ColorCompositor.AlphaMul(src, clipAlpha);
                    }

                    surf[rowStart + px] = ColorCompositor.SrcOver(src, surf[rowStart + px]);
                }

                gx += inv.Xx;
                gy += inv.Yx;
            }
        }
    }

    // ---- Solid Fill, Clips, Groups & Transforms ----

    private void PaintSolidColor(uint bgra)
    {
        uint premul = ColorCompositor.ColorToPremulPixel(bgra);
        uint premulAlpha = premul >> 24;
        ClipMask clip = _clipStack[_clipDepth - 1]!;
        if (premulAlpha == 0 || clip.MinX >= clip.MaxX || clip.MinY >= clip.MaxY)
        {
            return;
        }

        uint[] surf = _surfaceStack[_surfaceDepth - 1]!;
        bool isRect = clip.IsRect;
        byte[] coverage = clip.Alpha;
        int stride = clip.Stride;
        int minX = clip.MinX;
        int maxX = clip.MaxX;
        int minY = clip.MinY;
        int maxY = clip.MaxY;
        int width = _surfaceWidth;
        if (!isRect)
        {
            for (int py = minY; py < maxY; py++)
            {
                int rowStart = py * width;
                int clipRowStart = py * stride;
                for (int px = minX; px < maxX; px++)
                {
                    byte clipAlpha = coverage[clipRowStart + px];
                    if (clipAlpha == 0)
                    {
                        continue;
                    }

                    if (clipAlpha == 255)
                    {
                        surf[rowStart + px] = premulAlpha == 255
                            ? premul
                            : ColorCompositor.SrcOver(premul, surf[rowStart + px]);
                    }
                    else
                    {
                        uint src = ColorCompositor.AlphaMul(premul, clipAlpha);
                        surf[rowStart + px] = ColorCompositor.SrcOver(src, surf[rowStart + px]);
                    }
                }
            }
        }
        else
        {
            for (int py = minY; py < maxY; py++)
            {
                Span<uint> row = surf.AsSpan((py * width) + minX, maxX - minX);
                if (premulAlpha == 255)
                {
                    row.Fill(premul);
                }
                else
                {
                    for (int px = 0; px < row.Length; px++)
                    {
                        row[px] = ColorCompositor.SrcOver(premul, row[px]);
                    }
                }
            }
        }
    }

    private void PushClipGlyph(FontFace face, uint glyph)
    {
        int width = _surfaceWidth;
        int height = _surfaceHeight;
        if (_clipDepth >= _clipStack.Length)
        {
            return;
        }

        if (face.LoadGlyph(glyph, _outline) != FontError.None || _outline.PointCount == 0 || _outline.ContourCount == 0)
        {
            PushEmptyClip();
            return;
        }

        int pointCount = _outline.PointCount;
        int contourCount = _outline.ContourCount;
        if (_transformedPoints.Length < pointCount)
        {
            _transformedPoints = new OutlinePoint[pointCount];
        }

        if (_contourEnds.Length < contourCount)
        {
            _contourEnds = new int[contourCount];
        }

        Affine2x3 transform = _transformStack[_transformDepth - 1];
        ReadOnlySpan<long> xs = _outline.X;
        ReadOnlySpan<long> ys = _outline.Y;
        long xMin = long.MaxValue;
        long yMin = long.MaxValue;
        long xMax = long.MinValue;
        long yMax = long.MinValue;
        for (int i = 0; i < pointCount; i++)
        {
            float px = xs[i];
            float py = ys[i];
            transform.TransformPoint(ref px, ref py);
            var point = new OutlinePoint((int)MathF.Round(px * 64f), (int)MathF.Round(py * 64f));
            _transformedPoints[i] = point;
            xMin = Math.Min(xMin, point.X);
            yMin = Math.Min(yMin, point.Y);
            xMax = Math.Max(xMax, point.X);
            yMax = Math.Max(yMax, point.Y);
        }

        // The glyph's whole pixels, and a glyph the rasteriser's Render would refuse as too large refused here too.
        long glyphLeft = xMin >> 6;
        long glyphBottom = yMin >> 6;
        long glyphRight = (xMax + 63) >> 6;
        long glyphTop = (yMax + 63) >> 6;
        if (glyphRight - glyphLeft >= MaxGlyphSide || glyphTop - glyphBottom >= MaxGlyphSide
            || glyphLeft < -MaxGlyphEdge || glyphRight >= MaxGlyphEdge
            || glyphBottom < -MaxGlyphEdge || glyphTop >= MaxGlyphEdge)
        {
            PushEmptyClip();
            return;
        }

        // Only the part of the glyph inside the clip is rasterised: a damaged font's glyph may be thousands of
        // pixels across on a small surface.
        ClipMask oldClip = _clipStack[_clipDepth - 1]!;
        int ix0 = (int)Math.Max(oldClip.MinX, Math.Max(glyphLeft - _surfaceXOrigin, 0));
        int iy0 = (int)Math.Max(oldClip.MinY, Math.Max(glyphBottom - _surfaceYOrigin, 0));
        int ix1 = (int)Math.Min(oldClip.MaxX, Math.Min(glyphRight - _surfaceXOrigin, width));
        int iy1 = (int)Math.Min(oldClip.MaxY, Math.Min(glyphTop - _surfaceYOrigin, height));
        if (ix0 >= ix1 || iy0 >= iy1)
        {
            PushEmptyClip();
            return;
        }

        int maskWidth = ix1 - ix0;
        int maskRows = iy1 - iy0;
        int shiftX = (_surfaceXOrigin + ix0) * 64;
        int shiftY = (_surfaceYOrigin + iy0) * 64;
        for (int i = 0; i < pointCount; i++)
        {
            OutlinePoint point = _transformedPoints[i];
            _transformedPoints[i] = new OutlinePoint(point.X - shiftX, point.Y - shiftY);
        }

        ReadOnlySpan<ushort> ends = _outline.ContourEnds;
        for (int i = 0; i < contourCount; i++)
        {
            _contourEnds[i] = ends[i];
        }

        if (_glyphMask.Length < maskWidth * maskRows)
        {
            _glyphMask = new byte[maskWidth * maskRows];
        }

        Span<byte> maskPixels = _glyphMask.AsSpan(0, maskWidth * maskRows);
        maskPixels.Clear();
        var spans = new OutlineSpans(
            _transformedPoints.AsSpan(0, pointCount),
            _outline.Tags,
            _contourEnds.AsSpan(0, contourCount));
        if (_rasterizer.RenderInto(spans, maskWidth, maskRows, maskPixels, maskWidth) != RasterError.None)
        {
            PushEmptyClip();
            return;
        }

        ClipMask next = AcquireClip();
        next.InitMask(width, height);
        int minX = width;
        int minY = height;
        int maxX = 0;
        int maxY = 0;

        if (oldClip.IsRect)
        {
            for (int sy = iy0; sy < iy1; sy++)
            {
                int maskRow = (iy1 - 1 - sy) * maskWidth;
                int outRow = sy * next.Stride;
                ReadOnlySpan<byte> source = maskPixels.Slice(maskRow, maskWidth);
                source.CopyTo(next.Alpha.AsSpan(outRow + ix0, ix1 - ix0));
                int first = source.IndexOfAnyExcept((byte)0);
                if (first >= 0)
                {
                    minX = Math.Min(minX, ix0 + first);
                    minY = Math.Min(minY, sy);
                    maxX = Math.Max(maxX, ix0 + source.LastIndexOfAnyExcept((byte)0) + 1);
                    maxY = Math.Max(maxY, sy + 1);
                }
            }
        }
        else
        {
            for (int sy = iy0; sy < iy1; sy++)
            {
                int maskRow = (iy1 - 1 - sy) * maskWidth;
                int oldRow = sy * oldClip.Stride;
                int outRow = sy * next.Stride;
                int mx = 0;
                for (int sx = ix0; sx < ix1; sx++)
                {
                    next.Alpha[outRow + sx] =
                        ColorCompositor.Div255((uint)maskPixels[maskRow + mx++] * oldClip.Alpha[oldRow + sx]);
                }

                ReadOnlySpan<byte> written = next.Alpha.AsSpan(outRow + ix0, ix1 - ix0);
                int first = written.IndexOfAnyExcept((byte)0);
                if (first >= 0)
                {
                    minX = Math.Min(minX, ix0 + first);
                    minY = Math.Min(minY, sy);
                    maxX = Math.Max(maxX, ix0 + written.LastIndexOfAnyExcept((byte)0) + 1);
                    maxY = Math.Max(maxY, sy + 1);
                }
            }
        }

        next.MinX = minX;
        next.MinY = minY;
        next.MaxX = maxX;
        next.MaxY = maxY;
        _clipStack[_clipDepth++] = next;
    }

    private void PushClipRectangle(float xMin, float yMin, float xMax, float yMax)
    {
        if (_clipDepth >= _clipStack.Length)
        {
            return;
        }

        int width = _surfaceWidth;
        int height = _surfaceHeight;
        Affine2x3 transform = _transformStack[_transformDepth - 1];
        bool axisAligned = transform.Xy == 0f && transform.Yx == 0f;

        Span<float> cx = stackalloc float[4];
        Span<float> cy = stackalloc float[4];
        cx[0] = xMin;
        cy[0] = yMin;
        cx[1] = xMax;
        cy[1] = yMin;
        cx[2] = xMax;
        cy[2] = yMax;
        cx[3] = xMin;
        cy[3] = yMax;
        for (int i = 0; i < 4; i++)
        {
            transform.TransformPoint(ref cx[i], ref cy[i]);
        }

        float fMinX = cx[0];
        float fMinY = cy[0];
        float fMaxX = cx[0];
        float fMaxY = cy[0];
        for (int i = 1; i < 4; i++)
        {
            fMinX = MathF.Min(fMinX, cx[i]);
            fMinY = MathF.Min(fMinY, cy[i]);
            fMaxX = MathF.Max(fMaxX, cx[i]);
            fMaxY = MathF.Max(fMaxY, cy[i]);
        }

        int px0 = Math.Max((int)MathF.Floor(fMinX) - _surfaceXOrigin, 0);
        int py0 = Math.Max((int)MathF.Floor(fMinY) - _surfaceYOrigin, 0);
        int px1 = Math.Min((int)MathF.Ceiling(fMaxX) - _surfaceXOrigin, width);
        int py1 = Math.Min((int)MathF.Ceiling(fMaxY) - _surfaceYOrigin, height);

        ClipMask oldClip = _clipStack[_clipDepth - 1]!;
        ClipMask next = AcquireClip();
        if (axisAligned && oldClip.IsRect)
        {
            next.InitRect(
                width,
                height,
                Math.Max(px0, oldClip.RectX0),
                Math.Max(py0, oldClip.RectY0),
                Math.Min(px1, oldClip.RectX1),
                Math.Min(py1, oldClip.RectY1));
        }
        else if (axisAligned)
        {
            next.InitMask(width, height);
            int ix0 = Math.Max(px0, oldClip.MinX);
            int iy0 = Math.Max(py0, oldClip.MinY);
            int ix1 = Math.Min(px1, oldClip.MaxX);
            int iy1 = Math.Min(py1, oldClip.MaxY);
            if (ix0 < ix1 && iy0 < iy1)
            {
                for (int y = iy0; y < iy1; y++)
                {
                    oldClip.Alpha.AsSpan((y * oldClip.Stride) + ix0, ix1 - ix0)
                        .CopyTo(next.Alpha.AsSpan((y * next.Stride) + ix0, ix1 - ix0));
                }

                next.MinX = ix0;
                next.MinY = iy0;
                next.MaxX = ix1;
                next.MaxY = iy1;
            }
        }
        else
        {
            next.InitMask(width, height);
            Span<float> qx = stackalloc float[4];
            Span<float> qy = stackalloc float[4];
            for (int i = 0; i < 4; i++)
            {
                qx[i] = cx[i] - _surfaceXOrigin;
                qy[i] = cy[i] - _surfaceYOrigin;
            }

            Span<float> enx = stackalloc float[4];
            Span<float> eny = stackalloc float[4];
            Span<float> ed = stackalloc float[4];
            float area2 = 0f;
            for (int i = 0; i < 4; i++)
            {
                int following = (i + 1) & 3;
                float edx = qx[following] - qx[i];
                float edy = qy[following] - qy[i];
                enx[i] = edy;
                eny[i] = -edx;
                ed[i] = (enx[i] * qx[i]) + (eny[i] * qy[i]);
                area2 += (qx[i] * qy[following]) - (qx[following] * qy[i]);
            }

            bool ccw = area2 >= 0f;
            int ix0 = Math.Max(px0, oldClip.MinX);
            int iy0 = Math.Max(py0, oldClip.MinY);
            int ix1 = Math.Min(px1, oldClip.MaxX);
            int iy1 = Math.Min(py1, oldClip.MaxY);
            int minX = width;
            int minY = height;
            int maxX = 0;
            int maxY = 0;

            for (int y = iy0; y < iy1; y++)
            {
                float centreY = y + 0.5f;
                int oldRow = y * oldClip.Stride;
                int outRow = y * next.Stride;
                for (int x = ix0; x < ix1; x++)
                {
                    float centreX = x + 0.5f;
                    bool inside = true;
                    for (int i = 0; i < 4; i++)
                    {
                        float distance = (enx[i] * centreX) + (eny[i] * centreY);
                        if (ccw ? distance < ed[i] : distance > ed[i])
                        {
                            inside = false;
                            break;
                        }
                    }

                    byte alpha = inside ? (oldClip.IsRect ? (byte)255 : oldClip.Alpha[oldRow + x]) : (byte)0;
                    next.Alpha[outRow + x] = alpha;
                    if (alpha != 0)
                    {
                        minX = Math.Min(minX, x);
                        minY = Math.Min(minY, y);
                        maxX = Math.Max(maxX, x + 1);
                        maxY = Math.Max(maxY, y + 1);
                    }
                }
            }

            next.MinX = minX;
            next.MinY = minY;
            next.MaxX = maxX;
            next.MaxY = maxY;
        }

        _clipStack[_clipDepth++] = next;
    }

    private void PushEmptyClip()
    {
        if (_clipDepth >= _clipStack.Length)
        {
            return;
        }

        ClipMask clip = AcquireClip();
        clip.InitRect(_surfaceWidth, _surfaceHeight, 0, 0, 0, 0);
        _clipStack[_clipDepth++] = clip;
    }

    private void PopClip()
    {
        if (_clipDepth <= 1)
        {
            return;
        }

        ClipMask? clip = _clipStack[--_clipDepth];
        _clipStack[_clipDepth] = null;
        if (clip is not null)
        {
            ReleaseClip(clip);
        }
    }

    private void PushGroup()
    {
        if (_surfaceDepth >= _surfaceStack.Length)
        {
            return;
        }

        _surfaceStack[_surfaceDepth++] = AcquireSurface();
    }

    private void PopGroup(ColorCompositeMode mode)
    {
        if (_surfaceDepth < 2)
        {
            return;
        }

        uint[] src = _surfaceStack[--_surfaceDepth]!;
        _surfaceStack[_surfaceDepth] = null;
        uint[] dst = _surfaceStack[_surfaceDepth - 1]!;
        int count = _surfaceWidth * _surfaceHeight;
        ColorCompositor.CompositeSurface(dst.AsSpan(0, count), src.AsSpan(0, count), mode);
        ReleaseSurface(src);
    }

    private void PushTransform(Affine2x3 delta)
    {
        if (_transformDepth >= _transformStack.Length)
        {
            return;
        }

        _transformStack[_transformDepth] = Affine2x3.Multiply(_transformStack[_transformDepth - 1], delta);
        _transformDepth++;
    }

    private void PopTransform()
    {
        if (_transformDepth > 1)
        {
            _transformDepth--;
        }
    }

    private bool TryInvertCurrentTransform(out Affine2x3 inverse)
    {
        Affine2x3 current = _transformStack[_transformDepth - 1];
        float det = (current.Xx * current.Yy) - (current.Xy * current.Yx);
        if (MathF.Abs(det) < 1e-10f)
        {
            inverse = default;
            return false;
        }

        float invDet = 1f / det;
        inverse = new Affine2x3(
            current.Yy * invDet,
            -current.Yx * invDet,
            -current.Xy * invDet,
            current.Xx * invDet,
            ((current.Xy * current.Y0) - (current.Yy * current.X0)) * invDet,
            ((current.Yx * current.X0) - (current.Xx * current.Y0)) * invDet);
        return true;
    }

    private uint[] AcquireSurface()
    {
        int needed = _surfaceWidth * _surfaceHeight;
        uint[] surface;
        if (_surfacePool.Count > 0)
        {
            int last = _surfacePool.Count - 1;
            surface = _surfacePool[last];
            _surfacePool.RemoveAt(last);
            if (surface.Length < needed)
            {
                surface = new uint[needed];
            }
            else
            {
                surface.AsSpan(0, needed).Clear();
            }
        }
        else
        {
            surface = new uint[needed];
        }

        return surface;
    }

    private void ReleaseSurface(uint[] surface)
    {
        _surfacePool.Add(surface);
    }

    private ClipMask AcquireClip()
    {
        if (_clipPool.Count > 0)
        {
            int last = _clipPool.Count - 1;
            ClipMask clip = _clipPool[last];
            _clipPool.RemoveAt(last);
            return clip;
        }

        return new ClipMask();
    }

    private void ReleaseClip(ClipMask clip)
    {
        _clipPool.Add(clip);
    }

    private static uint ResolveColor(
        ReadOnlySpan<byte> file,
        ColorPaletteTable cpal,
        int paletteIndex,
        uint foregroundBgra,
        ushort colorIndex,
        float alpha)
    {
        uint baseColor;
        if (colorIndex == ForegroundColorIndex)
        {
            baseColor = foregroundBgra;
        }
        else if (!cpal.TryGetColor(file, paletteIndex, colorIndex, out baseColor))
        {
            baseColor = 0;
        }

        float clampedAlpha = Math.Clamp(alpha, 0f, 1f);
        byte outAlpha = (byte)((baseColor >> 24) * clampedAlpha);
        return (baseColor & 0x00FFFFFFu) | ((uint)outAlpha << 24);
    }

    private static float ReadF2Dot14(ReadOnlySpan<byte> file, int offset)
    {
        return BigEndian.Int16(file, offset) / 16384f;
    }

    private readonly record struct ColorStop(float Offset, uint Bgra);

    // A stop as evaluate_color_line reads it, its premultiplied channels in [0, 1] worked out once per colour line
    // by the same steps evaluate_color_line takes for every pixel, so each pixel's colour comes out the same.
    private readonly record struct PreparedStop(float Offset, float A, float R, float G, float B, uint Premul);

    private readonly struct Affine2x3(float xx, float yx, float xy, float yy, float x0, float y0)
    {
        public readonly float Xx = xx;
        public readonly float Yx = yx;
        public readonly float Xy = xy;
        public readonly float Yy = yy;
        public readonly float X0 = x0;
        public readonly float Y0 = y0;

        public void TransformPoint(ref float x, ref float y)
        {
            float nx = X0 + (Xx * x) + (Xy * y);
            float ny = Y0 + (Yx * x) + (Yy * y);
            x = nx;
            y = ny;
        }

        public static Affine2x3 Multiply(Affine2x3 first, Affine2x3 second)
        {
            return new Affine2x3(
                (first.Xx * second.Xx) + (first.Xy * second.Yx),
                (first.Yx * second.Xx) + (first.Yy * second.Yx),
                (first.Xx * second.Xy) + (first.Xy * second.Yy),
                (first.Yx * second.Xy) + (first.Yy * second.Yy),
                (first.Xx * second.X0) + (first.Xy * second.Y0) + first.X0,
                (first.Yx * second.X0) + (first.Yy * second.Y0) + first.Y0);
        }

        public static Affine2x3 Translation(float dx, float dy)
        {
            return new Affine2x3(1f, 0f, 0f, 1f, dx, dy);
        }

        public static Affine2x3 Scaling(float sx, float sy)
        {
            return new Affine2x3(sx, 0f, 0f, sy, 0f, 0f);
        }

        public static Affine2x3 ScalingAroundCenter(float sx, float sy, float cx, float cy)
        {
            return new Affine2x3(sx, 0f, 0f, sy, cx != 0f ? (1f - sx) * cx : 0f, cy != 0f ? (1f - sy) * cy : 0f);
        }

        public static Affine2x3 Rotation(float radians)
        {
            (float sin, float cos) = MathF.SinCos(radians);
            return new Affine2x3(cos, sin, -sin, cos, 0f, 0f);
        }

        public static Affine2x3 RotationAroundCenter(float radians, float cx, float cy)
        {
            (float sin, float cos) = MathF.SinCos(radians);
            return new Affine2x3(
                cos,
                sin,
                -sin,
                cos,
                ((1f - cos) * cx) + (sin * cy),
                (-sin * cx) + ((1f - cos) * cy));
        }

        public static Affine2x3 Skewing(float skewX, float skewY)
        {
            return new Affine2x3(1f, skewY != 0f ? MathF.Tan(skewY) : 0f, skewX != 0f ? MathF.Tan(skewX) : 0f, 1f, 0f,
                0f);
        }

        public static Affine2x3 SkewingAroundCenter(float skewX, float skewY, float cx, float cy)
        {
            float tx = skewX != 0f ? MathF.Tan(skewX) : 0f;
            float ty = skewY != 0f ? MathF.Tan(skewY) : 0f;
            return new Affine2x3(1f, ty, tx, 1f, cy != 0f ? -tx * cy : 0f, cx != 0f ? -ty * cx : 0f);
        }
    }

    private sealed class ClipMask
    {
        public byte[] Alpha = [];
        public int Stride;
        public bool IsRect;
        public int RectX0;
        public int RectY0;
        public int RectX1;
        public int RectY1;
        public int MinX;
        public int MinY;
        public int MaxX;
        public int MaxY;

        public void InitFull(int width, int height)
        {
            InitRect(width, height, 0, 0, width, height);
        }

        public void InitRect(int width, int height, int x0, int y0, int x1, int y1)
        {
            Stride = (width + 3) & ~3;
            IsRect = true;
            RectX0 = x0;
            RectY0 = y0;
            RectX1 = x1;
            RectY1 = y1;
            MinX = Math.Max(x0, 0);
            MinY = Math.Max(y0, 0);
            MaxX = Math.Max(Math.Min(x1, width), 0);
            MaxY = Math.Max(Math.Min(y1, height), 0);
        }

        public void InitMask(int width, int height)
        {
            Stride = (width + 3) & ~3;
            IsRect = false;
            RectX0 = 0;
            RectY0 = 0;
            RectX1 = 0;
            RectY1 = 0;
            MinX = 0;
            MinY = 0;
            MaxX = 0;
            MaxY = 0;
            int needed = Stride * height;
            // Not cleared: a mask is read only inside its MinX..MaxX, MinY..MaxY, which lie in the rows and columns
            // the clip that made it has just written.
            if (Alpha.Length < needed)
            {
                Alpha = new byte[needed];
            }
        }
    }
}
