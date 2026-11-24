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

/// <summary>One bitmap strike of a fixed-size (bitmap) face: <c>FT_Bitmap_Size</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FT_Bitmap_Size
{
    public short Height, Width;
    public CLong Size, XPpem, YPpem; // 26.6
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

/// <summary>A feature turned off (value 0) over the whole buffer: HarfBuzz's global start and end.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct hb_feature_t(uint tag)
{
    public uint Tag = tag;
    public uint Value = 0;
    public uint Start = 0;
    public uint End = uint.MaxValue;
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
    public const byte PixelModeBgra = 7;
    public const int LoadColor = 1 << 20;
    public const long FaceFlagScalable = 1 << 0;
    public const long FaceFlagFixedSizes = 1 << 1;
    public const long FaceFlagColor = 1 << 14;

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
    [LibraryImport(Lib)] public static partial int FT_Select_Size(FT_FaceRec* face, int strikeIndex);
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
    [LibraryImport(Lib)] public static partial nint hb_blob_reference(nint blob);
    [LibraryImport(Lib)] public static partial nint hb_face_create(nint blob, uint index);
    [LibraryImport(Lib)] public static partial void hb_face_destroy(nint face);
    [LibraryImport(Lib)] public static partial nint hb_font_create(nint face);
    [LibraryImport(Lib)] public static partial void hb_font_destroy(nint font);
    [LibraryImport(Lib)] public static partial void hb_font_set_scale(nint font, int xScale, int yScale);
    [LibraryImport(Lib)] public static partial int hb_font_get_h_extents(nint font, hb_font_extents_t* extents);
    [LibraryImport(Lib)] public static partial int hb_ot_metrics_get_position(nint font, uint tag, int* position);
    public const uint MetricsUnderlineSize = 'u' << 24 | 'n' << 16 | 'd' << 8 | 's';
    public const uint MetricsUnderlineOffset = 'u' << 24 | 'n' << 16 | 'd' << 8 | 'o';
    public const uint MetricsStrikeoutSize = 's' << 24 | 't' << 16 | 'r' << 8 | 's';
    public const uint MetricsStrikeoutOffset = 's' << 24 | 't' << 16 | 'r' << 8 | 'o';
    [LibraryImport(Lib)] public static partial nint hb_buffer_create();
    [LibraryImport(Lib)] public static partial void hb_buffer_destroy(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_buffer_clear_contents(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_buffer_add_utf16(nint buffer, char* text, int textLength, uint itemOffset, int itemLength);
    [LibraryImport(Lib)] public static partial void hb_buffer_guess_segment_properties(nint buffer);
    [LibraryImport(Lib)] public static partial void hb_shape(nint font, nint buffer, nint features, uint numFeatures);
    [LibraryImport(Lib)] public static partial hb_glyph_info_t* hb_buffer_get_glyph_infos(nint buffer, uint* length);
    [LibraryImport(Lib)] public static partial hb_glyph_position_t* hb_buffer_get_glyph_positions(nint buffer, uint* length);
    [LibraryImport(Lib)] public static partial void hb_buffer_set_direction(nint buffer, int direction);
    [LibraryImport(Lib)] public static partial void hb_buffer_set_script(nint buffer, uint script);
    [LibraryImport(Lib)] public static partial int hb_font_get_nominal_glyph(nint font, uint unicode, uint* glyph);
    [LibraryImport(Lib)] public static partial nint hb_unicode_funcs_get_default();
    [LibraryImport(Lib)] public static partial int hb_unicode_general_category(nint ufuncs, uint unicode);
    [LibraryImport(Lib)] public static partial uint hb_unicode_script(nint ufuncs, uint unicode);
    [LibraryImport(Lib)] public static partial nint hb_blob_create_from_file(byte* fileName);
    [LibraryImport(Lib)] public static partial byte* hb_blob_get_data(nint blob, uint* length);

    public const int DirectionLtr = 4, DirectionRtl = 5;
    public const int CategoryEnclosingMark = 11, CategoryNonSpacingMark = 12, CategorySpacingMark = 10, CategoryFormat = 1;
    public static readonly uint ScriptCommon = Tag('Z', 'y', 'y', 'y'), ScriptInherited = Tag('Z', 'i', 'n', 'h'), ScriptUnknown = Tag('Z', 'z', 'z', 'z');
    internal static uint Tag(char a, char b, char c, char d) => (uint)a << 24 | (uint)b << 16 | (uint)c << 8 | d;
}

/// <summary>
/// SheenBidi: the Unicode bidirectional algorithm (UAX #9). An algorithm object holds the text's bidi
/// types; a paragraph object holds the resolved levels, one per code unit (codepoint, for UTF-32 input).
/// </summary>
internal static unsafe partial class SheenBidi
{
    private const string Lib = "sheenbidi";
    public const uint EncodingUtf32 = 2;
    public const byte LevelDefaultLtr = 0xFE; // base direction from the first strong character, else LTR

    static SheenBidi() => NativeResolver.Ensure();

    [StructLayout(LayoutKind.Sequential)]
    public struct CodepointSequence { public uint Encoding; public void* Buffer; public nuint Length; }

    [LibraryImport(Lib, EntryPoint = "SBAlgorithmCreate")] public static partial nint AlgorithmCreate(CodepointSequence* sequence);
    [LibraryImport(Lib, EntryPoint = "SBAlgorithmRelease")] public static partial void AlgorithmRelease(nint algorithm);
    /// <summary>A paragraph from <paramref name="offset"/> up to and including its paragraph separator, or 0.</summary>
    [LibraryImport(Lib, EntryPoint = "SBAlgorithmCreateParagraph")] public static partial nint CreateParagraph(nint algorithm, nuint offset, nuint length, byte baseLevel);
    [LibraryImport(Lib, EntryPoint = "SBParagraphRelease")] public static partial void ParagraphRelease(nint paragraph);
    [LibraryImport(Lib, EntryPoint = "SBParagraphGetLength")] public static partial nuint ParagraphLength(nint paragraph);
    [LibraryImport(Lib, EntryPoint = "SBParagraphGetBaseLevel")] public static partial byte ParagraphBaseLevel(nint paragraph);
    [LibraryImport(Lib, EntryPoint = "SBParagraphGetLevelsPtr")] public static partial byte* ParagraphLevels(nint paragraph);
}

/// <summary>libunibreak: Unicode line breaking (UAX #14).</summary>
internal static unsafe partial class UniBreak
{
    private const string Lib = "unibreak";
    public const byte MustBreak = 0, AllowBreak = 1, NoBreak = 2, InsideAChar = 3;

    static UniBreak() => NativeResolver.Ensure();

    [LibraryImport(Lib, EntryPoint = "init_linebreak")] public static partial void InitLineBreak();
    [LibraryImport(Lib, EntryPoint = "set_linebreaks_utf16")] public static partial void SetLineBreaksUtf16(char* text, nuint length, byte* language, byte* breaks);
}

/// <summary>Fontconfig, for finding a fallback font that covers a character (Linux).</summary>
internal static unsafe partial class Fc
{
    private const string Lib = "fontconfig";
    public const int MatchPattern = 0, ResultMatch = 0;

    static Fc() => NativeResolver.Ensure();

    [LibraryImport(Lib)] public static partial int FcInit();
    [LibraryImport(Lib)] public static partial nint FcPatternCreate();
    [LibraryImport(Lib)] public static partial void FcPatternDestroy(nint pattern);
    [LibraryImport(Lib)] public static partial int FcPatternAddString(nint pattern, byte* obj, byte* value);
    [LibraryImport(Lib)] public static partial int FcPatternAddInteger(nint pattern, byte* obj, int value);
    [LibraryImport(Lib)] public static partial int FcPatternAddBool(nint pattern, byte* obj, int value);
    [LibraryImport(Lib)] public static partial int FcPatternAddCharSet(nint pattern, byte* obj, nint charset);
    [LibraryImport(Lib)] public static partial int FcPatternGetString(nint pattern, byte* obj, int n, byte** value);
    [LibraryImport(Lib)] public static partial int FcPatternGetInteger(nint pattern, byte* obj, int n, int* value);
    [LibraryImport(Lib)] public static partial int FcPatternGetCharSet(nint pattern, byte* obj, int n, nint* charset);
    [LibraryImport(Lib)] public static partial nint FcCharSetCreate();
    [LibraryImport(Lib)] public static partial void FcCharSetDestroy(nint charset);
    [LibraryImport(Lib)] public static partial int FcCharSetAddChar(nint charset, uint ucs4);
    [LibraryImport(Lib)] public static partial int FcCharSetHasChar(nint charset, uint ucs4);
    [LibraryImport(Lib)] public static partial int FcConfigSubstitute(nint config, nint pattern, int kind);
    [LibraryImport(Lib)] public static partial void FcDefaultSubstitute(nint pattern);
    [LibraryImport(Lib)] public static partial nint FcFontMatch(nint config, nint pattern, int* result);
}

internal static class NativeResolver
{
    // An assembly can register only one resolver; both binding classes share this one.
    static NativeResolver() => NativeLibrary.SetDllImportResolver(typeof(NativeResolver).Assembly, Resolve);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Ensure() { }

    private static readonly Dictionary<string, bool> s_available = new();

    /// <summary>
    /// Whether gpu-cs's own native build is linked into the executable (NativeAOT with
    /// <c>GpuCsStaticNative</c>): its libraries are then called directly and never loaded from the system.
    /// </summary>
    public static bool Linked => GpuCs.Interop.GpuCsNative.Linked;

    // The libraries gpu-cs's native build provides: linked in, or in gpucs-native next to the app.
    private static bool Ours(string name) => name is "harfbuzz" or "freetype" or "sheenbidi" or "unibreak";

    /// <summary>Whether an optional native library (sheenbidi, unibreak, fontconfig) can be loaded.</summary>
    public static bool Has(string name)
    {
        if (Linked && Ours(name)) return true;
        lock (s_available)
        {
            if (!s_available.TryGetValue(name, out bool ok)) s_available[name] = ok = Resolve(name, typeof(NativeResolver).Assembly, null) != 0;
            return ok;
        }
    }

    /// <summary>Whether a native library loads and exports <paramref name="symbol"/>.</summary>
    public static bool HasExport(string name, string symbol)
    {
        if (Linked && Ours(name)) return true; // linked in: the build has every symbol gpu-cs binds
        nint h = Resolve(name, typeof(NativeResolver).Assembly, null);
        return h != 0 && NativeLibrary.TryGetExport(h, symbol, out _);
    }

    public static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (Ours(name) && GpuCs.Interop.GpuCsNative.TryLoad(out nint own)) return own;
        string[] candidates = name switch
        {
            "freetype" => OperatingSystem.IsWindows() ? ["freetype.dll"]
                : OperatingSystem.IsMacOS() ? ["libfreetype.6.dylib", "libfreetype.dylib"]
                : ["libfreetype.so.6", "libfreetype.so"],
            "harfbuzz" => OperatingSystem.IsWindows() ? ["harfbuzz.dll"]
                : OperatingSystem.IsMacOS() ? ["libharfbuzz.0.dylib", "libharfbuzz.dylib"]
                : ["libharfbuzz.so.0", "libharfbuzz.so"],
            "sheenbidi" => OperatingSystem.IsWindows() ? ["SheenBidi.dll", "sheenbidi.dll"]
                : OperatingSystem.IsMacOS() ? ["libSheenBidi.dylib"]
                : ["libSheenBidi.so", "libsheenbidi.so"],
            "unibreak" => OperatingSystem.IsWindows() ? ["unibreak.dll", "libunibreak-6.dll"]
                : OperatingSystem.IsMacOS() ? ["libunibreak.6.dylib", "libunibreak.dylib"]
                : ["libunibreak.so.6", "libunibreak.so.5", "libunibreak.so"],
            "fontconfig" => OperatingSystem.IsWindows() ? ["fontconfig-1.dll", "fontconfig.dll"]
                : OperatingSystem.IsMacOS() ? ["libfontconfig.1.dylib", "libfontconfig.dylib"]
                : ["libfontconfig.so.1", "libfontconfig.so"],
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

/// <summary>
/// ICU's word break iterator, used for the scripts written without spaces whose words come from a
/// dictionary (UAX #14 class SA): Thai, Lao, Khmer and Myanmar. ICU ships with the OS: <c>icu.dll</c> on
/// Windows 10+, <c>libicucore</c> on macOS, <c>libicuuc.so.NN</c> on Linux, where the exports carry the version as a suffix (<c>ubrk_open_77</c>), so everything is resolved at run time.
/// </summary>
internal static unsafe class Icu
{
    public const int UbrkWord = 1;
    public const int UbrkDone = -1;

    private static readonly object s_lock = new();
    private static bool s_tried;
    private static delegate* unmanaged<int, byte*, char*, int, int*, nint> s_open;
    private static delegate* unmanaged<nint, char*, int, int*, void> s_setText;
    private static delegate* unmanaged<nint, int> s_first;
    private static delegate* unmanaged<nint, int> s_next;
    private static delegate* unmanaged<nint, void> s_close;

    public static bool Available
    {
        get
        {
            lock (s_lock)
            {
                if (!s_tried) { s_tried = true; Load(); }
                return s_open != null;
            }
        }
    }

    private static void Load()
    {
        if (Environment.GetEnvironmentVariable("GPUCS_ICU") == "0") return;
        if (OperatingSystem.IsWindows())
        {
            foreach (string name in (string[])["icu.dll", "icuuc.dll"])
                if (NativeLibrary.TryLoad(name, out nint h) && Bind(h, "")) return;
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (string name in (string[])["libicucore.A.dylib", "/usr/lib/libicucore.A.dylib", "libicucore.dylib"])
                if (NativeLibrary.TryLoad(name, out nint h) && Bind(h, "")) return;
        }
        else
        {
            if (NativeLibrary.TryLoad("libicuuc.so", out nint any))
            {
                if (Bind(any, "")) return;
                for (int v = 99; v >= 50; v--) if (Bind(any, "_" + v)) return;
            }
            for (int v = 99; v >= 50; v--)
                if (NativeLibrary.TryLoad("libicuuc.so." + v, out nint h) && (Bind(h, "_" + v) || Bind(h, ""))) return;
        }
    }

    private static bool Bind(nint lib, string suffix)
    {
        if (!NativeLibrary.TryGetExport(lib, "ubrk_open" + suffix, out nint open)
            || !NativeLibrary.TryGetExport(lib, "ubrk_setText" + suffix, out nint setText)
            || !NativeLibrary.TryGetExport(lib, "ubrk_first" + suffix, out nint first)
            || !NativeLibrary.TryGetExport(lib, "ubrk_next" + suffix, out nint next)
            || !NativeLibrary.TryGetExport(lib, "ubrk_close" + suffix, out nint close))
            return false;
        s_setText = (delegate* unmanaged<nint, char*, int, int*, void>)setText;
        s_first = (delegate* unmanaged<nint, int>)first;
        s_next = (delegate* unmanaged<nint, int>)next;
        s_close = (delegate* unmanaged<nint, void>)close;
        s_open = (delegate* unmanaged<int, byte*, char*, int, int*, nint>)open;
        return true;
    }

    /// <summary>A root-locale word iterator (dictionaries are chosen by script), or 0.</summary>
    public static nint OpenWordIterator()
    {
        if (!Available) return 0;
        int status = 0;
        byte* locale = stackalloc byte[1];
        locale[0] = 0;
        nint it = s_open(UbrkWord, locale, null, 0, &status);
        return status > 0 ? 0 : it; // U_FAILURE(status) is status > 0
    }

    public static bool SetText(nint it, char* text, int length)
    {
        int status = 0;
        s_setText(it, text, length, &status);
        return status <= 0;
    }

    public static int First(nint it) => s_first(it);
    public static int Next(nint it) => s_next(it);
    public static void Close(nint it) { if (it != 0) s_close(it); }
}
