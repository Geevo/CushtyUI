using System.Runtime.InteropServices;

namespace GpuCs.Text.FreeType;

/// <summary>
/// The set of fonts an app can use, loaded once into native memory and shared read-only by the
/// application-thread shaper and the render-thread rasterizer (each keeps its own FreeType/HarfBuzz
/// objects, so neither needs locks). Register fonts before the host starts.
/// </summary>
public sealed unsafe class FontLibrary : IDisposable
{
    internal readonly record struct FontData(nint Data, int Length, string Path);

    private readonly List<FontData> _fonts = new();

    internal int Count => _fonts.Count;
    internal FontData this[int index] => _fonts[index];

    /// <summary>Font file paths in registration order (index = <see cref="FontId"/>).</summary>
    public IEnumerable<string> Paths => _fonts.Select(f => f.Path);

    public FontId Add(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        nint data = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)data, bytes.Length));
        _fonts.Add(new FontData(data, bytes.Length, path));
        return new FontId(_fonts.Count - 1);
    }

    /// <summary>
    /// Registers a regular (id 0) and bold (id 1) UI sans-serif from well-known system locations.
    /// <c>GPUCS_FONT</c> / <c>GPUCS_FONT_BOLD</c> override them. Returns null if none is found.
    /// </summary>
    public static FontLibrary? CreateDefault()
    {
        string? regular = Environment.GetEnvironmentVariable("GPUCS_FONT") is { Length: > 0 } r && File.Exists(r) ? r : FirstExisting(RegularCandidates);
        if (regular == null) return null;
        string bold = Environment.GetEnvironmentVariable("GPUCS_FONT_BOLD") is { Length: > 0 } b && File.Exists(b) ? b : FirstExisting(BoldCandidates) ?? regular;
        var library = new FontLibrary();
        library.Add(regular);
        library.Add(bold);
        return library;
    }

    private static string? FirstExisting(string[] paths)
    {
        foreach (string p in paths) if (File.Exists(p)) return p;
        return null;
    }

    private static readonly string[] RegularCandidates =
    [
        "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/noto/NotoSans-Regular.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        @"C:\Windows\Fonts\segoeui.ttf",
        "/System/Library/Fonts/Supplemental/Arial.ttf",
        "/Library/Fonts/Arial.ttf",
    ];

    private static readonly string[] BoldCandidates =
    [
        "/usr/share/fonts/google-noto/NotoSans-SemiBold.ttf",
        "/usr/share/fonts/google-noto/NotoSans-Bold.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf",
        "/usr/share/fonts/noto/NotoSans-Bold.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-Bold.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
        @"C:\Windows\Fonts\seguisb.ttf",
        "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
        "/Library/Fonts/Arial Bold.ttf",
    ];

    /// <summary>Creates a shaper for one thread (the application thread).</summary>
    public HarfBuzzShaper CreateShaper() => new(this);

    /// <summary>Creates a rasterizer for one thread (the render thread).</summary>
    public FreeTypeRasterizer CreateRasterizer() => new(this);

    public void Dispose()
    {
        foreach (FontData f in _fonts) NativeMemory.Free((void*)f.Data);
        _fonts.Clear();
    }
}

/// <summary>HarfBuzz shaping with HarfBuzz's built-in OpenType font functions. One instance per thread.</summary>
public sealed unsafe class HarfBuzzShaper : ITextShaper, IDisposable
{
    private readonly FontLibrary _library;
    private nint[] _blobs = [], _faces = [], _fonts = [];
    private readonly nint _buffer;

    internal HarfBuzzShaper(FontLibrary library)
    {
        HB.EnsureResolver();
        _library = library;
        _buffer = HB.hb_buffer_create();
    }

    private nint Font(FontId id, float size)
    {
        int i = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        if (i >= _fonts.Length)
        {
            int n = _library.Count;
            Array.Resize(ref _blobs, n);
            Array.Resize(ref _faces, n);
            Array.Resize(ref _fonts, n);
        }
        if (_fonts[i] == 0)
        {
            FontLibrary.FontData data = _library[i];
            _blobs[i] = HB.hb_blob_create((byte*)data.Data, (uint)data.Length, HB.MemoryModeReadonly, 0, 0);
            _faces[i] = HB.hb_face_create(_blobs[i], 0);
            _fonts[i] = HB.hb_font_create(_faces[i]);
        }
        int scale = (int)MathF.Round(size * 64);
        HB.hb_font_set_scale(_fonts[i], scale, scale);
        return _fonts[i];
    }

    public FontMetrics GetMetrics(FontId font, float size)
    {
        hb_font_extents_t e;
        HB.hb_font_get_h_extents(Font(font, size), &e);
        return new FontMetrics(e.Ascender / 64f, -e.Descender / 64f, e.LineGap / 64f);
    }

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        nint hbFont = Font(font, size);
        HB.hb_buffer_clear_contents(_buffer);
        fixed (char* p = text) HB.hb_buffer_add_utf16(_buffer, p, text.Length, 0, text.Length);
        HB.hb_buffer_guess_segment_properties(_buffer);
        HB.hb_shape(hbFont, _buffer, 0, 0);

        uint count;
        hb_glyph_info_t* infos = HB.hb_buffer_get_glyph_infos(_buffer, &count);
        hb_glyph_position_t* positions = HB.hb_buffer_get_glyph_positions(_buffer, &count);
        if (glyphs.Length < count) Array.Resize(ref glyphs, Math.Max((int)count, glyphs.Length * 2));
        float pen = 0;
        for (int i = 0; i < count; i++)
        {
            ref ShapedGlyph g = ref glyphs[i];
            g.Glyph = infos[i].Codepoint;
            g.Cluster = (int)infos[i].Cluster;
            g.Advance = positions[i].XAdvance / 64f;
            g.X = pen + positions[i].XOffset / 64f;
            g.Y = -positions[i].YOffset / 64f;
            pen += g.Advance;
        }
        return (int)count;
    }

    public void Dispose()
    {
        for (int i = 0; i < _fonts.Length; i++)
        {
            if (_fonts[i] != 0) HB.hb_font_destroy(_fonts[i]);
            if (_faces[i] != 0) HB.hb_face_destroy(_faces[i]);
            if (_blobs[i] != 0) HB.hb_blob_destroy(_blobs[i]);
        }
        _fonts = _faces = _blobs = [];
        HB.hb_buffer_destroy(_buffer);
    }
}

/// <summary>FreeType rasterization (light hinting, 8-bit coverage, subpixel pen offsets). One instance per thread.</summary>
public sealed unsafe class FreeTypeRasterizer : IGlyphRasterizer, IDisposable
{
    private readonly FontLibrary _library;
    private readonly nint _ft;
    private nint[] _faces = [];
    private float[] _sizes = [];

    internal FreeTypeRasterizer(FontLibrary library)
    {
        FT.EnsureResolver();
        _library = library;
        nint ft;
        if (FT.FT_Init_FreeType(&ft) != 0) throw new InvalidOperationException("FT_Init_FreeType failed.");
        _ft = ft;
    }

    private FT_FaceRec* Face(FontId id, float pixelSize)
    {
        int i = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        if (i >= _faces.Length)
        {
            Array.Resize(ref _faces, _library.Count);
            Array.Resize(ref _sizes, _library.Count);
        }
        if (_faces[i] == 0)
        {
            FontLibrary.FontData data = _library[i];
            FT_FaceRec* f;
            if (FT.FT_New_Memory_Face(_ft, (byte*)data.Data, new CLong(data.Length), new CLong(0), &f) != 0) return null;
            _faces[i] = (nint)f;
        }
        var face = (FT_FaceRec*)_faces[i];
        if (_sizes[i] != pixelSize)
        {
            // 26.6 points at 72 dpi == pixels.
            FT.FT_Set_Char_Size(face, new CLong(0), new CLong((nint)MathF.Round(pixelSize * 64)), 72, 72);
            _sizes[i] = pixelSize;
        }
        return face;
    }

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        FT_FaceRec* face = Face(font, pixelSize);
        if (face == null) return false;
        var delta = new FT_Vector { X = new CLong((nint)MathF.Round(subpixelX * 64)), Y = new CLong(0) };
        FT.FT_Set_Transform(face, 0, &delta);
        if (FT.FT_Load_Glyph(face, glyph, FT.LoadRender | FT.LoadTargetLight) != 0) return false;
        FT_GlyphSlotRec* slot = face->Glyph;
        ref FT_Bitmap bmp = ref slot->Bitmap;
        if (bmp.PixelMode != FT.PixelModeGray || bmp.Buffer == null) return true; // empty (space) or unsupported (colour) glyph
        int pitch = Math.Abs(bmp.Pitch);
        image = new GlyphImage(new ReadOnlySpan<byte>(bmp.Buffer, pitch * (int)bmp.Rows), (int)bmp.Width, (int)bmp.Rows, bmp.Pitch, slot->BitmapLeft, slot->BitmapTop);
        return true;
    }

    public void Dispose()
    {
        foreach (nint f in _faces) if (f != 0) FT.FT_Done_Face((FT_FaceRec*)f);
        _faces = [];
        FT.FT_Done_FreeType(_ft);
    }
}
