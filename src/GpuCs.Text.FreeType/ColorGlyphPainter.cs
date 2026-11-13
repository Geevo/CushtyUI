using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Text.FreeType;

// Colour glyphs (COLRv0 and COLRv1 emoji) are painted with HarfBuzz's paint API into a cairo image
// surface. FreeType can only rasterize COLRv0, and the colour emoji fonts shipped today are COLRv1
// (gradients, transforms, clips and compositing). Cairo is optional: without it emoji fall back to a
// monochrome font. The callbacks are static [UnmanagedCallersOnly] functions (NativeAOT-safe) and the
// paint data is the cairo context itself, so painting allocates nothing on the managed heap.

[StructLayout(LayoutKind.Sequential)]
internal struct hb_glyph_extents_t
{
    public int XBearing, YBearing, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct hb_color_stop_t
{
    public float Offset;
    public int IsForeground;
    public uint Color;
}

[StructLayout(LayoutKind.Sequential)]
internal struct hb_draw_state_t
{
    public int PathOpen;
    public float PathStartX, PathStartY, CurrentX, CurrentY;
    public int R1, R2, R3, R4, R5, R6, R7;
}

[StructLayout(LayoutKind.Sequential)]
internal struct cairo_matrix_t
{
    public double XX, YX, XY, YY, X0, Y0;
}

internal static unsafe partial class HBColor
{
    private const string Lib = "harfbuzz";

    static HBColor() => NativeResolver.Ensure();

    [LibraryImport(Lib)] public static partial nint hb_font_get_face(nint font);
    [LibraryImport(Lib)] public static partial int hb_ot_color_has_png(nint face);
    [LibraryImport(Lib)] public static partial uint hb_face_get_upem(nint face);
    [LibraryImport(Lib)] public static partial int hb_ot_color_has_paint(nint face);
    [LibraryImport(Lib)] public static partial int hb_ot_color_has_layers(nint face);
    [LibraryImport(Lib)] public static partial int hb_ot_color_glyph_has_paint(nint face, uint glyph);
    [LibraryImport(Lib)] public static partial uint hb_ot_color_glyph_get_layers(nint face, uint glyph, uint start, uint* count, nint layers);
    [LibraryImport(Lib)] public static partial int hb_font_get_glyph_extents(nint font, uint glyph, hb_glyph_extents_t* extents);
    [LibraryImport(Lib)] public static partial void hb_font_paint_glyph(nint font, uint glyph, nint funcs, nint paintData, uint paletteIndex, uint foreground);
    [LibraryImport(Lib)] public static partial void hb_font_draw_glyph(nint font, uint glyph, nint funcs, nint drawData);
    [LibraryImport(Lib)] public static partial uint hb_color_line_get_color_stops(nint colorLine, uint start, uint* count, hb_color_stop_t* stops);
    [LibraryImport(Lib)] public static partial int hb_color_line_get_extend(nint colorLine);
    [LibraryImport(Lib)] public static partial nint hb_paint_funcs_create();
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_make_immutable(nint funcs);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_push_transform_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_pop_transform_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_push_clip_glyph_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_push_clip_rectangle_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_pop_clip_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_color_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_linear_gradient_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_radial_gradient_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_sweep_gradient_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_push_group_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_paint_funcs_set_pop_group_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial nint hb_draw_funcs_create();
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_make_immutable(nint funcs);
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_set_move_to_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_set_line_to_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_set_quadratic_to_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_set_cubic_to_func(nint funcs, nint func, nint user, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_draw_funcs_set_close_path_func(nint funcs, nint func, nint user, nint destroy);
}

internal static unsafe partial class Cairo
{
    private const string Lib = "cairo";

    static Cairo() => NativeResolver.Ensure();

    public const int FormatArgb32 = 0;
    public const int OperatorClear = 0, OperatorSource = 1, OperatorOver = 2;
    public const int ExtendNone = 0, ExtendRepeat = 1, ExtendReflect = 2, ExtendPad = 3;

    [LibraryImport(Lib)] public static partial int cairo_format_stride_for_width(int format, int width);
    [LibraryImport(Lib)] public static partial nint cairo_image_surface_create_for_data(byte* data, int format, int width, int height, int stride);
    [LibraryImport(Lib)] public static partial void cairo_surface_destroy(nint surface);
    [LibraryImport(Lib)] public static partial void cairo_surface_flush(nint surface);
    [LibraryImport(Lib)] public static partial nint cairo_create(nint surface);
    [LibraryImport(Lib)] public static partial void cairo_destroy(nint cr);
    [LibraryImport(Lib)] public static partial int cairo_status(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_save(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_restore(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_transform(nint cr, cairo_matrix_t* matrix);
    [LibraryImport(Lib)] public static partial void cairo_translate(nint cr, double tx, double ty);
    [LibraryImport(Lib)] public static partial void cairo_scale(nint cr, double sx, double sy);
    [LibraryImport(Lib)] public static partial void cairo_new_path(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_move_to(nint cr, double x, double y);
    [LibraryImport(Lib)] public static partial void cairo_line_to(nint cr, double x, double y);
    [LibraryImport(Lib)] public static partial void cairo_curve_to(nint cr, double x1, double y1, double x2, double y2, double x3, double y3);
    [LibraryImport(Lib)] public static partial void cairo_close_path(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_rectangle(nint cr, double x, double y, double w, double h);
    [LibraryImport(Lib)] public static partial void cairo_clip(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_clip_extents(nint cr, double* x1, double* y1, double* x2, double* y2);
    [LibraryImport(Lib)] public static partial void cairo_set_source_rgba(nint cr, double r, double g, double b, double a);
    [LibraryImport(Lib)] public static partial void cairo_set_source(nint cr, nint pattern);
    [LibraryImport(Lib)] public static partial void cairo_set_operator(nint cr, int op);
    [LibraryImport(Lib)] public static partial void cairo_paint(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_push_group(nint cr);
    [LibraryImport(Lib)] public static partial void cairo_pop_group_to_source(nint cr);
    [LibraryImport(Lib)] public static partial nint cairo_pattern_create_linear(double x0, double y0, double x1, double y1);
    [LibraryImport(Lib)] public static partial nint cairo_pattern_create_radial(double cx0, double cy0, double r0, double cx1, double cy1, double r1);
    [LibraryImport(Lib)] public static partial nint cairo_pattern_create_mesh();
    [LibraryImport(Lib)] public static partial void cairo_pattern_destroy(nint pattern);
    [LibraryImport(Lib)] public static partial void cairo_pattern_add_color_stop_rgba(nint pattern, double offset, double r, double g, double b, double a);
    [LibraryImport(Lib)] public static partial void cairo_pattern_set_extend(nint pattern, int extend);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_begin_patch(nint pattern);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_end_patch(nint pattern);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_move_to(nint pattern, double x, double y);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_line_to(nint pattern, double x, double y);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_curve_to(nint pattern, double x1, double y1, double x2, double y2, double x3, double y3);
    [LibraryImport(Lib)] public static partial void cairo_mesh_pattern_set_corner_color_rgba(nint pattern, uint corner, double r, double g, double b, double a);
}

/// <summary>Paints COLR glyphs to premultiplied BGRA bitmaps (render thread, one instance per rasterizer).</summary>
internal sealed unsafe class ColorGlyphPainter : IDisposable
{
    private static nint s_paintFuncs, s_drawFuncs;
    private static readonly object s_gate = new();

    private readonly FontLibrary _library;
    private nint[] _fonts = [];      // hb_font per FontId, created on first colour glyph
    private byte[] _faceColor = [];  // 0 unknown, 1 has COLR, 2 none
    private byte[] _pixels = new byte[64 * 64 * 4];

    private ColorGlyphPainter(FontLibrary library) => _library = library;

    private static int s_supported; // 0 unknown, 1 yes, 2 no

    /// <summary>
    /// Whether colour glyphs can be painted: cairo loads and HarfBuzz has the paint API (7.0+). Set
    /// <c>GPUCS_COLOR_EMOJI=0</c> to turn colour emoji off.
    /// </summary>
    public static bool Supported
    {
        get
        {
            if (s_supported == 0)
            {
                bool ok = Environment.GetEnvironmentVariable("GPUCS_COLOR_EMOJI") != "0" && NativeResolver.Has("cairo")
                    && NativeResolver.HasExport("harfbuzz", "hb_font_paint_glyph");
                s_supported = ok ? 1 : 2;
            }
            return s_supported == 1;
        }
    }

    /// <summary>Null when colour glyphs can't be painted (<see cref="Supported"/>).</summary>
    public static ColorGlyphPainter? TryCreate(FontLibrary library)
    {
        if (!Supported) return null;
        EnsureFuncs();
        return new ColorGlyphPainter(library);
    }

    /// <summary>Whether a font has colour glyphs at all (COLR table), so its emoji should be painted.</summary>
    public static bool FaceHasColor(nint hbFace) => HBColor.hb_ot_color_has_paint(hbFace) != 0 || HBColor.hb_ot_color_has_layers(hbFace) != 0;

    private nint Font(int i)
    {
        if (i >= _fonts.Length)
        {
            Array.Resize(ref _fonts, _library.Count);
            Array.Resize(ref _faceColor, _library.Count);
        }
        if (_faceColor[i] == 0)
        {
            FontLibrary.FontData data = _library[i];
            nint face = HB.hb_face_create(data.Blob, (uint)data.FaceIndex);
            if (FaceHasColor(face))
            {
                _fonts[i] = HB.hb_font_create(face); // scale = units per em; coordinates in font units
                _faceColor[i] = 1;
            }
            else
            {
                _faceColor[i] = 2;
            }
            HB.hb_face_destroy(face); // the font keeps its own reference
        }
        return _faceColor[i] == 1 ? _fonts[i] : 0;
    }

    /// <summary>
    /// Paints a colour glyph at <paramref name="pixelSize"/> with the pen at <paramref name="subpixelX"/>.
    /// Returns false (nothing painted) when the glyph has no colour paint, so the caller rasterizes the outline.
    /// </summary>
    public bool TryPaint(FontId id, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        int i = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        nint font = Font(i);
        if (font == 0) return false;
        nint face = HBColor.hb_font_get_face(font);
        uint layers = 0;
        if (HBColor.hb_ot_color_glyph_has_paint(face, glyph) == 0 && HBColor.hb_ot_color_glyph_get_layers(face, glyph, 0, &layers, 0) == 0)
            return false;

        int upem = (int)HBColor.hb_face_get_upem(face);
        double s = pixelSize / upem;
        // Paint over the glyph's extents joined with a generous em box, then trim to what was painted:
        // HarfBuzz's extents for COLRv1 glyphs without a clip box can be too tight (Noto's rainbow).
        // Extents are y-up font units: bearing is the top-left corner, height is negative.
        hb_glyph_extents_t ext = default;
        HBColor.hb_font_get_glyph_extents(font, glyph, &ext);
        double x0 = Math.Min(ext.XBearing, -0.25 * upem), x1 = Math.Max(ext.XBearing + ext.Width, 1.25 * upem);
        double y1 = Math.Max(ext.YBearing, 1.1 * upem), y0 = Math.Min(ext.YBearing + ext.Height, -0.35 * upem);
        int left = (int)Math.Floor(x0 * s + subpixelX) - 1;
        int right = (int)Math.Ceiling(x1 * s + subpixelX) + 1;
        int top = (int)Math.Ceiling(y1 * s) + 1;
        int bottom = (int)Math.Floor(y0 * s) - 1;
        int w = right - left, h = top - bottom;
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096) return false;

        int stride = Cairo.cairo_format_stride_for_width(Cairo.FormatArgb32, w);
        if (_pixels.Length < stride * h) _pixels = new byte[Math.Max(stride * h, _pixels.Length * 2)];
        Array.Clear(_pixels, 0, stride * h);
        fixed (byte* p = _pixels)
        {
            nint surface = Cairo.cairo_image_surface_create_for_data(p, Cairo.FormatArgb32, w, h, stride);
            nint cr = Cairo.cairo_create(surface);
            // Font units (y-up) to bitmap pixels (y-down) with the pen at (subpixelX - left, top).
            Cairo.cairo_translate(cr, subpixelX - left, top);
            Cairo.cairo_scale(cr, s, -s);
            HBColor.hb_font_paint_glyph(font, glyph, s_paintFuncs, cr, 0, 0x000000FF); // foreground: opaque black
            Cairo.cairo_destroy(cr);
            Cairo.cairo_surface_flush(surface);
            Cairo.cairo_surface_destroy(surface);
        }
        // Cairo's ARGB32 is premultiplied and native-endian: B, G, R, A bytes on little-endian machines,
        // which is what the BGRA atlas wants.
        if (!BitConverter.IsLittleEndian) SwapToBgra(_pixels.AsSpan(0, stride * h));

        // Trim to the painted (alpha > 0) rectangle.
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            ReadOnlySpan<byte> row = _pixels.AsSpan(y * stride, w * 4);
            for (int x = 0; x < w; x++)
            {
                if (row[x * 4 + 3] == 0) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                maxY = y;
            }
        }
        if (maxX < 0)
        {
            image = new GlyphImage(default, 0, 0, 0, 0, 0, color: true); // nothing painted
            return true;
        }
        int tw = maxX - minX + 1, th = maxY - minY + 1;
        int start = minY * stride + minX * 4;
        image = new GlyphImage(_pixels.AsSpan(start, (th - 1) * stride + tw * 4), tw, th, stride, left + minX, top - minY, color: true);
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
        foreach (nint f in _fonts) if (f != 0) HB.hb_font_destroy(f);
        _fonts = [];
    }

    // ---- HarfBuzz callbacks -------------------------------------------------------------------------

    private static void EnsureFuncs()
    {
        lock (s_gate)
        {
            if (s_paintFuncs != 0) return;
            nint d = HBColor.hb_draw_funcs_create();
            HBColor.hb_draw_funcs_set_move_to_func(d, (nint)(delegate* unmanaged<nint, nint, hb_draw_state_t*, float, float, nint, void>)&MoveTo, 0, 0);
            HBColor.hb_draw_funcs_set_line_to_func(d, (nint)(delegate* unmanaged<nint, nint, hb_draw_state_t*, float, float, nint, void>)&LineTo, 0, 0);
            HBColor.hb_draw_funcs_set_quadratic_to_func(d, (nint)(delegate* unmanaged<nint, nint, hb_draw_state_t*, float, float, float, float, nint, void>)&QuadraticTo, 0, 0);
            HBColor.hb_draw_funcs_set_cubic_to_func(d, (nint)(delegate* unmanaged<nint, nint, hb_draw_state_t*, float, float, float, float, float, float, nint, void>)&CubicTo, 0, 0);
            HBColor.hb_draw_funcs_set_close_path_func(d, (nint)(delegate* unmanaged<nint, nint, hb_draw_state_t*, nint, void>)&ClosePath, 0, 0);
            HBColor.hb_draw_funcs_make_immutable(d);

            nint p = HBColor.hb_paint_funcs_create();
            HBColor.hb_paint_funcs_set_push_transform_func(p, (nint)(delegate* unmanaged<nint, nint, float, float, float, float, float, float, nint, void>)&PushTransform, 0, 0);
            HBColor.hb_paint_funcs_set_pop_transform_func(p, (nint)(delegate* unmanaged<nint, nint, nint, void>)&Restore, 0, 0);
            HBColor.hb_paint_funcs_set_push_clip_glyph_func(p, (nint)(delegate* unmanaged<nint, nint, uint, nint, nint, void>)&PushClipGlyph, 0, 0);
            HBColor.hb_paint_funcs_set_push_clip_rectangle_func(p, (nint)(delegate* unmanaged<nint, nint, float, float, float, float, nint, void>)&PushClipRectangle, 0, 0);
            HBColor.hb_paint_funcs_set_pop_clip_func(p, (nint)(delegate* unmanaged<nint, nint, nint, void>)&Restore, 0, 0);
            HBColor.hb_paint_funcs_set_color_func(p, (nint)(delegate* unmanaged<nint, nint, int, uint, nint, void>)&PaintColor, 0, 0);
            HBColor.hb_paint_funcs_set_linear_gradient_func(p, (nint)(delegate* unmanaged<nint, nint, nint, float, float, float, float, float, float, nint, void>)&LinearGradient, 0, 0);
            HBColor.hb_paint_funcs_set_radial_gradient_func(p, (nint)(delegate* unmanaged<nint, nint, nint, float, float, float, float, float, float, nint, void>)&RadialGradient, 0, 0);
            HBColor.hb_paint_funcs_set_sweep_gradient_func(p, (nint)(delegate* unmanaged<nint, nint, nint, float, float, float, float, nint, void>)&SweepGradient, 0, 0);
            HBColor.hb_paint_funcs_set_push_group_func(p, (nint)(delegate* unmanaged<nint, nint, nint, void>)&PushGroup, 0, 0);
            HBColor.hb_paint_funcs_set_pop_group_func(p, (nint)(delegate* unmanaged<nint, nint, int, nint, void>)&PopGroup, 0, 0);
            HBColor.hb_paint_funcs_make_immutable(p);
            s_drawFuncs = d;
            s_paintFuncs = p;
        }
    }

    [UnmanagedCallersOnly] private static void MoveTo(nint f, nint cr, hb_draw_state_t* st, float x, float y, nint u) => Cairo.cairo_move_to(cr, x, y);
    [UnmanagedCallersOnly] private static void LineTo(nint f, nint cr, hb_draw_state_t* st, float x, float y, nint u) => Cairo.cairo_line_to(cr, x, y);

    [UnmanagedCallersOnly]
    private static void QuadraticTo(nint f, nint cr, hb_draw_state_t* st, float cx, float cy, float x, float y, nint u)
    {
        // Elevate to a cubic from the current point.
        float x0 = st->CurrentX, y0 = st->CurrentY;
        Cairo.cairo_curve_to(cr, x0 + 2f / 3 * (cx - x0), y0 + 2f / 3 * (cy - y0), x + 2f / 3 * (cx - x), y + 2f / 3 * (cy - y), x, y);
    }

    [UnmanagedCallersOnly]
    private static void CubicTo(nint f, nint cr, hb_draw_state_t* st, float c1x, float c1y, float c2x, float c2y, float x, float y, nint u) =>
        Cairo.cairo_curve_to(cr, c1x, c1y, c2x, c2y, x, y);

    [UnmanagedCallersOnly] private static void ClosePath(nint f, nint cr, hb_draw_state_t* st, nint u) => Cairo.cairo_close_path(cr);

    [UnmanagedCallersOnly]
    private static void PushTransform(nint f, nint cr, float xx, float yx, float xy, float yy, float dx, float dy, nint u)
    {
        Cairo.cairo_save(cr);
        var m = new cairo_matrix_t { XX = xx, YX = yx, XY = xy, YY = yy, X0 = dx, Y0 = dy };
        Cairo.cairo_transform(cr, &m);
    }

    [UnmanagedCallersOnly] private static void Restore(nint f, nint cr, nint u) => Cairo.cairo_restore(cr);

    [UnmanagedCallersOnly]
    private static void PushClipGlyph(nint f, nint cr, uint glyph, nint font, nint u)
    {
        Cairo.cairo_save(cr);
        Cairo.cairo_new_path(cr);
        HBColor.hb_font_draw_glyph(font, glyph, s_drawFuncs, cr);
        Cairo.cairo_close_path(cr);
        Cairo.cairo_clip(cr);
    }

    [UnmanagedCallersOnly]
    private static void PushClipRectangle(nint f, nint cr, float xmin, float ymin, float xmax, float ymax, nint u)
    {
        Cairo.cairo_save(cr);
        Cairo.cairo_rectangle(cr, xmin, ymin, xmax - xmin, ymax - ymin);
        Cairo.cairo_clip(cr);
    }

    // hb_color_t is 0xBBGGRRAA.
    private static double R(uint c) => ((c >> 8) & 0xFF) / 255.0;
    private static double G(uint c) => ((c >> 16) & 0xFF) / 255.0;
    private static double B(uint c) => (c >> 24) / 255.0;
    private static double A(uint c) => (c & 0xFF) / 255.0;

    [UnmanagedCallersOnly]
    private static void PaintColor(nint f, nint cr, int isForeground, uint color, nint u)
    {
        Cairo.cairo_set_source_rgba(cr, R(color), G(color), B(color), A(color));
        Cairo.cairo_paint(cr);
    }

    [UnmanagedCallersOnly] private static void PushGroup(nint f, nint cr, nint u)
    {
        Cairo.cairo_save(cr);
        Cairo.cairo_push_group(cr);
    }

    [UnmanagedCallersOnly]
    private static void PopGroup(nint f, nint cr, int mode, nint u)
    {
        Cairo.cairo_pop_group_to_source(cr);
        Cairo.cairo_set_operator(cr, Operator(mode));
        Cairo.cairo_paint(cr);
        Cairo.cairo_restore(cr);
    }

    // hb_paint_composite_mode_t → cairo_operator_t.
    private static int Operator(int mode) => mode switch
    {
        0 => 0,   // clear
        1 => 1,   // src → source
        2 => 6,   // dest
        3 => 2,   // src over → over
        4 => 7,   // dest over
        5 => 3,   // src in → in
        6 => 8,   // dest in
        7 => 4,   // src out → out
        8 => 9,   // dest out
        9 => 5,   // src atop → atop
        10 => 10, // dest atop
        11 => 11, // xor
        12 => 12, // plus → add
        13 => 15, // screen
        14 => 16, // overlay
        15 => 17, // darken
        16 => 18, // lighten
        17 => 19, // color dodge
        18 => 20, // color burn
        19 => 21, // hard light
        20 => 22, // soft light
        21 => 23, // difference
        22 => 24, // exclusion
        23 => 14, // multiply
        24 => 25, // hsl hue
        25 => 26, // hsl saturation
        26 => 27, // hsl color
        27 => 28, // hsl luminosity
        _ => 2,
    };

    private const int MaxStops = 64;

    // Reads a colour line's stops (sorted by offset) into a stack buffer; returns the count.
    private static int ReadStops(nint line, hb_color_stop_t* stops)
    {
        uint count = MaxStops;
        HBColor.hb_color_line_get_color_stops(line, 0, &count, stops);
        int n = (int)count;
        // Insertion sort: lines are short and usually sorted already.
        for (int i = 1; i < n; i++)
        {
            hb_color_stop_t v = stops[i];
            int j = i - 1;
            while (j >= 0 && stops[j].Offset > v.Offset) { stops[j + 1] = stops[j]; j--; }
            stops[j + 1] = v;
        }
        return n;
    }

    private static int Extend(nint line) => HBColor.hb_color_line_get_extend(line) switch
    {
        1 => Cairo.ExtendRepeat,
        2 => Cairo.ExtendReflect,
        _ => Cairo.ExtendPad,
    };

    // Stops normalized to [0, 1] over [min, max] (cairo wants offsets in that range); the gradient
    // geometry is moved to match, as hb-cairo does.
    private static void AddStops(nint pattern, hb_color_stop_t* stops, int n, float min, float max)
    {
        float span = max - min;
        for (int i = 0; i < n; i++)
        {
            uint c = stops[i].Color;
            double t = span > 0 ? (stops[i].Offset - min) / span : 0;
            Cairo.cairo_pattern_add_color_stop_rgba(pattern, t, R(c), G(c), B(c), A(c));
        }
    }

    private static void PaintPattern(nint cr, nint pattern)
    {
        Cairo.cairo_set_source(cr, pattern);
        Cairo.cairo_paint(cr);
        Cairo.cairo_pattern_destroy(pattern);
    }

    [UnmanagedCallersOnly]
    private static void LinearGradient(nint f, nint cr, nint line, float x0, float y0, float x1, float y1, float x2, float y2, nint u)
    {
        hb_color_stop_t* stops = stackalloc hb_color_stop_t[MaxStops];
        int n = ReadStops(line, stops);
        if (n == 0) return;
        float min = stops[0].Offset, max = stops[n - 1].Offset;
        // Project p1 onto the line perpendicular to p0→p2 through p0 (COLRv1 linear gradient).
        float q1x = x1 - x0, q1y = y1 - y0, q2x = x2 - x0, q2y = y2 - y0;
        float s = q2x * q2x + q2y * q2y;
        float px = x1, py = y1;
        if (s > 1e-6f)
        {
            float k = (q2x * q1x + q2y * q1y) / s;
            px = x1 - k * q2x;
            py = y1 - k * q2y;
        }
        double ax = x0 + min * (px - x0), ay = y0 + min * (py - y0);
        double bx = x0 + max * (px - x0), by = y0 + max * (py - y0);
        nint pattern = Cairo.cairo_pattern_create_linear(ax, ay, bx, by);
        Cairo.cairo_pattern_set_extend(pattern, Extend(line));
        AddStops(pattern, stops, n, min, max);
        PaintPattern(cr, pattern);
    }

    [UnmanagedCallersOnly]
    private static void RadialGradient(nint f, nint cr, nint line, float x0, float y0, float r0, float x1, float y1, float r1, nint u)
    {
        hb_color_stop_t* stops = stackalloc hb_color_stop_t[MaxStops];
        int n = ReadStops(line, stops);
        if (n == 0) return;
        float min = stops[0].Offset, max = stops[n - 1].Offset;
        double ax = x0 + min * (x1 - x0), ay = y0 + min * (y1 - y0), ar = r0 + min * (r1 - r0);
        double bx = x0 + max * (x1 - x0), by = y0 + max * (y1 - y0), br = r0 + max * (r1 - r0);
        // Cairo rejects negative radii; COLRv1 radii are non-negative but extrapolation can go below 0.
        if (ar < 0 || br < 0)
        {
            double shift = -Math.Min(ar, br);
            ar += shift;
            br += shift;
        }
        nint pattern = Cairo.cairo_pattern_create_radial(ax, ay, ar, bx, by, br);
        Cairo.cairo_pattern_set_extend(pattern, Extend(line));
        AddStops(pattern, stops, n, min, max);
        PaintPattern(cr, pattern);
    }

    // Cairo has no sweep (conic) gradient: build a mesh of wedges around the centre, split at every
    // stop and every 1/16 turn, with each wedge's edge colours taken from the colour line. Colour is
    // linear in angle between stops, so splitting at stops makes the mesh exact up to the arc
    // approximation of each wedge's outer edge.
    [UnmanagedCallersOnly]
    private static void SweepGradient(nint f, nint cr, nint line, float cx, float cy, float startAngle, float endAngle, nint u)
    {
        hb_color_stop_t* stops = stackalloc hb_color_stop_t[MaxStops];
        int n = ReadStops(line, stops);
        if (n == 0) return;
        int extend = HBColor.hb_color_line_get_extend(line);

        // Radius: far enough to cover the clip region.
        double x1, y1, x2, y2;
        Cairo.cairo_clip_extents(cr, &x1, &y1, &x2, &y2);
        double radius = 0;
        radius = Math.Max(radius, Math.Sqrt((x1 - cx) * (x1 - cx) + (y1 - cy) * (y1 - cy)));
        radius = Math.Max(radius, Math.Sqrt((x2 - cx) * (x2 - cx) + (y1 - cy) * (y1 - cy)));
        radius = Math.Max(radius, Math.Sqrt((x1 - cx) * (x1 - cx) + (y2 - cy) * (y2 - cy)));
        radius = Math.Max(radius, Math.Sqrt((x2 - cx) * (x2 - cx) + (y2 - cy) * (y2 - cy)));
        if (radius <= 0) return;

        if (Math.Abs(endAngle - startAngle) < 1e-6f)
        {
            // Degenerate: pad gives the first colour before the start and the last after it.
            if (extend != 0) return;
        }

        // Split angles: 16 uniform splits plus each stop's angle, sorted.
        const int Uniform = 16;
        double* cuts = stackalloc double[Uniform + MaxStops + 2];
        int m = 0;
        for (int i = 0; i <= Uniform; i++) cuts[m++] = Math.Tau * i / Uniform;
        float sweep = endAngle - startAngle;
        float first = stops[0].Offset, last = stops[n - 1].Offset;
        if (extend == 0 && Math.Abs(sweep) >= 1e-6f)
        {
            for (int i = 0; i < n; i++)
            {
                double a = startAngle + stops[i].Offset * sweep;
                if (a > 0 && a < Math.Tau) cuts[m++] = a;
            }
        }
        else if (Math.Abs(sweep) >= 1e-6f && last > first)
        {
            // Repeat/reflect: add stop angles for every period that falls in [0, 2π].
            double period = (last - first) * sweep;
            if (Math.Abs(period) > 1e-4)
            {
                for (int i = 0; i < n && m < Uniform + MaxStops; i++)
                {
                    double a = startAngle + stops[i].Offset * sweep;
                    double k0 = Math.Floor((0 - a) / Math.Abs(period)) - 1;
                    for (double k = k0; m < Uniform + MaxStops; k++)
                    {
                        double b = a + k * Math.Abs(period);
                        if (b >= Math.Tau) break;
                        if (b > 0) cuts[m++] = b;
                    }
                }
            }
        }
        for (int i = 1; i < m; i++)
        {
            double v = cuts[i];
            int j = i - 1;
            while (j >= 0 && cuts[j] > v) { cuts[j + 1] = cuts[j]; j--; }
            cuts[j + 1] = v;
        }

        nint pattern = Cairo.cairo_pattern_create_mesh();
        for (int i = 0; i + 1 < m; i++)
        {
            double a0 = cuts[i], a1 = cuts[i + 1];
            if (a1 - a0 < 1e-9) continue;
            SweepColor(stops, n, extend, startAngle, sweep, a0, out double r0, out double g0, out double b0, out double al0);
            SweepColor(stops, n, extend, startAngle, sweep, a1, out double r1, out double g1, out double b1, out double al1);
            // Wedge: centre → arc start → arc (one cubic) → arc end → centre.
            double c0 = Math.Cos(a0), s0 = Math.Sin(a0), c1 = Math.Cos(a1), s1 = Math.Sin(a1);
            double k = 4.0 / 3.0 * Math.Tan((a1 - a0) / 4) * radius;
            Cairo.cairo_mesh_pattern_begin_patch(pattern);
            Cairo.cairo_mesh_pattern_move_to(pattern, cx, cy);
            Cairo.cairo_mesh_pattern_line_to(pattern, cx + radius * c0, cy + radius * s0);
            Cairo.cairo_mesh_pattern_curve_to(pattern,
                cx + radius * c0 - k * s0, cy + radius * s0 + k * c0,
                cx + radius * c1 + k * s1, cy + radius * s1 - k * c1,
                cx + radius * c1, cy + radius * s1);
            Cairo.cairo_mesh_pattern_line_to(pattern, cx, cy);
            Cairo.cairo_mesh_pattern_set_corner_color_rgba(pattern, 0, r0, g0, b0, al0);
            Cairo.cairo_mesh_pattern_set_corner_color_rgba(pattern, 1, r0, g0, b0, al0);
            Cairo.cairo_mesh_pattern_set_corner_color_rgba(pattern, 2, r1, g1, b1, al1);
            Cairo.cairo_mesh_pattern_set_corner_color_rgba(pattern, 3, r1, g1, b1, al1);
            Cairo.cairo_mesh_pattern_end_patch(pattern);
        }
        PaintPattern(cr, pattern);
    }

    // The colour line evaluated at an angle (radians, counter-clockwise in font space).
    private static void SweepColor(hb_color_stop_t* stops, int n, int extend, float start, float sweep, double angle,
        out double r, out double g, out double b, out double a)
    {
        double t = Math.Abs(sweep) < 1e-6f ? (angle < start ? double.NegativeInfinity : double.PositiveInfinity) : (angle - start) / sweep;
        double first = stops[0].Offset, last = stops[n - 1].Offset;
        if (extend != 0 && last > first && double.IsFinite(t))
        {
            double span = last - first;
            double u = (t - first) / span;
            if (extend == 1)
            {
                u -= Math.Floor(u);
            }
            else
            {
                u = Math.Abs(u) % 2;
                if (u > 1) u = 2 - u;
            }
            t = first + u * span;
        }
        if (t <= first || n == 1) { Rgba(stops[0].Color, out r, out g, out b, out a); return; }
        if (t >= last) { Rgba(stops[n - 1].Color, out r, out g, out b, out a); return; }
        int i = 1;
        while (i < n - 1 && stops[i].Offset < t) i++;
        double o0 = stops[i - 1].Offset, o1 = stops[i].Offset;
        double f = o1 > o0 ? (t - o0) / (o1 - o0) : 0;
        Rgba(stops[i - 1].Color, out double r0, out double g0, out double b0, out double a0);
        Rgba(stops[i].Color, out double r1, out double g1, out double b1, out double a1);
        r = r0 + (r1 - r0) * f;
        g = g0 + (g1 - g0) * f;
        b = b0 + (b1 - b0) * f;
        a = a0 + (a1 - a0) * f;
    }

    private static void Rgba(uint c, out double r, out double g, out double b, out double a)
    {
        r = R(c);
        g = G(c);
        b = B(c);
        a = A(c);
    }
}
