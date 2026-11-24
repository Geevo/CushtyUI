using System.Runtime.InteropServices;

namespace GpuCs.Text.FreeType;

/// <summary>
/// The set of fonts an app can use, memory-mapped once and shared read-only by the application-thread
/// shaper and the render-thread rasterizer (each keeps its own FreeType/HarfBuzz objects, so neither
/// needs locks). Fonts are only ever appended: the shaper may add a fallback font while the render
/// thread draws, and a glyph never reaches the render thread before the font it names is published.
/// </summary>
public sealed unsafe class FontLibrary : IDisposable
{
    internal readonly record struct FontData(nint Blob, nint Data, int Length, int FaceIndex, string Path, bool Fallback, bool Emoji = false, bool NoLigatures = false);

    private FontData[] _fonts = new FontData[8];
    private int _count;
    private readonly object _gate = new();

    internal int Count => Volatile.Read(ref _count);
    // A shaper or rasterizer takes its own reference to a font's blob, so one still drawing after the library is
    // disposed reads mapped memory; a font asked for after that is an error, not a read of an unmapped file.
    internal FontData this[int index]
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Volatile.Read(ref _fonts)[index];
        }
    }

    private bool _disposed;

    /// <summary>Font file paths in registration order (index = <see cref="FontId"/>).</summary>
    public IEnumerable<string> Paths
    {
        get
        {
            var paths = new List<string>(Count);
            for (int i = 0; i < Count; i++) paths.Add(this[i].Path);
            return paths;
        }
    }

    /// <summary>
    /// Registers a font an app names directly (regular, bold, ...). <paramref name="ligatures"/> false shapes it with
    /// the font's ligatures and contextual alternates off, as a code editor shows <c>&lt;=</c> and <c>=&gt;</c> as
    /// typed in a programming font that joins them (JetBrains Mono, Fira Code); the same file added both ways is two
    /// fonts.
    /// </summary>
    public FontId Add(string path, int faceIndex = 0, bool ligatures = true) =>
        AddCore(path, faceIndex, fallback: false, noLigatures: !ligatures) is int id and >= 0
            ? new FontId(id)
            : throw new FileNotFoundException("Font not found or empty.", path);

    /// <summary>
    /// Registers a font used only for characters the requested font lacks. Returns false if it can't be read.
    /// <paramref name="emoji"/> marks an emoji font: emoji (and characters followed by U+FE0F) prefer it.
    /// </summary>
    public bool AddFallback(string path, int faceIndex = 0, bool emoji = false) => AddCore(path, faceIndex, fallback: true, emoji) >= 0;

    /// <summary>
    /// Whether colour bitmap glyphs (CBDT/CBLC as in Noto Color Emoji on many distributions, sbix as in Apple
    /// Color Emoji) are drawn in colour. They need only FreeType (built with libpng); <c>GPUCS_COLOR_EMOJI=0</c>
    /// turns them off along with COLR painting.
    /// </summary>
    public static bool ColorBitmapsSupported { get; } = Environment.GetEnvironmentVariable("GPUCS_COLOR_EMOJI") != "0";

    private int AddCore(string path, int faceIndex, bool fallback, bool emoji = false, bool noLigatures = false)
    {
        lock (_gate)
        {
            for (int i = 0; i < _count; i++)
                if (_fonts[i].Path == path && _fonts[i].FaceIndex == faceIndex && _fonts[i].NoLigatures == noLigatures)
                {
                    // Only the shaper (the thread calling this) reads Emoji; the other fields are unchanged.
                    if (emoji && !_fonts[i].Emoji) _fonts[i] = _fonts[i] with { Emoji = true };
                    return i;
                }
            HB.EnsureResolver();
            byte[] name = NullTerminated(path);
            nint blob = FromFile(name); // memory-mapped where the platform allows
            uint length;
            byte* data = HB.hb_blob_get_data(blob, &length);
            if (data == null || length == 0)
            {
                HB.hb_blob_destroy(blob);
                return -1;
            }
            if (_count == _fonts.Length)
            {
                var grown = new FontData[_fonts.Length * 2];
                _fonts.CopyTo(grown, 0);
                Volatile.Write(ref _fonts, grown);
            }
            _fonts[_count] = new FontData(blob, (nint)data, (int)length, faceIndex, path, fallback, emoji, noLigatures);
            Volatile.Write(ref _count, _count + 1);
            return _count - 1;
        }
    }

    /// <summary>
    /// Registers a regular (id 0), bold (id 1), italic (id 2) and bold italic (id 3) UI sans-serif from well-known
    /// system locations (a missing italic is the upright font). <c>GPUCS_FONT</c>, <c>GPUCS_FONT_BOLD</c>,
    /// <c>GPUCS_FONT_ITALIC</c> and <c>GPUCS_FONT_BOLD_ITALIC</c> override them. Returns null if none is found.
    /// Characters these fonts lack are drawn with fallback fonts found on demand (fontconfig on Linux,
    /// a list of well-known fonts elsewhere); <c>GPUCS_FONT_FALLBACK=0</c> turns that off.
    /// </summary>
    public static FontLibrary? CreateDefault() => CreateDefault(null);

    /// <summary>
    /// As <see cref="CreateDefault()"/>, with the app's own UI faces in <paramref name="app"/> (files it ships, say)
    /// taking the place of the system's. The environment variables still win, and a face the app leaves out (or
    /// whose file is missing) comes from the system as before.
    /// </summary>
    public static FontLibrary? CreateDefault(UiFontFiles? app)
    {
        string? regular = Pick("GPUCS_FONT", app?.Regular) ?? FirstExisting(RegularCandidates);
        if (regular == null) return null;
        string bold = Pick("GPUCS_FONT_BOLD", app?.Bold) ?? FirstExisting(BoldCandidates) ?? regular;
        string italic = Pick("GPUCS_FONT_ITALIC", app?.Italic) ?? FirstExisting(ItalicCandidates) ?? regular;
        string boldItalic = Pick("GPUCS_FONT_BOLD_ITALIC", app?.BoldItalic) ?? FirstExisting(BoldItalicCandidates) ?? bold;
        var library = new FontLibrary();
        library.Add(regular);
        library.Add(bold);
        library.Add(italic);
        library.Add(boldItalic);
        library.DiscoverFallbacks = Environment.GetEnvironmentVariable("GPUCS_FONT_FALLBACK") != "0";
        return library;
    }

    private static string? Pick(string variable, string? app) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } env && File.Exists(env) ? env
        : app is { Length: > 0 } && File.Exists(app) ? app : null;

    /// <summary>
    /// Whether colour glyphs (COLR emoji) are painted in colour: needs cairo and HarfBuzz 7.0+, and is off
    /// with <c>GPUCS_COLOR_EMOJI=0</c>. Otherwise emoji come from a monochrome emoji font.
    /// </summary>
    public static bool ColorGlyphsSupported => ColorGlyphPainter.Supported;

    /// <summary>Whether <see cref="TryDiscover"/> may look for system fonts. Off for libraries built by hand.</summary>
    public bool DiscoverFallbacks { get; set; }

    private readonly Dictionary<uint, bool> _discovered = new();
    private bool _candidatesAdded;

    /// <summary>
    /// Looks for a system font covering <paramref name="codepoint"/> and registers it as a fallback.
    /// Returns true if a font was added (the caller then re-checks the fallbacks). Each codepoint is
    /// looked up once.
    /// </summary>
    public bool TryDiscover(uint codepoint)
    {
        if (!DiscoverFallbacks) return false;
        lock (_gate)
        {
            if (_discovered.ContainsKey(codepoint)) return false;
            int before = _count;
            if (NativeResolver.Has("fontconfig")) FontConfigLookup(codepoint);
            else if (!_candidatesAdded)
            {
                _candidatesAdded = true;
                if (ColorGlyphPainter.Supported)
                    foreach (string path in ColorEmojiCandidates) if (File.Exists(path)) AddCore(path, 0, fallback: true, emoji: true);
                if (ColorBitmapsSupported)
                    foreach (string path in ColorBitmapEmojiCandidates) if (File.Exists(path)) AddCore(path, 0, fallback: true, emoji: true);
                foreach (string path in FallbackCandidates) if (File.Exists(path)) AddCore(path, 0, fallback: true);
            }
            _discovered[codepoint] = _count > before;
            return _count > before;
        }
    }

    private static bool s_fcInit;

    /// <summary>
    /// Emoji in the supplementary planes (faces, gestures, flags' regional indicators...). They are looked
    /// up in an emoji font, which also joins ZWJ sequences, skin tones and flags into single glyphs.
    /// </summary>
    internal static bool IsEmoji(uint codepoint) => codepoint is >= 0x1F000 and <= 0x1FAFF || IsBmpEmojiPresentation(codepoint);

    // The characters below U+10000 that Unicode gives emoji presentation by default (Emoji_Presentation=Yes in emoji-data.txt:
    // ⚡ ✅ ❌ ⭐ ✨ and so on): system apps show them in colour, so they take the emoji font. The rest of the BMP's emoji
    // (✔ ❤ ☺ ...) default to text and keep their text fonts.
    private static bool IsBmpEmojiPresentation(uint cp) => cp switch
    {
        0x231A or 0x231B or >= 0x23E9 and <= 0x23EC or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 => true,
        >= 0x2648 and <= 0x2653 or 0x267F or 0x2693 or 0x26A1 or 0x26AA or 0x26AB or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 => true,
        0x26CE or 0x26D4 or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705 or 0x270A or 0x270B or 0x2728 => true,
        0x274C or 0x274E or >= 0x2753 and <= 0x2755 or 0x2757 or >= 0x2795 and <= 0x2797 or 0x27B0 or 0x27BF => true,
        0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 => true,
        _ => false,
    };

    // Emoji are asked for in colour (color=true) when the match can be drawn in colour: COLR paint when
    // cairo is present, or colour bitmaps (CBDT, sbix), which need only FreeType. Otherwise without colour
    // (color=false), so glyphs are drawn as coverage: COLR-only fonts without cairo have no outlines to
    // draw. Noto Color Emoji (COLRv1 on Fedora, CBDT on Debian/Ubuntu) and Noto Emoji are the usual matches.
    private void FontConfigLookup(uint codepoint)
    {
        bool emoji = IsEmoji(codepoint);
        if (!s_fcInit) { Fc.FcInit(); s_fcInit = true; }
        if (emoji && (ColorGlyphPainter.Supported || ColorBitmapsSupported)
            && FontConfigMatch(codepoint, emoji, color: true, out string? path, out int faceIndex)
            && HasDrawableColor(path!, faceIndex))
        {
            AddCore(path!, faceIndex, fallback: true, emoji);
            return;
        }
        if (FontConfigMatch(codepoint, emoji, color: false, out path, out faceIndex))
            AddCore(path!, faceIndex, fallback: true, emoji);
    }

    // On the heap: a path is the app's or fontconfig's, of any length, and a stackalloc of it could end the thread.
    private static byte[] NullTerminated(string path)
    {
        byte[] name = new byte[System.Text.Encoding.UTF8.GetByteCount(path) + 1];
        System.Text.Encoding.UTF8.GetBytes(path, name);
        return name;
    }

    private static nint FromFile(byte[] name)
    {
        fixed (byte* pointer = name)
            return HB.hb_blob_create_from_file(pointer);
    }

    private static bool HasDrawableColor(string path, int faceIndex)
    {
        byte[] name = NullTerminated(path);
        nint blob = FromFile(name);
        nint face = HB.hb_face_create(blob, (uint)faceIndex);
        bool color = (ColorGlyphPainter.Supported && ColorGlyphPainter.FaceHasColor(face))
            || (ColorBitmapsSupported && HBColor.hb_ot_color_has_png(face) != 0);
        HB.hb_face_destroy(face);
        HB.hb_blob_destroy(blob);
        return color;
    }

    private static bool FontConfigMatch(uint codepoint, bool emoji, bool color, out string? path, out int faceIndex)
    {
        path = null;
        faceIndex = 0;
        nint pattern = Fc.FcPatternCreate();
        nint charset = Fc.FcCharSetCreate();
        try
        {
            fixed (byte* family = "family\0"u8, sans = "sans-serif\0"u8, emojiFamily = "emoji\0"u8, colorKey = "color\0"u8,
                cs = "charset\0"u8, file = "file\0"u8, index = "index\0"u8)
            {
                Fc.FcPatternAddString(pattern, family, emoji ? emojiFamily : sans);
                Fc.FcPatternAddBool(pattern, colorKey, color ? 1 : 0);
                Fc.FcCharSetAddChar(charset, codepoint);
                Fc.FcPatternAddCharSet(pattern, cs, charset);
                Fc.FcConfigSubstitute(0, pattern, Fc.MatchPattern);
                Fc.FcDefaultSubstitute(pattern);
                int result;
                nint match = Fc.FcFontMatch(0, pattern, &result);
                if (match == 0) return false;
                try
                {
                    nint has;
                    byte* p;
                    int i = 0;
                    if (Fc.FcPatternGetCharSet(match, cs, 0, &has) != Fc.ResultMatch || Fc.FcCharSetHasChar(has, codepoint) == 0) return false;
                    if (Fc.FcPatternGetString(match, file, 0, &p) != Fc.ResultMatch) return false;
                    Fc.FcPatternGetInteger(match, index, 0, &i);
                    path = new string((sbyte*)p);
                    faceIndex = i & 0xFFFF;
                    return true;
                }
                finally { Fc.FcPatternDestroy(match); }
            }
        }
        finally
        {
            Fc.FcCharSetDestroy(charset);
            Fc.FcPatternDestroy(pattern);
        }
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

    private static readonly string[] ItalicCandidates =
    [
        "/usr/share/fonts/google-noto/NotoSans-Italic.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-Italic.ttf",
        "/usr/share/fonts/noto/NotoSans-Italic.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-Oblique.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf",
        @"C:\Windows\Fonts\segoeuii.ttf",
        "/System/Library/Fonts/Supplemental/Arial Italic.ttf",
        "/Library/Fonts/Arial Italic.ttf",
    ];

    private static readonly string[] BoldItalicCandidates =
    [
        "/usr/share/fonts/google-noto/NotoSans-SemiBoldItalic.ttf",
        "/usr/share/fonts/google-noto/NotoSans-BoldItalic.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-BoldItalic.ttf",
        "/usr/share/fonts/noto/NotoSans-BoldItalic.ttf",
        "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-BoldOblique.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-BoldOblique.ttf",
        @"C:\Windows\Fonts\seguisbi.ttf",
        "/System/Library/Fonts/Supplemental/Arial Bold Italic.ttf",
        "/Library/Fonts/Arial Bold Italic.ttf",
    ];

    // COLR emoji fonts, used where fontconfig is not available and cairo is (unverified paths).
    private static readonly string[] ColorEmojiCandidates =
    [
        @"C:\Windows\Fonts\seguiemj.ttf",
    ];

    // Colour bitmap (sbix) emoji, used where fontconfig is not available (unverified path).
    private static readonly string[] ColorBitmapEmojiCandidates =
    [
        "/System/Library/Fonts/Apple Color Emoji.ttc",
    ];

    // Used where fontconfig is not available (Windows, macOS): unverified paths, registered on first need.
    private static readonly string[] FallbackCandidates =
    [
        @"C:\Windows\Fonts\seguisym.ttf",
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\msyh.ttc",
        @"C:\Windows\Fonts\YuGothM.ttc",
        @"C:\Windows\Fonts\malgun.ttf",
        @"C:\Windows\Fonts\Nirmala.ttc",
        @"C:\Windows\Fonts\tahoma.ttf",
        "/System/Library/Fonts/Apple Symbols.ttf",
        "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
        "/System/Library/Fonts/PingFang.ttc",
        "/System/Library/Fonts/Hiragino Sans GB.ttc",
        "/System/Library/Fonts/Supplemental/GeezaPro.ttc",
        "/System/Library/Fonts/Supplemental/Devanagari Sangam MN.ttc",
    ];

    /// <summary>Creates a shaper for one thread (the application thread).</summary>
    public HarfBuzzShaper CreateShaper() => new(this);

    /// <summary>
    /// False when SheenBidi can't be loaded, as on the system's libraries without it: text is then laid out left to
    /// right whatever its script.
    /// </summary>
    public static bool SupportsBidi => NativeResolver.Has("sheenbidi");

    /// <summary>Creates a rasterizer for one thread (the render thread).</summary>
    public FreeTypeRasterizer CreateRasterizer() => new(this);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            for (int i = 0; i < _count; i++) HB.hb_blob_destroy(_fonts[i].Blob);
            _count = 0;
        }
    }
}

/// <summary>
/// HarfBuzz shaping with HarfBuzz's built-in OpenType font functions, plus the steps around it: the
/// bidi algorithm (SheenBidi), splitting a paragraph into runs of one direction, script and font (falling
/// back to other fonts for characters the requested one lacks), and line-break opportunities
/// (libunibreak). One instance per thread; allocates nothing once its buffers have grown.
/// </summary>
public sealed unsafe class HarfBuzzShaper : ITextShaper, IDisposable
{
    private readonly FontLibrary _library;
    private nint[] _blobs = [], _faces = [], _fonts = [];
    private readonly nint _buffer;
    private readonly nint _unicode;
    private readonly bool _hasBidi, _hasBreaks;
    private nint _wordIterator;        // ICU, opened on the first Thai, Lao, Khmer or Myanmar run
    private bool _wordIteratorFailed;

    // Per-paragraph scratch, indexed by codepoint.
    private uint[] _cps = new uint[64];
    private int[] _cpAt = new int[64];
    private sbyte[] _levels = new sbyte[64];
    private bool _rtl;
    private int _cpCount;

    // Fallback font per codepoint the requested font lacks (-1: none found). Bounded by the characters used.
    private readonly Dictionary<uint, int> _fallback = new();

    private static readonly object s_breakInit = new();
    private static bool s_breaksReady;

    internal HarfBuzzShaper(FontLibrary library)
    {
        HB.EnsureResolver();
        _library = library;
        _buffer = HB.hb_buffer_create();
        _unicode = HB.hb_unicode_funcs_get_default();
        _hasBidi = NativeResolver.Has("sheenbidi");
        _hasBreaks = NativeResolver.Has("unibreak");
        if (_hasBreaks)
            lock (s_breakInit)
                if (!s_breaksReady) { UniBreak.InitLineBreak(); s_breaksReady = true; }
    }

    /// <summary>False when SheenBidi could not be loaded: all text is then laid out left to right.</summary>
    public bool SupportsBidi => _hasBidi;
    /// <summary>False when libunibreak could not be loaded: lines then break at spaces only.</summary>
    public bool SupportsLineBreaking => _hasBreaks;
    /// <summary>False when ICU could not be loaded: Thai then breaks only at spaces.</summary>
    public bool SupportsThaiBreaking => Icu.Available;
    /// <summary>False when ICU could not be loaded: Thai, Lao, Khmer and Myanmar then break only at spaces.</summary>
    public static bool SupportsDictionaryBreaking => Icu.Available;

    public bool LastParagraphRtl => _rtl;

    private nint HbFont(int i)
    {
        if (i >= _fonts.Length)
        {
            int n = Math.Max(_library.Count, i + 1);
            Array.Resize(ref _blobs, n);
            Array.Resize(ref _faces, n);
            Array.Resize(ref _fonts, n);
        }
        if (_fonts[i] == 0)
        {
            FontLibrary.FontData data = _library[i];
            _blobs[i] = HB.hb_blob_reference(data.Blob); // kept mapped until this shaper is disposed
            _faces[i] = HB.hb_face_create(_blobs[i], (uint)data.FaceIndex);
            _fonts[i] = HB.hb_font_create(_faces[i]);
        }
        return _fonts[i];
    }

    private int Index(FontId id) => (uint)id.Value < (uint)_library.Count ? id.Value : 0;

    private nint Font(int i, float size)
    {
        nint font = HbFont(i);
        int scale = (int)MathF.Round(size * 64);
        HB.hb_font_set_scale(font, scale, scale);
        return font;
    }

    // Per-codepoint caches for U+0000–U+2FFF (alphabets, Indic, Thai, general punctuation, arrows,
    // dingbats). Most UI text lives here; each replaces a native call per character with an array read.
    // Coverage per font: 0 unknown, 1 yes, 2 no. Script: 0 unknown. Category: -1 unknown.
    private const int CoverageCacheSize = 0x3000;
    private readonly uint[] _scriptCache = new uint[CoverageCacheSize];
    private readonly sbyte[] _categoryCache = CreateCategoryCache();

    private static sbyte[] CreateCategoryCache()
    {
        var cache = new sbyte[CoverageCacheSize];
        cache.AsSpan().Fill(-1);
        return cache;
    }

    private uint Script(uint cp)
    {
        if (cp >= CoverageCacheSize) return HB.hb_unicode_script(_unicode, cp);
        uint s = _scriptCache[cp];
        if (s == 0) _scriptCache[cp] = s = HB.hb_unicode_script(_unicode, cp);
        return s;
    }

    private int Category(uint cp)
    {
        if (cp >= CoverageCacheSize) return HB.hb_unicode_general_category(_unicode, cp);
        int c = _categoryCache[cp];
        if (c < 0) _categoryCache[cp] = (sbyte)(c = HB.hb_unicode_general_category(_unicode, cp));
        return c;
    }
    private byte[][] _coverage = [];

    private bool Covers(int font, uint cp)
    {
        if (cp < CoverageCacheSize)
        {
            if (font >= _coverage.Length) Array.Resize(ref _coverage, Math.Max(font + 1, _coverage.Length * 2));
            byte[] cache = _coverage[font] ??= new byte[CoverageCacheSize];
            if (cache[cp] != 0) return cache[cp] == 1;
            bool has = CoversNative(font, cp);
            cache[cp] = has ? (byte)1 : (byte)2;
            return has;
        }
        return CoversNative(font, cp);
    }

    private bool CoversNative(int font, uint cp)
    {
        uint glyph;
        return HB.hb_font_get_nominal_glyph(HbFont(font), cp, &glyph) != 0;
    }

    /// <summary>Whether a registered font has a glyph for <paramref name="codepoint"/> (directly or by fallback).</summary>
    public bool CanRender(uint codepoint, FontId font) => Covers(Index(font), codepoint) || FallbackFor(codepoint) >= 0;

    // The fallback font for a codepoint the requested font lacks, or -1.
    private int FallbackFor(uint cp)
    {
        if (_fallback.TryGetValue(cp, out int font)) return font;
        // Emoji prefer an emoji font (one that joins sequences) over any other fallback that covers them.
        if (FontLibrary.IsEmoji(cp))
        {
            font = ScanFallbacks(cp, emojiFonts: true);
            if (font < 0 && _library.TryDiscover(cp)) font = ScanFallbacks(cp, emojiFonts: true);
            if (font >= 0)
            {
                _fallback[cp] = font;
                return font;
            }
        }
        // Everything else prefers a text font: emoji fonts also cover symbols such as ✔ and ❤, but draw
        // them emoji-sized (and in colour). They are the last resort.
        font = ScanFallbacks(cp, emojiFonts: false);
        if (font < 0 && _library.TryDiscover(cp)) font = ScanFallbacks(cp, emojiFonts: false);
        if (font < 0) font = ScanFallbacks(cp, emojiFonts: true);
        _fallback[cp] = font;
        return font;
    }

    // A character asked for in emoji presentation (followed by U+FE0F, or a keycap's U+20E3): an emoji
    // font that has it, or -1. Rare, so not cached.
    private int EmojiPresentationFont(uint cp)
    {
        int font = ScanFallbacks(cp, emojiFonts: true);
        // No emoji font registered yet: discovering any emoji brings one in.
        if (font < 0 && !_emojiDiscovered)
        {
            _emojiDiscovered = true;
            FallbackFor(0x1F600);
            font = ScanFallbacks(cp, emojiFonts: true);
        }
        return font;
    }

    private bool _emojiDiscovered;

    // emojiFonts: true = only emoji fonts, false = only other fonts, null = any.
    private int ScanFallbacks(uint cp, bool? emojiFonts)
    {
        for (int i = 0; i < _library.Count; i++)
            if (_library[i].Fallback && (emojiFonts is not bool e || _library[i].Emoji == e) && Covers(i, cp)) return i;
        return -1;
    }

    public FontMetrics GetMetrics(FontId font, float size)
    {
        hb_font_extents_t e;
        HB.hb_font_get_h_extents(Font(Index(font), size), &e);
        return new FontMetrics(e.Ascender / 64f, -e.Descender / 64f, e.LineGap / 64f);
    }

    private static bool IsJoiner(uint cp) => cp is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0x1F3FB and <= 0x1F3FF);

    private readonly TextRun[] _oneRun = new TextRun[1];

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        _oneRun[0] = new TextRun(text.Length, font, size);
        return Shape(text, _oneRun, ref glyphs);
    }

    public DecorationMetrics GetDecorationMetrics(FontId font, float size)
    {
        nint f = Font(Index(font), size);
        DecorationMetrics d = DecorationMetrics.Approximate(size);
        int uo, us, so, ss;
        // hb_ot_metrics_get_position (HarfBuzz 2.6): font units scaled to 1/64 px, y up.
        bool u = HB.hb_ot_metrics_get_position(f, HB.MetricsUnderlineOffset, &uo) != 0 & HB.hb_ot_metrics_get_position(f, HB.MetricsUnderlineSize, &us) != 0;
        bool st = HB.hb_ot_metrics_get_position(f, HB.MetricsStrikeoutOffset, &so) != 0 & HB.hb_ot_metrics_get_position(f, HB.MetricsStrikeoutSize, &ss) != 0;
        return new DecorationMetrics(
            u && us > 0 ? -uo / 64f : d.UnderlineOffset, u && us > 0 ? us / 64f : d.UnderlineThickness,
            st && ss > 0 ? -so / 64f : d.StrikeOffset, st && ss > 0 ? ss / 64f : d.StrikeThickness);
    }

    public int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs)
    {
        _rtl = false;
        if (text.IsEmpty || runs.IsEmpty) return 0;

        // Codepoints, and where each starts in the UTF-16 text.
        if (_cps.Length < text.Length)
        {
            int n = Math.Max(text.Length, _cps.Length * 2);
            _cps = new uint[n];
            _cpAt = new int[n];
            _levels = new sbyte[n];
        }
        int count = 0;
        bool maybeRtl = false;
        for (int i = 0; i < text.Length; i++)
        {
            uint cp = text[i];
            int at = i;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = (uint)char.ConvertToUtf32(text[i], text[++i]);
            maybeRtl |= cp >= 0x0590;
            _cps[count] = cp;
            _cpAt[count++] = at;
        }
        _cpCount = count;

        // Bidi levels (skipped for text that can't contain right-to-left characters).
        // The text is one paragraph: its direction comes from the first strong character (left to right if
        // none). SheenBidi ends a paragraph at a paragraph separator (bidi class B: line feed, U+2029); the
        // paragraphs after one keep the first one's direction.
        _rtl = false;
        if (maybeRtl && _hasBidi) BidiLevels(count);
        else _levels.AsSpan(0, count).Clear();

        // Runs of one level, script, font and style run, shaped one at a time and appended in logical order.
        int total = 0;
        float pen = 0;
        int k = 0, style = 0;
        while (k < count)
        {
            while (style < runs.Length - 1 && _cpAt[k] >= runs[style].End) style++;
            int primary = Index(runs[style].Font);
            float size = runs[style].Size;
            int styleEnd = style < runs.Length - 1 ? runs[style].End : int.MaxValue;
            int runStart = k;
            sbyte level = _levels[k];
            int runFont = -1;
            uint runScript = HB.ScriptCommon;
            for (; k < count; k++)
            {
                uint cp = _cps[k];
                if (_levels[k] != level || _cpAt[k] >= styleEnd) break;
                uint script = Script(cp);
                bool neutral = script == HB.ScriptCommon || script == HB.ScriptInherited || script == HB.ScriptUnknown;
                int cat = Category(cp);
                bool attaches = cat is HB.CategoryNonSpacingMark or HB.CategoryEnclosingMark or HB.CategorySpacingMark || IsJoiner(cp);
                int f;
                if (runFont >= 0 && (attaches || cat == HB.CategoryFormat)) f = runFont;            // marks stay with their base
                else if (k + 1 < count && _cps[k + 1] is 0xFE0F or 0x20E3 && EmojiPresentationFont(cp) is int ef and >= 0) f = ef;
                // Spaces and punctuation inside a fallback run stay in it, except in an emoji font, whose
                // spaces and symbols are emoji-sized.
                // Emoji are neutral too, but a text font that happens to cover them (Segoe UI Symbol does) draws them as outlines.
                else if (runFont >= 0 && runFont != primary && neutral && !_library[runFont].Emoji && !FontLibrary.IsEmoji(cp) && Covers(runFont, cp)) f = runFont;
                else if (cp < 0x20 || Covers(primary, cp)) f = primary;
                else f = FallbackFor(cp) is int fb and >= 0 ? fb : primary;
                if (runFont < 0) runFont = f;
                else if (f != runFont) break;
                if (!neutral)
                {
                    if (runScript == HB.ScriptCommon) runScript = script;
                    else if (script != runScript) break;
                }
            }
            total = ShapeRun(text, runStart, k, level, runFont, runScript, primary, size, ref glyphs, total, ref pen);
        }
        return total;
    }

    private int ShapeRun(ReadOnlySpan<char> text, int cpStart, int cpEnd, sbyte level, int font, uint script, int primary,
        float size, ref ShapedGlyph[] glyphs, int total, ref float pen)
    {
        int start = _cpAt[cpStart];
        int end = cpEnd < _cpCount ? _cpAt[cpEnd] : text.Length;
        bool rtl = (level & 1) != 0;
        HB.hb_buffer_clear_contents(_buffer);
        fixed (char* p = text) HB.hb_buffer_add_utf16(_buffer, p, text.Length, (uint)start, end - start);
        HB.hb_buffer_set_direction(_buffer, rtl ? HB.DirectionRtl : HB.DirectionLtr);
        if (script != HB.ScriptCommon) HB.hb_buffer_set_script(_buffer, script);
        HB.hb_buffer_guess_segment_properties(_buffer);
        if (_library[font].NoLigatures)
        {
            // Standard, contextual and discretionary ligatures and contextual alternates off over the whole run.
            hb_feature_t* off = stackalloc hb_feature_t[4];
            off[0] = new hb_feature_t(HB.Tag('l', 'i', 'g', 'a'));
            off[1] = new hb_feature_t(HB.Tag('c', 'l', 'i', 'g'));
            off[2] = new hb_feature_t(HB.Tag('c', 'a', 'l', 't'));
            off[3] = new hb_feature_t(HB.Tag('d', 'l', 'i', 'g'));
            HB.hb_shape(Font(font, size), _buffer, (nint)off, 4);
        }
        else
        {
            HB.hb_shape(Font(font, size), _buffer, 0, 0);
        }

        uint n;
        hb_glyph_info_t* infos = HB.hb_buffer_get_glyph_infos(_buffer, &n);
        hb_glyph_position_t* positions = HB.hb_buffer_get_glyph_positions(_buffer, &n);
        if (glyphs.Length < total + n) Array.Resize(ref glyphs, Math.Max(total + (int)n, glyphs.Length * 2));
        var runFont = new FontId(font);
        var styleFont = new FontId(primary);
        for (int j = 0; j < n; j++)
        {
            int i = rtl ? (int)n - 1 - j : j; // HarfBuzz returns right-to-left runs in visual order
            ref ShapedGlyph g = ref glyphs[total++];
            g.Glyph = GlyphIds.Pack(infos[i].Codepoint, runFont, styleFont);
            g.Cluster = (int)infos[i].Cluster;
            g.Advance = positions[i].XAdvance / 64f;
            g.OffsetX = positions[i].XOffset / 64f;
            g.X = pen + g.OffsetX;
            g.Y = -positions[i].YOffset / 64f;
            g.Level = (byte)level;
            pen += g.Advance;
        }
        return total;
    }

    private void BidiLevels(int count)
    {
        fixed (uint* cps = _cps)
        fixed (sbyte* levels = _levels)
        {
            var sequence = new SheenBidi.CodepointSequence { Encoding = SheenBidi.EncodingUtf32, Buffer = cps, Length = (nuint)count };
            nint algorithm = SheenBidi.AlgorithmCreate(&sequence);
            if (algorithm == 0) { new Span<sbyte>(levels, count).Clear(); return; }
            byte baseLevel = SheenBidi.LevelDefaultLtr;
            int at = 0;
            while (at < count)
            {
                nint paragraph = SheenBidi.CreateParagraph(algorithm, (nuint)at, (nuint)(count - at), baseLevel);
                if (paragraph == 0) { new Span<sbyte>(levels + at, count - at).Clear(); break; }
                int length = (int)SheenBidi.ParagraphLength(paragraph);
                if (at == 0)
                {
                    baseLevel = SheenBidi.ParagraphBaseLevel(paragraph);
                    _rtl = (baseLevel & 1) != 0;
                }
                new ReadOnlySpan<sbyte>(SheenBidi.ParagraphLevels(paragraph), length).CopyTo(new Span<sbyte>(levels + at, length));
                SheenBidi.ParagraphRelease(paragraph);
                if (length <= 0) break;
                at += length;
            }
            SheenBidi.AlgorithmRelease(algorithm);
        }
    }

    public void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        // libunibreak writes text.Length bytes through the pointer, whatever the span's length.
        if (breaks.Length < text.Length)
            throw new ArgumentException("Needs a byte for each character of the text.", nameof(breaks));
        if (!_hasBreaks || text.IsEmpty)
            for (int i = 0; i < text.Length; i++) breaks[i] = text[i] == ' ' ? LineBreak.Allow : LineBreak.No;
        else
            fixed (char* p = text)
            fixed (byte* b = breaks)
                UniBreak.SetLineBreaksUtf16(p, (nuint)text.Length, null, b);
        DictionaryBreaks(text, breaks);
    }

    // Letters and marks of the other scripts written without spaces (UAX #14 class SA), by script; digits
    // and punctuation end a run so ICU's boundaries next to them (which libunibreak already handles) are
    // not taken as break opportunities. 0: not one of them.
    private int DictionaryScript(char c) => c switch
    {
        >= '\u0E01' and <= '\u0E4E' => 1,                                       // Thai
        >= '\u0E81' and <= '\u0ECE' => 2,                                       // Lao (letters, vowels, tones)
        >= '\u0EDC' and <= '\u0EDF' => 2,
        >= '\u1780' and <= '\u17D3' => 3,                                       // Khmer
        '\u17D7' or '\u17DC' or '\u17DD' => 3,
        >= '\u1000' and <= '\u103F' => 4,                                       // Myanmar
        >= '\u1050' and <= '\u108F' => 4,
        >= '\u109A' and <= '\u109D' => 4,
        >= '\uA9E0' and <= '\uA9EF' => 4,
        >= '\uA9FA' and <= '\uA9FE' => 4,
        >= '\uAA60' and <= '\uAA76' => 4,
        >= '\uAA7A' and <= '\uAA7F' => 4,
        _ => 0,
    };

    // UAX #14 gives these scripts no breaks between letters; words come from ICU's dictionaries. Each run
    // of one script (all BMP, so UTF-16 index = codepoint index) is given to the iterator on its own.
    private void DictionaryBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        if (_wordIteratorFailed) return;
        for (int i = 0; i < text.Length;)
        {
            int script = DictionaryScript(text[i]);
            if (script == 0) { i++; continue; }
            int start = i;
            while (i < text.Length && DictionaryScript(text[i]) == script) i++;
            int length = i - start;
            if (length < 2) continue;
            if (_wordIterator == 0)
            {
                _wordIterator = Icu.OpenWordIterator();
                if (_wordIterator == 0) { _wordIteratorFailed = true; return; }
            }
            fixed (char* p = text)
            {
                if (!Icu.SetText(_wordIterator, p + start, length)) continue;
                Icu.First(_wordIterator);
                for (int at = Icu.Next(_wordIterator); at != Icu.UbrkDone && at < length; at = Icu.Next(_wordIterator))
                    if (at > 0) breaks[start + at - 1] = LineBreak.Allow;
                Icu.SetText(_wordIterator, null, 0); // don't keep a pointer into unpinned memory
            }
        }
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
        Icu.Close(_wordIterator);
        _wordIterator = 0;
    }
}

/// <summary>FreeType rasterization (light hinting, 8-bit coverage, subpixel pen offsets). One instance per thread.</summary>
public sealed unsafe class FreeTypeRasterizer : IGlyphRasterizer, IDisposable
{
    private readonly FontLibrary _library;
    private readonly nint _ft;
    private nint[] _faces = [], _blobs = [];
    private float[] _sizes = [];
    private readonly ColorGlyphPainter? _color;
    private byte[] _scaled = new byte[64 * 64 * 4];   // a colour bitmap scaled from its strike
    private float[] _rowSums = new float[64 * 4];      // horizontal pass of the box filter, one source row
    private int _growths;

    public int Growths => _growths + (_color?.Growths ?? 0);

    internal FreeTypeRasterizer(FontLibrary library)
    {
        FT.EnsureResolver();
        _library = library;
        _color = ColorGlyphPainter.TryCreate(library);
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
            Array.Resize(ref _blobs, _library.Count);
            Array.Resize(ref _sizes, _library.Count);
            _growths++;
        }
        if (_faces[i] == 0)
        {
            FontLibrary.FontData data = _library[i];
            FT_FaceRec* f;
            var length = new CLong(data.Length);
            if (FT.FT_New_Memory_Face(_ft, (byte*)data.Data, length, new CLong(data.FaceIndex), &f) != 0)
                return null;
            _faces[i] = (nint)f;
            _blobs[i] = HB.hb_blob_reference(data.Blob); // FreeType reads the mapping: kept until this is disposed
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
        // Colour (COLR) glyphs are painted; everything else is a FreeType outline.
        if (_color != null && _color.TryPaint(font, glyph, pixelSize, subpixelX, out image)) return true;
        FT_FaceRec* face = Face(font, pixelSize);
        if (face == null) return false;
        long flags = face->FaceFlags.Value;
        if ((flags & FT.FaceFlagColor) != 0 && (flags & FT.FaceFlagFixedSizes) != 0 && face->NumFixedSizes > 0
            && FontLibrary.ColorBitmapsSupported && TryColorBitmap(face, font, glyph, pixelSize, out image))
            return true;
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

    // Colour bitmap glyphs (CBDT, sbix) come in fixed strikes (Noto Color Emoji: 109 ppem; Apple Color
    // Emoji: 20 to 160). The smallest strike at least as large as the size is loaded as premultiplied BGRA
    // and box-filtered down to it (bilinear-like stretch if every strike is smaller). Bitmaps are placed on
    // whole pixels, so the subpixel offset is ignored.
    private bool TryColorBitmap(FT_FaceRec* face, FontId font, uint glyph, float pixelSize, out GlyphImage image)
    {
        image = default;
        var sizes = (FT_Bitmap_Size*)face->AvailableSizes;
        int best = -1;
        float bestPpem = 0;
        for (int i = 0; i < face->NumFixedSizes; i++)
        {
            float ppem = sizes[i].YPpem.Value / 64f;
            if (ppem <= 0) continue;
            bool better = best < 0
                || (bestPpem < pixelSize ? ppem > bestPpem : ppem >= pixelSize && ppem < bestPpem);
            if (better) { best = i; bestPpem = ppem; }
        }
        if (best < 0 || FT.FT_Select_Size(face, best) != 0) return false;
        // The next outline glyph must set its size again.
        _sizes[(uint)font.Value < (uint)_library.Count ? font.Value : 0] = -1;
        var zero = new FT_Vector();
        FT.FT_Set_Transform(face, 0, &zero);
        if (FT.FT_Load_Glyph(face, glyph, FT.LoadRender | FT.LoadColor) != 0) return false;
        FT_GlyphSlotRec* slot = face->Glyph;
        ref FT_Bitmap bmp = ref slot->Bitmap;
        if (bmp.PixelMode != FT.PixelModeBgra || bmp.Buffer == null || bmp.Width == 0 || bmp.Rows == 0) return false;

        float scale = pixelSize / bestPpem;
        int sw = (int)bmp.Width, sh = (int)bmp.Rows, spitch = bmp.Pitch;
        int dw = Math.Max(1, (int)MathF.Round(sw * scale)), dh = Math.Max(1, (int)MathF.Round(sh * scale));
        if (_scaled.Length < dw * dh * 4) { _scaled = new byte[Math.Max(dw * dh * 4, _scaled.Length * 2)]; _growths++; }
        if (_rowSums.Length < dw * 4) { _rowSums = new float[Math.Max(dw * 4, _rowSums.Length * 2)]; _growths++; }
        Resample(bmp.Buffer, sw, sh, spitch, _scaled, dw, dh);
        int left = (int)MathF.Round(slot->BitmapLeft * scale);
        int top = (int)MathF.Round(slot->BitmapTop * scale);
        image = new GlyphImage(_scaled.AsSpan(0, dw * dh * 4), dw, dh, dw * 4, left, top, color: true);
        return true;
    }

    // Area-averaging resample of premultiplied BGRA (exact box filter when shrinking; when enlarging each
    // destination pixel takes its one covering source pixel's share, i.e. nearest with blended edges).
    private void Resample(byte* src, int sw, int sh, int spitch, byte[] dst, int dw, int dh)
    {
        float fx = (float)sw / dw, fy = (float)sh / dh;
        Span<float> acc = stackalloc float[4];
        float[] rows = _rowSums;
        for (int y = 0; y < dh; y++)
        {
            float y0 = y * fy, y1 = y0 + fy;
            Array.Clear(rows, 0, dw * 4);
            for (int sy = (int)y0; sy < sh && sy < y1; sy++)
            {
                float wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                if (wy <= 0) continue;
                byte* row = spitch >= 0 ? src + sy * spitch : src + (sh - 1 - sy) * -spitch;
                for (int x = 0; x < dw; x++)
                {
                    float x0 = x * fx, x1 = x0 + fx;
                    acc.Clear();
                    for (int sx = (int)x0; sx < sw && sx < x1; sx++)
                    {
                        float wx = Math.Min(x1, sx + 1) - Math.Max(x0, sx);
                        if (wx <= 0) continue;
                        byte* p = row + sx * 4;
                        acc[0] += p[0] * wx; acc[1] += p[1] * wx; acc[2] += p[2] * wx; acc[3] += p[3] * wx;
                    }
                    int o = x * 4;
                    rows[o] += acc[0] * wy; rows[o + 1] += acc[1] * wy; rows[o + 2] += acc[2] * wy; rows[o + 3] += acc[3] * wy;
                }
            }
            float norm = 1f / (fx * fy);
            int d = y * dw * 4;
            for (int i = 0; i < dw * 4; i++) dst[d + i] = (byte)Math.Min(255f, rows[i] * norm + 0.5f);
        }
    }

    public void Dispose()
    {
        foreach (nint f in _faces) if (f != 0) FT.FT_Done_Face((FT_FaceRec*)f);
        foreach (nint blob in _blobs) if (blob != 0) HB.hb_blob_destroy(blob);
        _faces = _blobs = [];
        _color?.Dispose();
        FT.FT_Done_FreeType(_ft);
    }
}

/// <summary>The files of an app's own UI faces (<see cref="FontLibrary.CreateDefault(UiFontFiles?)"/>): ids 0 to 3.
/// The bold may be any heavier weight (a semibold, say): it is what <c>Bold()</c> draws.</summary>
public sealed record UiFontFiles
{
    public string? Regular { get; init; }
    public string? Bold { get; init; }
    public string? Italic { get; init; }
    public string? BoldItalic { get; init; }
}
