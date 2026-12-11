using System.Runtime.InteropServices;

namespace GpuCs.Text.FreeType;

// Colour glyphs (COLRv0 and COLRv1 emoji) are painted by harfbuzz-raster, HarfBuzz's own rasterizer
// (MIT, part of the HarfBuzz gpu-cs builds). FreeType can only rasterize COLRv0, and the colour emoji fonts
// shipped today are COLRv1 (gradients, transforms, clips and compositing). Without harfbuzz-raster (a
// system HarfBuzz) emoji fall back to a monochrome font. The paint context and its image are reused, so
// painting allocates nothing on the managed heap.

[StructLayout(LayoutKind.Sequential)]
internal struct HarfBuzzGlyphExtents
{
    public int XBearing, YBearing, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct HarfBuzzRasterExtents
{
    public int XOrigin, YOrigin;
    public uint Width, Height, Stride;
}

internal static unsafe partial class HBColor
{
    private const string Lib = "harfbuzz";

    static HBColor()
    {
        NativeResolver.Ensure();
    }

    [LibraryImport(Lib)]
    public static partial nint hb_font_get_face(nint font);

    [LibraryImport(Lib)]
    public static partial int hb_ot_color_has_png(nint face);

    [LibraryImport(Lib)]
    public static partial uint hb_face_get_upem(nint face);

    [LibraryImport(Lib)]
    public static partial int hb_ot_color_has_paint(nint face);

    [LibraryImport(Lib)]
    public static partial int hb_ot_color_has_layers(nint face);

    [LibraryImport(Lib)]
    public static partial int hb_ot_color_glyph_has_paint(nint face, uint glyph);

    [LibraryImport(Lib)]
    public static partial uint hb_ot_color_glyph_get_layers(
        nint face, uint glyph, uint start, uint* count, nint layers);

    [LibraryImport(Lib)]
    public static partial int hb_font_get_glyph_extents(nint font, uint glyph, HarfBuzzGlyphExtents* extents);

    // harfbuzz-raster: in the same native library as HarfBuzz in gpu-cs's builds.
    [LibraryImport(Lib)]
    public static partial nint hb_raster_paint_create_or_fail();

    [LibraryImport(Lib)]
    public static partial void hb_raster_paint_destroy(nint paint);

    [LibraryImport(Lib)]
    public static partial void hb_raster_paint_set_transform(
        nint paint, float xx, float yx, float xy, float yy, float dx, float dy);

    [LibraryImport(Lib)]
    public static partial void hb_raster_paint_set_extents(nint paint, HarfBuzzRasterExtents* extents);

    [LibraryImport(Lib)]
    public static partial int hb_raster_paint_glyph(
        nint paint, nint font, uint glyph, float penX, float penY, uint palette, uint foreground);

    [LibraryImport(Lib)]
    public static partial nint hb_raster_paint_render(nint paint);

    [LibraryImport(Lib)]
    public static partial void hb_raster_paint_recycle_image(nint paint, nint image);

    [LibraryImport(Lib)]
    public static partial byte* hb_raster_image_get_buffer(nint image);

    [LibraryImport(Lib)]
    public static partial void hb_raster_image_get_extents(nint image, HarfBuzzRasterExtents* extents);
}

/// <summary>Paints COLR glyphs to premultiplied BGRA bitmaps (render thread, one instance per rasterizer).</summary>
internal sealed unsafe class ColorGlyphPainter : IDisposable
{
    private readonly FontLibrary _library;
    private nint _paint;             // hb_raster_paint_t, reused for every glyph
    private nint[] _fonts = [];      // hb_font per FontId, created on first colour glyph
    private byte[] _faceColor = [];  // 0 unknown, 1 has COLR, 2 none
    private byte[] _pixels = new byte[64 * 64 * 4];

    /// <summary>Times the per-font tables or the bitmap buffer grew.</summary>
    public int Growths { get; private set; }

    private ColorGlyphPainter(FontLibrary library, nint paint)
    {
        _library = library;
        _paint = paint;
    }

    private static int s_supported; // 0 unknown, 1 yes, 2 no

    /// <summary>
    /// Whether colour glyphs can be painted: HarfBuzz comes with harfbuzz-raster (gpu-cs's native build,
    /// HarfBuzz 13.0+). Set <c>GPUCS_COLOR_EMOJI=0</c> to turn colour emoji off.
    /// </summary>
    public static bool Supported
    {
        get
        {
            if (s_supported == 0)
            {
                bool ok = Environment.GetEnvironmentVariable("GPUCS_COLOR_EMOJI") != "0"
                    && NativeResolver.HasExport("harfbuzz", "hb_raster_paint_create_or_fail");
                s_supported = ok ? 1 : 2;
            }

            return s_supported == 1;
        }
    }

    /// <summary>Null when colour glyphs can't be painted (<see cref="Supported"/>).</summary>
    public static ColorGlyphPainter? TryCreate(FontLibrary library)
    {
        if (!Supported)
        {
            return null;
        }

        nint paint = HBColor.hb_raster_paint_create_or_fail();
        return paint == 0 ? null : new ColorGlyphPainter(library, paint);
    }

    /// <summary>Whether a font has colour glyphs at all (COLR table), so its emoji should be painted.</summary>
    public static bool FaceHasColor(nint face)
        => HBColor.hb_ot_color_has_paint(face) != 0 || HBColor.hb_ot_color_has_layers(face) != 0;

    private nint Font(int index)
    {
        if (index >= _fonts.Length)
        {
            Array.Resize(ref _fonts, _library.Count);
            Array.Resize(ref _faceColor, _library.Count);
            Growths++;
        }

        if (_faceColor[index] == 0)
        {
            FontLibrary.FontData data = _library[index];
            nint face = HB.hb_face_create(data.Blob, (uint)data.FaceIndex);
            if (FaceHasColor(face))
            {
                _fonts[index] = HB.hb_font_create(face); // scale = units per em; coordinates in font units
                FontLibrary.Vary(_fonts[index], data.Weight);
                _faceColor[index] = 1;
            }
            else
            {
                _faceColor[index] = 2;
            }

            HB.hb_face_destroy(face); // the font keeps its own reference
        }

        return _faceColor[index] == 1 ? _fonts[index] : 0;
    }

    /// <summary>
    /// Paints a colour glyph at <paramref name="pixelSize"/> with the pen at <paramref name="subpixelX"/>.
    /// Returns false (nothing painted) when the glyph has no colour paint, so the caller rasterizes the outline.
    /// </summary>
    public bool TryPaint(FontId id, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        int index = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        nint font = Font(index);
        if (font == 0)
        {
            return false;
        }

        nint face = HBColor.hb_font_get_face(font);
        uint layers = 0;
        if (HBColor.hb_ot_color_glyph_has_paint(face, glyph) == 0
            && HBColor.hb_ot_color_glyph_get_layers(face, glyph, 0, &layers, 0) == 0)
        {
            return false;
        }

        int unitsPerEm = (int)HBColor.hb_face_get_upem(face);
        double scale = pixelSize / unitsPerEm;
        // Paint over the glyph's extents joined with a generous em box, then trim to what was painted:
        // HarfBuzz's extents for COLRv1 glyphs without a clip box can be too tight (Noto's rainbow).
        // Extents are y-up font units: bearing is the top-left corner, height is negative.
        HarfBuzzGlyphExtents extents = default;
        HBColor.hb_font_get_glyph_extents(font, glyph, &extents);
        double x0 = Math.Min(extents.XBearing, -0.25 * unitsPerEm);
        double x1 = Math.Max(extents.XBearing + extents.Width, 1.25 * unitsPerEm);
        double y1 = Math.Max(extents.YBearing, 1.1 * unitsPerEm);
        double y0 = Math.Min(extents.YBearing + extents.Height, -0.35 * unitsPerEm);
        int left = (int)Math.Floor((x0 * scale) + subpixelX) - 1;
        int right = (int)Math.Ceiling((x1 * scale) + subpixelX) + 1;
        int top = (int)Math.Ceiling(y1 * scale) + 1;
        int bottom = (int)Math.Floor(y0 * scale) - 1;
        int width = right - left, height = top - bottom;
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            return false;
        }

        // Font units (y-up) to pixels (y-up) with the pen at subpixelX; the image covers [left, right) x
        // [bottom, top). harfbuzz-raster stores rows bottom to top, so they are flipped into _pixels.
        HBColor.hb_raster_paint_set_transform(_paint, (float)scale, 0, 0, (float)scale, subpixelX, 0);
        var want = new HarfBuzzRasterExtents
        {
            XOrigin = left,
            YOrigin = bottom,
            Width = (uint)width,
            Height = (uint)height,
        };
        HBColor.hb_raster_paint_set_extents(_paint, &want);
        HBColor.hb_raster_paint_glyph(_paint, font, glyph, 0, 0, 0, 0x000000FF); // foreground: opaque black
        nint raster = HBColor.hb_raster_paint_render(_paint);
        if (raster == 0)
        {
            return false;
        }

        HarfBuzzRasterExtents rendered;
        HBColor.hb_raster_image_get_extents(raster, &rendered);
        byte* buffer = HBColor.hb_raster_image_get_buffer(raster);
        if (buffer == null || rendered.Width != (uint)width || rendered.Height != (uint)height)
        {
            HBColor.hb_raster_paint_recycle_image(_paint, raster);
            return false;
        }

        int stride = width * 4;
        if (_pixels.Length < stride * height)
        {
            _pixels = new byte[Math.Max(stride * height, _pixels.Length * 2)];
            Growths++;
        }

        fixed (byte* pixels = _pixels)
        {
            for (int y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(buffer + ((height - 1 - y) * rendered.Stride), pixels + (y * stride), stride, stride);
            }
        }

        HBColor.hb_raster_paint_recycle_image(_paint, raster);
        // Premultiplied BGRA32 words: B, G, R, A bytes on little-endian machines, which the BGRA atlas wants.
        if (!BitConverter.IsLittleEndian)
        {
            SwapToBgra(_pixels.AsSpan(0, stride * height));
        }

        // Trim to the painted (alpha > 0) rectangle.
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = _pixels.AsSpan(y * stride, width * 4);
            for (int x = 0; x < width; x++)
            {
                if (row[(x * 4) + 3] == 0)
                {
                    continue;
                }

                if (x < minX)
                {
                    minX = x;
                }

                if (x > maxX)
                {
                    maxX = x;
                }

                if (y < minY)
                {
                    minY = y;
                }

                maxY = y;
            }
        }

        if (maxX < 0)
        {
            image = new GlyphImage(default, 0, 0, 0, 0, 0, color: true); // nothing painted
            return true;
        }

        int trimmedWidth = maxX - minX + 1;
        int trimmedHeight = maxY - minY + 1;
        int start = (minY * stride) + (minX * 4);
        Span<byte> trimmed = _pixels.AsSpan(start, ((trimmedHeight - 1) * stride) + (trimmedWidth * 4));
        image = new GlyphImage(trimmed, trimmedWidth, trimmedHeight, stride, left + minX, top - minY, color: true);
        return true;
    }

    private static void SwapToBgra(Span<byte> pixels)
    {
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 3]) = (pixels[i + 3], pixels[i]);
            (pixels[i + 1], pixels[i + 2]) = (pixels[i + 2], pixels[i + 1]);
        }
    }

    public void Dispose()
    {
        foreach (nint font in _fonts)
        {
            if (font != 0)
            {
                HB.hb_font_destroy(font);
            }
        }

        _fonts = [];
        if (_paint != 0)
        {
            HBColor.hb_raster_paint_destroy(_paint);
        }

        _paint = 0;
    }
}
