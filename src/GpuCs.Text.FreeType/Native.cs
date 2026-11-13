using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GpuCs.Text.FreeType;

// Hand-written bindings for the small FreeType and HarfBuzz surface we use. All signatures are
// blittable (no marshalling stubs), so they are NativeAOT-safe. FT_Long/FT_Pos are C `long`
// (CLong): 64-bit on Linux/macOS, 32-bit on Windows. Struct layouts follow freetype.h 2.13.

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FT_FaceRec
{
    public CLong NumFaces, FaceIndex, FaceFlags, StyleFlags, NumGlyphs;
    public nint FamilyName, StyleName;
    public int NumFixedSizes;
    public nint AvailableSizes;
    public int NumCharmaps;
    public nint Charmaps;
    public nint GenericData, GenericFinalizer;
    public CLong BBoxXMin, BBoxYMin, BBoxXMax, BBoxYMax;
    public ushort UnitsPerEm;
    public short Ascender, Descender, Height, MaxAdvanceWidth, MaxAdvanceHeight, UnderlinePosition, UnderlineThickness;
    public FT_GlyphSlotRec* Glyph;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FT_GlyphSlotRec
{
    public nint Library, Face, Next;
    public uint GlyphIndex;
    public nint GenericData, GenericFinalizer;
    public CLong MetricsWidth, MetricsHeight, HoriBearingX, HoriBearingY, HoriAdvance, VertBearingX, VertBearingY, VertAdvance;
    public CLong LinearHoriAdvance, LinearVertAdvance;
    public CLong AdvanceX, AdvanceY;
    public int Format;
    public FT_Bitmap Bitmap;
    public int BitmapLeft;
    public int BitmapTop;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FT_Bitmap
{
    public uint Rows;
    public uint Width;
    public int Pitch;
    public byte* Buffer;
    public ushort NumGrays;
    public byte PixelMode;
    public byte PaletteMode;
    public nint Palette;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FT_Vector
{
    public CLong X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct hb_glyph_info_t
{
    public uint Codepoint, Mask, Cluster, Var1, Var2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct hb_glyph_position_t
{
    public int XAdvance, YAdvance, XOffset, YOffset, Var;
}

[StructLayout(LayoutKind.Sequential)]
internal struct hb_font_extents_t
{
    public int Ascender, Descender, LineGap;
    public int R9, R8, R7, R6, R5, R4, R3, R2, R1;
}

internal static unsafe partial class FT
{
    private const string Lib = "freetype";
    public const int LoadRender = 0x4;
    public const int LoadTargetLight = 1 << 16;
    public const byte PixelModeGray = 2;

    static FT() => NativeResolver.Ensure();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureResolver() { }

    [LibraryImport(Lib)] public static partial int FT_Init_FreeType(nint* library);
    [LibraryImport(Lib)] public static partial int FT_Done_FreeType(nint library);
    [LibraryImport(Lib)] public static partial int FT_New_Memory_Face(nint library, byte* data, CLong size, CLong index, FT_FaceRec** face);
    [LibraryImport(Lib)] public static partial int FT_Done_Face(FT_FaceRec* face);
    [LibraryImport(Lib)] public static partial int FT_Set_Char_Size(FT_FaceRec* face, CLong width, CLong height, uint hres, uint vres);
    [LibraryImport(Lib)] public static partial void FT_Set_Transform(FT_FaceRec* face, nint matrix, FT_Vector* delta);
    [LibraryImport(Lib)] public static partial int FT_Load_Glyph(FT_FaceRec* face, uint glyphIndex, int loadFlags);
}

internal static unsafe partial class HB
{
    private const string Lib = "harfbuzz";
    public const int MemoryModeReadonly = 1;

    static HB() => NativeResolver.Ensure();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnsureResolver() { }

    [LibraryImport(Lib)] public static partial nint hb_blob_create(byte* data, uint length, int mode, nint userData, nint destroy);
    [LibraryImport(Lib)] public static partial void hb_blob_destroy(nint blob);
    [LibraryImport(Lib)] public static partial nint hb_face_create(nint blob, uint index);
    [LibraryImport(Lib)] public static partial void hb_face_destroy(nint face);
    [LibraryImport(Lib)] public static partial nint hb_font_create(nint face);
    [LibraryImport(Lib)] public static partial void hb_font_destroy(nint font);
    [LibraryImport(Lib)] public static partial void hb_font_set_scale(nint font, int xScale, int yScale);
    [LibraryImport(Lib)] public static partial int hb_font_get_h_extents(nint font, hb_font_extents_t* extents);
    [LibraryImport(Lib)] public static partial nint hb_buffer_create();
    [LibraryImport(Lib)] public static partial void hb_buffer_destroy(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_buffer_clear_contents(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_buffer_add_utf16(nint buffer, char* text, int textLength, uint itemOffset, int itemLength);
    [LibraryImport(Lib)] public static partial void hb_buffer_guess_segment_properties(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_shape(nint font, nint buffer, nint features, uint numFeatures);
    [LibraryImport(Lib)] public static partial hb_glyph_info_t* hb_buffer_get_glyph_infos(nint buffer, uint* length);
    [LibraryImport(Lib)] public static partial hb_glyph_position_t* hb_buffer_get_glyph_positions(nint buffer, uint* length);
}

internal static class NativeResolver
{
    // An assembly can register only one resolver; both binding classes share this one.
    static NativeResolver() => NativeLibrary.SetDllImportResolver(typeof(NativeResolver).Assembly, Resolve);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Ensure() { }

    public static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        string[] candidates = name switch
        {
            "freetype" => OperatingSystem.IsWindows() ? ["freetype.dll"]
                : OperatingSystem.IsMacOS() ? ["libfreetype.6.dylib", "libfreetype.dylib"]
                : ["libfreetype.so.6", "libfreetype.so"],
            "harfbuzz" => OperatingSystem.IsWindows() ? ["harfbuzz.dll"]
                : OperatingSystem.IsMacOS() ? ["libharfbuzz.0.dylib", "libharfbuzz.dylib"]
                : ["libharfbuzz.so.0", "libharfbuzz.so"],
            _ => [],
        };
        foreach (string candidate in candidates)
        {
            string local = Path.Combine(AppContext.BaseDirectory, candidate);
            if (File.Exists(local) && NativeLibrary.TryLoad(local, out nint h)) return h;
            if (NativeLibrary.TryLoad(candidate, out h)) return h;
        }
        return 0;
    }
}
