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
    internal readonly record struct FontData(
        nint Blob, nint Data, int Length, int FaceIndex, string Path, bool Fallback, bool Emoji = false,
        bool NoLigatures = false, bool Oblique = false, float Weight = 0);

    // 'wght', a variable font's weight axis.
    private const uint WeightAxis = ('w' << 24) | ('g' << 16) | ('h' << 8) | 't';

    // Sets a HarfBuzz font of a variable face to its weight, so the advances it shapes are the weight's.
    internal static void Vary(nint font, float weight)
    {
        if (weight > 0)
        {
            var variation = new HarfBuzzVariation { Tag = WeightAxis, Value = weight };
            HB.hb_font_set_variations(font, &variation, 1);
        }
    }

    // Sets a FreeType face of a variable font to its weight, the other axes at their defaults; the weight is held
    // within the axis's range. A face with no weight axis is left as it is.
    internal static void Vary(nint freeType, FT_FaceRec* face, float weight)
    {
        FT_MM_Var* master;
        if (weight <= 0 || FT.FT_Get_MM_Var(face, &master) != 0)
        {
            return;
        }

        int count = (int)Math.Min(master->NumAxis, 16);
        Span<CLong> coordinates = stackalloc CLong[count];
        bool found = false;
        for (int axis = 0; axis < count; axis++)
        {
            FT_Var_Axis info = master->Axis[axis];
            nint value = info.Default.Value;
            if ((uint)info.Tag.Value == WeightAxis)
            {
                var fixedWeight = (nint)MathF.Round(weight * 65536);
                value = Math.Clamp(fixedWeight, info.Minimum.Value, info.Maximum.Value);
                found = true;
            }

            coordinates[axis] = new CLong(value);
        }

        if (found)
        {
            fixed (CLong* values = coordinates)
            {
                FT.FT_Set_Var_Design_Coordinates(face, (uint)count, values);
            }
        }

        FT.FT_Done_MM_Var(freeType, master);
    }

    private FontData[] _fonts = new FontData[8];
    private int _count;
    private readonly Lock _gate = new();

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
            for (int i = 0; i < Count; i++)
            {
                paths.Add(this[i].Path);
            }

            return paths;
        }
    }

    /// <summary>
    /// Registers a font an app names directly (regular, bold, ...). <paramref name="ligatures"/> false shapes it with
    /// the font's ligatures and contextual alternates off, as a code editor shows <c>&lt;=</c> and <c>=&gt;</c> as
    /// typed in a programming font that joins them (JetBrains Mono, Fira Code); the same file added both ways is two
    /// fonts. <paramref name="oblique"/> slants it as an italic would lean, for a family with no italic of its own
    /// (Noto Sans Mono): the same file added both ways is two fonts. <paramref name="weight"/> draws a variable font at
    /// that weight (Inter at 440), held within the font's range; 0 is its default, and a font without a weight axis
    /// ignores it.
    /// </summary>
    public FontId Add(string path, int faceIndex = 0, bool ligatures = true, bool oblique = false, float weight = 0) =>
        AddCore(path, faceIndex, fallback: false, noLigatures: !ligatures, oblique: oblique, weight: weight)
            is int id and >= 0
            ? new FontId(id)
            : throw new FileNotFoundException("Font not found or empty.", path);

    /// <summary>
    /// Registers a font used only for characters the requested font lacks. Returns false if it can't be read.
    /// <paramref name="emoji"/> marks an emoji font: emoji (and characters followed by U+FE0F) prefer it.
    /// </summary>
    public bool AddFallback(string path, int faceIndex = 0, bool emoji = false)
        => AddCore(path, faceIndex, fallback: true, emoji) >= 0;

    /// <summary>
    /// Whether colour bitmap glyphs (CBDT/CBLC as in Noto Color Emoji on many distributions, sbix as in Apple
    /// Color Emoji) are drawn in colour. They need only FreeType (built with libpng); <c>GPUCS_COLOR_EMOJI=0</c>
    /// turns them off along with COLR painting.
    /// </summary>
    public static bool ColorBitmapsSupported { get; } = Environment.GetEnvironmentVariable("GPUCS_COLOR_EMOJI") != "0";

    private int AddCore(
        string path,
        int faceIndex,
        bool fallback,
        bool emoji = false,
        bool noLigatures = false,
        bool oblique = false,
        bool reuse = true,
        float weight = 0)
    {
        lock (_gate)
        {
            for (int i = 0; reuse && i < _count; i++)
            {
                bool same = _fonts[i].Path == path
                    && _fonts[i].FaceIndex == faceIndex
                    && _fonts[i].NoLigatures == noLigatures
                    && _fonts[i].Oblique == oblique
                    && _fonts[i].Weight == weight;
                if (same)
                {
                    // Only the shaper (the thread calling this) reads Emoji; the other fields are unchanged.
                    if (emoji && !_fonts[i].Emoji)
                    {
                        _fonts[i] = _fonts[i] with
                        {
                            Emoji = true
                        };
                    }

                    return i;
                }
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

            _fonts[_count] = new FontData(
                blob, (nint)data, (int)length, faceIndex, path, fallback, emoji, noLigatures, oblique, weight);
            Volatile.Write(ref _count, _count + 1);
            return _count - 1;
        }
    }

    /// <summary>
    /// Registers a regular (id 0), bold (id 1), italic (id 2) and bold italic (id 3) UI sans-serif from well-known
    /// system locations (a missing italic is the upright font), and a monospace face (id 4,
    /// <see cref="FontId.Monospace"/>; the regular where there is none). <c>GPUCS_FONT</c>, <c>GPUCS_FONT_BOLD</c>,
    /// <c>GPUCS_FONT_ITALIC</c>, <c>GPUCS_FONT_BOLD_ITALIC</c> and <c>GPUCS_FONT_MONO</c> (with
    /// <c>GPUCS_FONT_MONO_BOLD</c>, <c>_ITALIC</c> and <c>_BOLD_ITALIC</c>) override them. Returns null
    /// if none is found.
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
        if (regular == null)
        {
            return null;
        }

        string bold = Pick("GPUCS_FONT_BOLD", app?.Bold) ?? FirstExisting(BoldCandidates) ?? regular;
        string italic = Pick("GPUCS_FONT_ITALIC", app?.Italic) ?? FirstExisting(ItalicCandidates) ?? regular;
        string boldItalic = Pick("GPUCS_FONT_BOLD_ITALIC", app?.BoldItalic)
            ?? FirstExisting(BoldItalicCandidates)
            ?? bold;
        string monospace = Pick("GPUCS_FONT_MONO", app?.Monospace) ?? FirstExisting(MonospaceCandidates) ?? regular;
        var library = new FontLibrary();
        float weight = app?.Weight ?? 0;
        float boldWeight = app?.BoldWeight ?? 0;
        library.AddFace(regular, oblique: false, weight);
        library.AddFace(bold, oblique: false, boldWeight);
        library.AddFace(italic, oblique: false, weight);
        library.AddFace(boldItalic, oblique: false, boldWeight);
        library.AddMonospace(
            monospace,
            Pick("GPUCS_FONT_MONO_BOLD", app?.MonospaceBold),
            Pick("GPUCS_FONT_MONO_ITALIC", app?.MonospaceItalic),
            Pick("GPUCS_FONT_MONO_BOLD_ITALIC", app?.MonospaceBoldItalic));
        library.DiscoverFallbacks = Environment.GetEnvironmentVariable("GPUCS_FONT_FALLBACK") != "0";
        if (library.DiscoverFallbacks && NativeResolver.Has("fontconfig"))
        {
            // Started now, fontconfig is ready by the time a page first shows a character the UI faces lack.
            library._fontConfig = FontConfig.SystemFonts;
            library._fontConfig.Warm();
        }

        return library;
    }

    /// <summary>
    /// Registers a monospace family as ids 4 to 7 (<see cref="FontId.Monospace"/>, <see cref="FontId.MonospaceBold"/>,
    /// <see cref="FontId.MonospaceItalic"/>, <see cref="FontId.MonospaceBoldItalic"/>) from its regular file, finding
    /// the others beside it by their usual names (Regular to Bold, Italic and BoldItalic; DejaVu's Oblique; Consolas'
    /// consolab, consolai and consolaz). A family with no bold is upright regular for bold, and one with no italic is
    /// its upright faces leaned, as a browser synthesizes them. A face given takes the place of the one found by name.
    /// Call it after the four UI faces, so the ids line up.
    /// </summary>
    public void AddMonospace(string regular, string? bold = null, string? italic = null, string? boldItalic = null)
    {
        bold ??= FirstExisting(MonospaceStyle(regular, "Bold")) ?? regular;
        italic ??= FirstExisting(MonospaceStyle(regular, "Italic"));
        boldItalic ??= FirstExisting(MonospaceStyle(regular, "BoldItalic"));
        // Each face takes its own id, a file used twice too, so ids 4 to 7 are the family's whatever it has.
        AddFace(regular, oblique: false);
        AddFace(bold, oblique: false);
        AddFace(italic ?? regular, oblique: italic == null);
        AddFace(boldItalic ?? bold, oblique: boldItalic == null);
    }

    private void AddFace(string path, bool oblique, float weight = 0)
    {
        if (AddCore(path, faceIndex: 0, fallback: false, oblique: oblique, reuse: false, weight: weight) < 0)
        {
            throw new FileNotFoundException("Font not found or empty.", path);
        }
    }

    // Where a family keeps a style beside its regular file: Noto and Liberation name it after a dash, DejaVu Sans
    // Mono's regular has no suffix and leans as Oblique, and Consolas adds a letter.
    private static string[] MonospaceStyle(string regular, string style)
    {
        string folder = Path.GetDirectoryName(regular) ?? "";
        string name = Path.GetFileNameWithoutExtension(regular);
        string extension = Path.GetExtension(regular);
        string dejaVu = style.Replace("Italic", "Oblique", StringComparison.Ordinal);
        string consolas = style switch
        {
            "Bold" => "b",
            "Italic" => "i",
            _ => "z",
        };
        string stem = name.EndsWith("-Regular", StringComparison.Ordinal) ? name[..^"-Regular".Length] : name;
        return
        [
            Path.Combine(folder, $"{stem}-{style}{extension}"),
            Path.Combine(folder, $"{stem}-{dejaVu}{extension}"),
            Path.Combine(folder, $"{name}{consolas}{extension}"),
        ];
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

    private readonly Dictionary<uint, bool> _discovered = [];
    private bool _candidatesAdded;
    private FontConfig? _fontConfig;
    private int _misses, _configGeneration;

    /// <summary>
    /// One more each time <see cref="RefreshFallbacks"/> found the system's fonts changed: a shaper looks again for
    /// the characters it had no font for.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>Fallbacks are looked for in a fontconfig file of the test's own, with fonts of its own.</summary>
    internal void UseFontConfig(string file)
    {
        _fontConfig = FontConfig.FromFile(file);
        DiscoverFallbacks = true;
    }

    /// <summary>
    /// Looks again for the characters no font was found for, if the system's fonts changed since (a font installed
    /// while the app runs): true when they did, and the shapers and text layouts look again as they next shape.
    /// Does nothing when every character had a font, and little otherwise: fontconfig compares its directories'
    /// times. The host calls it as a window is activated and as it comes to rest.
    /// </summary>
    public bool RefreshFallbacks()
    {
        lock (_gate)
        {
            if (_misses == 0 || _fontConfig == null)
            {
                return false;
            }

            _fontConfig.Refresh();
            if (_fontConfig.Generation == _configGeneration)
            {
                return false;
            }

            // Another library may have found the change first: the configuration is the system's, shared.
            _configGeneration = _fontConfig.Generation;
            foreach ((uint codepoint, bool found) in _discovered)
            {
                if (!found)
                {
                    _discovered.Remove(codepoint);
                }
            }

            _misses = 0;
            Generation++;
        }

        TextLayout.FontsChanged();
        return true;
    }

    /// <summary>
    /// Looks for a system font covering <paramref name="codepoint"/> and registers it as a fallback.
    /// Returns true if a font was added (the caller then re-checks the fallbacks). Each codepoint is
    /// looked up once.
    /// </summary>
    public bool TryDiscover(uint codepoint)
    {
        if (!DiscoverFallbacks)
        {
            return false;
        }

        lock (_gate)
        {
            if (_discovered.ContainsKey(codepoint))
            {
                return false;
            }

            int before = _count;
            if (_fontConfig == null && NativeResolver.Has("fontconfig"))
            {
                _fontConfig = FontConfig.SystemFonts;
                _configGeneration = _fontConfig.Generation;
            }

            if (_fontConfig != null)
            {
                FontConfigLookup(_fontConfig, codepoint);
            }
            else if (!_candidatesAdded)
            {
                _candidatesAdded = true;
                if (ColorGlyphPainter.Supported)
                {
                    foreach (string path in ColorEmojiCandidates)
                    {
                        if (File.Exists(path))
                        {
                            AddCore(path, 0, fallback: true, emoji: true);
                        }
                    }
                }

                if (ColorBitmapsSupported)
                {
                    foreach (string path in ColorBitmapEmojiCandidates)
                    {
                        if (File.Exists(path))
                        {
                            AddCore(path, 0, fallback: true, emoji: true);
                        }
                    }
                }

                foreach (string path in FallbackCandidates)
                {
                    if (File.Exists(path))
                    {
                        AddCore(path, 0, fallback: true);
                    }
                }
            }

            bool added = _count > before;
            _discovered[codepoint] = added;
            if (!added)
            {
                _misses++;
            }

            return added;
        }
    }

    /// <summary>
    /// Emoji in the supplementary planes (faces, gestures, flags' regional indicators...). They are looked
    /// up in an emoji font, which also joins ZWJ sequences, skin tones and flags into single glyphs.
    /// </summary>
    internal static bool IsEmoji(uint codepoint)
        => codepoint is >= 0x1F000 and <= 0x1FAFF || IsBmpEmojiPresentation(codepoint);

    // The characters below U+10000 that Unicode gives emoji presentation by default (Emoji_Presentation=Yes in
    // emoji-data.txt: ⚡ ✅ ❌ ⭐ ✨ and so on): system apps show them in colour, so they take the emoji font. The rest
    // of the BMP's emoji (✔ ❤ ☺ ...) default to text and keep their text fonts.
    private static bool IsBmpEmojiPresentation(uint codepoint) => codepoint switch
    {
        0x231A or 0x231B or >= 0x23E9 and <= 0x23EC or 0x23F0 or 0x23F3 or 0x25FD or 0x25FE or 0x2614 or 0x2615 => true,
        >= 0x2648 and <= 0x2653 or 0x267F or 0x2693 or 0x26A1 or 0x26AA or 0x26AB => true,
        0x26BD or 0x26BE or 0x26C4 or 0x26C5 => true,
        0x26CE or 0x26D4 or 0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD => true,
        0x2705 or 0x270A or 0x270B or 0x2728 => true,
        0x274C or 0x274E or >= 0x2753 and <= 0x2755 or 0x2757 or >= 0x2795 and <= 0x2797 or 0x27B0 or 0x27BF => true,
        0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 => true,
        _ => false,
    };

    // Emoji are asked for in colour (color=true) when the match can be drawn in colour: COLR paint when
    // cairo is present, or colour bitmaps (CBDT, sbix), which need only FreeType. Otherwise without colour
    // (color=false), so glyphs are drawn as coverage: COLR-only fonts without cairo have no outlines to
    // draw. Noto Color Emoji (COLRv1 on Fedora, CBDT on Debian/Ubuntu) and Noto Emoji are the usual matches.
    private void FontConfigLookup(FontConfig config, uint codepoint)
    {
        bool emoji = IsEmoji(codepoint);
        if (emoji && (ColorGlyphPainter.Supported || ColorBitmapsSupported)
            && config.Match(codepoint, emoji, color: true, out string? path, out int faceIndex)
            && HasDrawableColor(path!, faceIndex))
        {
            AddCore(path!, faceIndex, fallback: true, emoji);
            return;
        }

        if (config.Match(codepoint, emoji, color: false, out path, out faceIndex))
        {
            AddCore(path!, faceIndex, fallback: true, emoji);
        }
    }

    // On the heap: a path is the app's or fontconfig's, of any length, and a stackalloc of it could end the thread.
    internal static byte[] NullTerminated(string path)
    {
        byte[] name = new byte[System.Text.Encoding.UTF8.GetByteCount(path) + 1];
        System.Text.Encoding.UTF8.GetBytes(path, name);
        return name;
    }

    private static nint FromFile(byte[] name)
    {
        fixed (byte* pointer = name)
        {
            return HB.hb_blob_create_from_file(pointer);
        }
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

    private static string? FirstExisting(string[] paths)
    {
        foreach (string path in paths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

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

    private static readonly string[] MonospaceCandidates =
    [
        "/usr/share/fonts/google-noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/noto/NotoSansMono-Regular.ttf",
        "/usr/share/fonts/liberation-mono-fonts/LiberationMono-Regular.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
        "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
        @"C:\Windows\Fonts\consola.ttf",
        "/System/Library/Fonts/Menlo.ttc",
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
            for (int i = 0; i < _count; i++)
            {
                HB.hb_blob_destroy(_fonts[i].Blob);
            }

            _count = 0;
            _fontConfig?.Release();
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
    private nint _wordIterator;        // ICU, opened on the first Thai, Lao, Khmer or Myanmar run
    private bool _wordIteratorFailed;

    // Per-paragraph scratch, indexed by codepoint.
    private uint[] _codePoints = new uint[64];
    private int[] _codePointOffset = new int[64];
    private sbyte[] _levels = new sbyte[64];
    private int _codePointCount;

    // Fallback font per codepoint the requested font lacks (-1: none found). Bounded by the characters used.
    private readonly Dictionary<uint, int> _fallback = [];

    // The library's generation the misses in _fallback were found in: a newer one looks for them again.
    private int _fallbackGeneration;

    private static readonly Lock BreakInitLock = new();
    private static bool s_breaksReady;

    internal HarfBuzzShaper(FontLibrary library)
    {
        HB.EnsureResolver();
        _library = library;
        _buffer = HB.hb_buffer_create();
        _unicode = HB.hb_unicode_funcs_get_default();
        SupportsBidi = NativeResolver.Has("sheenbidi");
        SupportsLineBreaking = NativeResolver.Has("unibreak");
        if (SupportsLineBreaking)
        {
            lock (BreakInitLock)
            {
                if (!s_breaksReady)
                {
                    UniBreak.InitLineBreak();
                    InstallWordBreaker();
                    s_breaksReady = true;
                }
            }
        }
    }

    // A libunibreak built before it exported word breaking leaves words to WordBoundaries' own kinds.
    private static void InstallWordBreaker()
    {
        try
        {
            UniBreak.InitWordBreak();
            WordBoundaries.Breaker ??= new UnicodeWordBreaker();
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    /// <summary>False when SheenBidi could not be loaded: all text is then laid out left to right.</summary>
    public bool SupportsBidi { get; }
    /// <summary>False when libunibreak could not be loaded: lines then break at spaces only.</summary>
    public bool SupportsLineBreaking { get; }
    /// <summary>False when ICU could not be loaded: Thai then breaks only at spaces.</summary>
    public bool SupportsThaiBreaking => Icu.Available;
    /// <summary>False when ICU could not be loaded: Thai, Lao, Khmer and Myanmar then break only at spaces.</summary>
    public static bool SupportsDictionaryBreaking => Icu.Available;

    public bool LastParagraphRtl { get; private set; }

    private nint HarfBuzzFont(int index)
    {
        if (index >= _fonts.Length)
        {
            int length = Math.Max(_library.Count, index + 1);
            Array.Resize(ref _blobs, length);
            Array.Resize(ref _faces, length);
            Array.Resize(ref _fonts, length);
        }

        if (_fonts[index] == 0)
        {
            FontLibrary.FontData data = _library[index];
            _blobs[index] = HB.hb_blob_reference(data.Blob); // kept mapped until this shaper is disposed
            _faces[index] = HB.hb_face_create(_blobs[index], (uint)data.FaceIndex);
            _fonts[index] = HB.hb_font_create(_faces[index]);
            FontLibrary.Vary(_fonts[index], data.Weight);
        }

        return _fonts[index];
    }

    private int Index(FontId id) => (uint)id.Value < (uint)_library.Count ? id.Value : 0;

    private nint Font(int index, float size)
    {
        nint font = HarfBuzzFont(index);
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
        sbyte[] cache = new sbyte[CoverageCacheSize];
        cache.AsSpan().Fill(-1);
        return cache;
    }

    private uint Script(uint codepoint)
    {
        if (codepoint >= CoverageCacheSize)
        {
            return HB.hb_unicode_script(_unicode, codepoint);
        }

        uint script = _scriptCache[codepoint];
        if (script == 0)
        {
            _scriptCache[codepoint] = script = HB.hb_unicode_script(_unicode, codepoint);
        }

        return script;
    }

    private int Category(uint codepoint)
    {
        if (codepoint >= CoverageCacheSize)
        {
            return HB.hb_unicode_general_category(_unicode, codepoint);
        }

        int category = _categoryCache[codepoint];
        if (category < 0)
        {
            _categoryCache[codepoint] = (sbyte)(category = HB.hb_unicode_general_category(_unicode, codepoint));
        }

        return category;
    }

    private byte[][] _coverage = [];

    private bool Covers(int font, uint codepoint)
    {
        if (codepoint < CoverageCacheSize)
        {
            if (font >= _coverage.Length)
            {
                Array.Resize(ref _coverage, Math.Max(font + 1, _coverage.Length * 2));
            }

            byte[] cache = _coverage[font] ??= new byte[CoverageCacheSize];
            if (cache[codepoint] != 0)
            {
                return cache[codepoint] == 1;
            }

            bool has = CoversNative(font, codepoint);
            cache[codepoint] = has ? (byte)1 : (byte)2;
            return has;
        }

        return CoversNative(font, codepoint);
    }

    private bool CoversNative(int font, uint codepoint)
    {
        uint glyph;
        return HB.hb_font_get_nominal_glyph(HarfBuzzFont(font), codepoint, &glyph) != 0;
    }

    /// <summary>
    /// Whether a registered font has a glyph for <paramref name="codepoint"/> (directly or by fallback).
    /// </summary>
    public bool CanRender(uint codepoint, FontId font) => Covers(Index(font), codepoint) || FallbackFor(codepoint) >= 0;

    // The fallback font for a codepoint the requested font lacks, or -1.
    private int FallbackFor(uint codepoint)
    {
        if (_fallbackGeneration != _library.Generation)
        {
            ForgetMisses();
        }

        if (_fallback.TryGetValue(codepoint, out int font))
        {
            return font;
        }

        // Emoji prefer an emoji font (one that joins sequences) over any other fallback that covers them.
        if (FontLibrary.IsEmoji(codepoint))
        {
            font = ScanFallbacks(codepoint, emojiFonts: true);
            if (font < 0 && _library.TryDiscover(codepoint))
            {
                font = ScanFallbacks(codepoint, emojiFonts: true);
            }

            if (font >= 0)
            {
                _fallback[codepoint] = font;
                return font;
            }
        }

        // Everything else prefers a text font: emoji fonts also cover symbols such as ✔ and ❤, but draw
        // them emoji-sized (and in colour). They are the last resort.
        font = ScanFallbacks(codepoint, emojiFonts: false);
        if (font < 0 && _library.TryDiscover(codepoint))
        {
            font = ScanFallbacks(codepoint, emojiFonts: false);
        }

        if (font < 0)
        {
            font = ScanFallbacks(codepoint, emojiFonts: true);
        }

        _fallback[codepoint] = font;
        return font;
    }

    // A character asked for in emoji presentation (followed by U+FE0F, or a keycap's U+20E3): an emoji
    // font that has it, or -1. Rare, so not cached.
    private int EmojiPresentationFont(uint codepoint)
    {
        int font = ScanFallbacks(codepoint, emojiFonts: true);
        // No emoji font registered yet: discovering any emoji brings one in.
        if (font < 0 && !_emojiDiscovered)
        {
            _emojiDiscovered = true;
            FallbackFor(0x1F600);
            font = ScanFallbacks(codepoint, emojiFonts: true);
        }

        return font;
    }

    private bool _emojiDiscovered;

    // The system's fonts changed (RefreshFallbacks): the characters no font had are looked for again.
    private void ForgetMisses()
    {
        _fallbackGeneration = _library.Generation;
        foreach ((uint codepoint, int font) in _fallback)
        {
            if (font < 0)
            {
                _fallback.Remove(codepoint);
            }
        }

        _emojiDiscovered = false;
    }

    /// <summary>See <see cref="FontLibrary.RefreshFallbacks"/>.</summary>
    public bool RefreshFonts() => _library.RefreshFallbacks();

    // emojiFonts: true = only emoji fonts, false = only other fonts, null = any.
    private int ScanFallbacks(uint codepoint, bool? emojiFonts)
    {
        for (int i = 0; i < _library.Count; i++)
        {
            bool kindMatches = emojiFonts is not bool emoji || _library[i].Emoji == emoji;
            if (_library[i].Fallback && kindMatches && Covers(i, codepoint))
            {
                return i;
            }
        }

        return -1;
    }

    public FontMetrics GetMetrics(FontId font, float size)
    {
        HarfBuzzFontExtents extents;
        HB.hb_font_get_h_extents(Font(Index(font), size), &extents);
        return new FontMetrics(extents.Ascender / 64f, -extents.Descender / 64f, extents.LineGap / 64f);
    }

    private static bool IsJoiner(uint codepoint)
        => codepoint is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF)
            or (>= 0x1F3FB and <= 0x1F3FF);

    private readonly TextRun[] _oneRun = new TextRun[1];

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        _oneRun[0] = new TextRun(text.Length, font, size);
        return Shape(text, _oneRun, ref glyphs);
    }

    public DecorationMetrics GetDecorationMetrics(FontId font, float size)
    {
        nint harfBuzzFont = Font(Index(font), size);
        var metrics = DecorationMetrics.Approximate(size);
        int underlineOffset, underlineSize, strikeoutOffset, strikeoutSize;
        // hb_ot_metrics_get_position (HarfBuzz 2.6): font units scaled to 1/64 px, y up.
        // Both halves are read whatever the first answers (&, not &&), as before.
        bool hasUnderline =
            HB.hb_ot_metrics_get_position(harfBuzzFont, HB.MetricsUnderlineOffset, &underlineOffset) != 0
            & HB.hb_ot_metrics_get_position(harfBuzzFont, HB.MetricsUnderlineSize, &underlineSize) != 0;
        bool hasStrikeout =
            HB.hb_ot_metrics_get_position(harfBuzzFont, HB.MetricsStrikeoutOffset, &strikeoutOffset) != 0
            & HB.hb_ot_metrics_get_position(harfBuzzFont, HB.MetricsStrikeoutSize, &strikeoutSize) != 0;
        bool fontUnderline = hasUnderline && underlineSize > 0;
        bool fontStrikeout = hasStrikeout && strikeoutSize > 0;
        return new DecorationMetrics(
            fontUnderline ? -underlineOffset / 64f : metrics.UnderlineOffset,
            fontUnderline ? underlineSize / 64f : metrics.UnderlineThickness,
            fontStrikeout ? -strikeoutOffset / 64f : metrics.StrikeOffset,
            fontStrikeout ? strikeoutSize / 64f : metrics.StrikeThickness);
    }

    public int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs) =>
        Shape(text, runs, TextDirection.Auto, ref glyphs);

    // Short texts of one font and size shaped before; emptied when the fonts there are change, as what a text shapes
    // to depends on them (a font for characters that had none).
    private readonly ShapeCache _cache = new();
    private int _cacheGeneration, _cacheFonts;

    /// <summary>Texts given back from the cache of short texts shaped before, and texts added to it (tests).</summary>
    internal ShapeCache Cache => _cache;

    public int Shape(
        ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)
    {
        if (runs.Length != 1 || text.IsEmpty || text.Length > ShapeCache.MaxText)
        {
            return ShapeText(text, runs, direction, ref glyphs);
        }

        if (_cacheGeneration != _library.Generation || _cacheFonts != _library.Count)
        {
            _cache.Clear();
            _cacheGeneration = _library.Generation;
            _cacheFonts = _library.Count;
        }

        if (_cache.TryGet(text, runs[0], direction, ref glyphs, out int kept, out bool rightToLeft))
        {
            LastParagraphRtl = rightToLeft;
            return kept;
        }

        int count = ShapeText(text, runs, direction, ref glyphs);
        _cache.Add(text, runs[0], direction, glyphs.AsSpan(0, count), LastParagraphRtl);
        return count;
    }

    private int ShapeText(
        ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)
    {
        LastParagraphRtl = false;
        if (text.IsEmpty || runs.IsEmpty)
        {
            return 0;
        }

        // Codepoints, and where each starts in the UTF-16 text.
        if (_codePoints.Length < text.Length)
        {
            int capacity = Math.Max(text.Length, _codePoints.Length * 2);
            _codePoints = new uint[capacity];
            _codePointOffset = new int[capacity];
            _levels = new sbyte[capacity];
        }

        int count = 0;
        bool maybeRtl = false;
        for (int i = 0; i < text.Length; i++)
        {
            uint codepoint = text[i];
            int at = i;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codepoint = (uint)char.ConvertToUtf32(text[i], text[++i]);
            }

            maybeRtl |= codepoint >= 0x0590;
            _codePoints[count] = codepoint;
            _codePointOffset[count++] = at;
        }

        _codePointCount = count;

        // Bidi levels (skipped for text that can't contain right-to-left characters).
        // The text is one paragraph: its direction comes from the first strong character (left to right if
        // none). SheenBidi ends a paragraph at a paragraph separator (bidi class B: line feed, U+2029); the
        // paragraphs after one keep the first one's direction.
        LastParagraphRtl = false;
        if ((maybeRtl || direction == TextDirection.RightToLeft) && SupportsBidi)
        {
            BidiLevels(count, direction);
        }
        else
        {
            _levels.AsSpan(0, count).Clear();
        }

        // Runs of one level, script, font and style run, shaped one at a time and appended in logical order.
        int total = 0;
        float pen = 0;
        int position = 0, style = 0;
        while (position < count)
        {
            while (style < runs.Length - 1 && _codePointOffset[position] >= runs[style].End)
            {
                style++;
            }

            int primary = Index(runs[style].Font);
            float size = runs[style].Size;
            int styleEnd = style < runs.Length - 1 ? runs[style].End : int.MaxValue;
            int runStart = position;
            sbyte level = _levels[position];
            int runFont = -1;
            uint runScript = HB.ScriptCommon;
            for (; position < count; position++)
            {
                uint codepoint = _codePoints[position];
                if (_levels[position] != level || _codePointOffset[position] >= styleEnd)
                {
                    break;
                }

                uint script = Script(codepoint);
                bool neutral = script == HB.ScriptCommon || script == HB.ScriptInherited || script == HB.ScriptUnknown;
                int category = Category(codepoint);
                bool attaches = category
                    is HB.CategoryNonSpacingMark or HB.CategoryEnclosingMark or HB.CategorySpacingMark
                    || IsJoiner(codepoint);
                int chosen;
                if (runFont >= 0 && (attaches || category == HB.CategoryFormat))
                {
                    chosen = runFont;            // marks stay with their base
                }
                else if (position + 1 < count
                    && _codePoints[position + 1] is 0xFE0F or 0x20E3
                    && EmojiPresentationFont(codepoint) is int emojiFont and >= 0)
                {
                    chosen = emojiFont;
                }
                // Spaces and punctuation inside a fallback run stay in it, except in an emoji font, whose
                // spaces and symbols are emoji-sized.
                // Emoji are neutral too, but a text font that happens to cover them (Segoe UI Symbol does) draws them
                // as outlines.
                else if (runFont >= 0 && runFont != primary && neutral
                    && !_library[runFont].Emoji && !FontLibrary.IsEmoji(codepoint) && Covers(runFont, codepoint))
                {
                    chosen = runFont;
                }
                else if (codepoint < 0x20 || Covers(primary, codepoint))
                {
                    chosen = primary;
                }
                else
                {
                    chosen = FallbackFor(codepoint) is int fallbackFont and >= 0 ? fallbackFont : primary;
                }

                if (runFont < 0)
                {
                    runFont = chosen;
                }
                else if (chosen != runFont)
                {
                    break;
                }

                if (!neutral)
                {
                    if (runScript == HB.ScriptCommon)
                    {
                        runScript = script;
                    }
                    else if (script != runScript)
                    {
                        break;
                    }
                }
            }

            total = ShapeRun(
                text, runStart, position, level, runFont, runScript, primary, size, ref glyphs, total, ref pen);
        }

        return total;
    }

    private int ShapeRun(
        ReadOnlySpan<char> text, int firstCodePoint, int endCodePoint, sbyte level, int font, uint script,
        int primary, float size, ref ShapedGlyph[] glyphs, int total, ref float pen)
    {
        int start = _codePointOffset[firstCodePoint];
        int end = endCodePoint < _codePointCount ? _codePointOffset[endCodePoint] : text.Length;
        bool rightToLeft = (level & 1) != 0;
        HB.hb_buffer_clear_contents(_buffer);
        fixed (char* chars = text)
        {
            HB.hb_buffer_add_utf16(_buffer, chars, text.Length, (uint)start, end - start);
        }

        HB.hb_buffer_set_direction(_buffer, rightToLeft ? HB.DirectionRtl : HB.DirectionLtr);
        if (script != HB.ScriptCommon)
        {
            HB.hb_buffer_set_script(_buffer, script);
        }

        HB.hb_buffer_guess_segment_properties(_buffer);
        if (_library[font].NoLigatures)
        {
            // Standard, contextual and discretionary ligatures and contextual alternates off over the whole run.
            HarfBuzzFeature* off = stackalloc HarfBuzzFeature[4];
            off[0] = new HarfBuzzFeature(HB.Tag('l', 'i', 'g', 'a'));
            off[1] = new HarfBuzzFeature(HB.Tag('c', 'l', 'i', 'g'));
            off[2] = new HarfBuzzFeature(HB.Tag('c', 'a', 'l', 't'));
            off[3] = new HarfBuzzFeature(HB.Tag('d', 'l', 'i', 'g'));
            HB.hb_shape(Font(font, size), _buffer, (nint)off, 4);
        }
        else
        {
            HB.hb_shape(Font(font, size), _buffer, 0, 0);
        }

        uint glyphCount;
        HarfBuzzGlyphInfo* infos = HB.hb_buffer_get_glyph_infos(_buffer, &glyphCount);
        HarfBuzzGlyphPosition* positions = HB.hb_buffer_get_glyph_positions(_buffer, &glyphCount);
        if (glyphs.Length < total + glyphCount)
        {
            Array.Resize(ref glyphs, Math.Max(total + (int)glyphCount, glyphs.Length * 2));
        }

        var runFont = new FontId(font);
        var styleFont = new FontId(primary);
        for (int j = 0; j < glyphCount; j++)
        {
            // HarfBuzz returns right-to-left runs in visual order
            int source = rightToLeft ? (int)glyphCount - 1 - j : j;
            ref ShapedGlyph glyph = ref glyphs[total++];
            glyph.Glyph = GlyphIds.Pack(infos[source].Codepoint, runFont, styleFont);
            glyph.Cluster = (int)infos[source].Cluster;
            glyph.Advance = positions[source].XAdvance / 64f;
            glyph.OffsetX = positions[source].XOffset / 64f;
            glyph.X = pen + glyph.OffsetX;
            glyph.Y = -positions[source].YOffset / 64f;
            glyph.Level = (byte)level;
            pen += glyph.Advance;
        }

        return total;
    }

    private void BidiLevels(int count, TextDirection direction)
    {
        fixed (uint* codePoints = _codePoints)
        fixed (sbyte* levels = _levels)
        {
            var sequence = new SheenBidi.CodepointSequence
            {
                Encoding = SheenBidi.EncodingUtf32,
                Buffer = codePoints,
                Length = (nuint)count,
            };
            nint algorithm = SheenBidi.AlgorithmCreate(&sequence);
            if (algorithm == 0)
            {
                new Span<sbyte>(levels, count).Clear();
                return;
            }

            byte baseLevel = direction switch
            {
                TextDirection.LeftToRight => 0,
                TextDirection.RightToLeft => 1,
                _ => SheenBidi.LevelDefaultLtr,
            };
            int at = 0;
            while (at < count)
            {
                nint paragraph = SheenBidi.CreateParagraph(algorithm, (nuint)at, (nuint)(count - at), baseLevel);
                if (paragraph == 0)
                {
                    new Span<sbyte>(levels + at, count - at).Clear();
                    break;
                }

                int length = (int)SheenBidi.ParagraphLength(paragraph);
                if (at == 0)
                {
                    baseLevel = SheenBidi.ParagraphBaseLevel(paragraph);
                    LastParagraphRtl = (baseLevel & 1) != 0;
                }

                var paragraphLevels = new ReadOnlySpan<sbyte>(SheenBidi.ParagraphLevels(paragraph), length);
                paragraphLevels.CopyTo(new Span<sbyte>(levels + at, length));
                SheenBidi.ParagraphRelease(paragraph);
                if (length <= 0)
                {
                    break;
                }

                at += length;
            }

            SheenBidi.AlgorithmRelease(algorithm);
        }
    }

    public void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks)
    {
        // libunibreak writes text.Length bytes through the pointer, whatever the span's length.
        if (breaks.Length < text.Length)
        {
            throw new ArgumentException("Needs a byte for each character of the text.", nameof(breaks));
        }

        if (!SupportsLineBreaking || text.IsEmpty)
        {
            for (int i = 0; i < text.Length; i++)
            {
                breaks[i] = text[i] == ' ' ? LineBreak.Allow : LineBreak.No;
            }
        }
        else
        {
            fixed (char* chars = text)
            fixed (byte* breakBytes = breaks)
            {
                UniBreak.SetLineBreaksUtf16(chars, (nuint)text.Length, null, breakBytes);
            }
        }

        DictionaryBreaks(text, breaks);
    }

    // Letters and marks of the other scripts written without spaces (UAX #14 class SA), by script; digits
    // and punctuation end a run so ICU's boundaries next to them (which libunibreak already handles) are
    // not taken as break opportunities. 0: not one of them.
    internal static int DictionaryScript(char character) => character switch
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
        if (_wordIteratorFailed)
        {
            return;
        }

        for (int i = 0; i < text.Length;)
        {
            int script = DictionaryScript(text[i]);
            if (script == 0)
            {
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && DictionaryScript(text[i]) == script)
            {
                i++;
            }

            int length = i - start;
            if (length < 2)
            {
                continue;
            }

            if (_wordIterator == 0)
            {
                _wordIterator = Icu.OpenWordIterator();
                if (_wordIterator == 0)
                {
                    _wordIteratorFailed = true;
                    return;
                }
            }

            fixed (char* chars = text)
            {
                if (!Icu.SetText(_wordIterator, chars + start, length))
                {
                    continue;
                }

                Icu.First(_wordIterator);
                for (int at = Icu.Next(_wordIterator); at != Icu.UbrkDone && at < length; at = Icu.Next(_wordIterator))
                {
                    if (at > 0)
                    {
                        breaks[start + at - 1] = LineBreak.Allow;
                    }
                }

                Icu.SetText(_wordIterator, null, 0); // don't keep a pointer into unpinned memory
            }
        }
    }

    public void Dispose()
    {
        for (int i = 0; i < _fonts.Length; i++)
        {
            if (_fonts[i] != 0)
            {
                HB.hb_font_destroy(_fonts[i]);
            }

            if (_faces[i] != 0)
            {
                HB.hb_face_destroy(_faces[i]);
            }

            if (_blobs[i] != 0)
            {
                HB.hb_blob_destroy(_blobs[i]);
            }
        }

        _fonts = _faces = _blobs = [];
        HB.hb_buffer_destroy(_buffer);
        Icu.Close(_wordIterator);
        _wordIterator = 0;
    }
}

/// <summary>
/// FreeType rasterization (light hinting, 8-bit coverage, subpixel pen offsets). One instance per thread.
/// </summary>
public sealed unsafe class FreeTypeRasterizer : IGlyphRasterizer, IDisposable
{
    private readonly FontLibrary _library;
    private readonly nint _freeType;
    private nint[] _faces = [], _blobs = [];
    private float[] _sizes = [];
    private readonly ColorGlyphPainter? _color;
    private byte[] _scaled = new byte[64 * 64 * 4];   // a colour bitmap scaled from its strike
    private float[] _rowSums = new float[64 * 4];      // horizontal pass of the box filter, one source row
    private int _growths;

    // An oblique face leans its outlines by 0.2 of their height, about 11 degrees, as browsers synthesize an italic.
    private const int ObliqueSlant = 0x3333;

    public int Growths => _growths + (_color?.Growths ?? 0);

    internal FreeTypeRasterizer(FontLibrary library)
    {
        FT.EnsureResolver();
        _library = library;
        _color = ColorGlyphPainter.TryCreate(library);
        nint freeType;
        if (FT.FT_Init_FreeType(&freeType) != 0)
        {
            throw new InvalidOperationException("FT_Init_FreeType failed.");
        }

        _freeType = freeType;
    }

    private FT_FaceRec* Face(FontId id, float pixelSize)
    {
        int index = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        if (index >= _faces.Length)
        {
            Array.Resize(ref _faces, _library.Count);
            Array.Resize(ref _blobs, _library.Count);
            Array.Resize(ref _sizes, _library.Count);
            _growths++;
        }

        if (_faces[index] == 0)
        {
            FontLibrary.FontData data = _library[index];
            FT_FaceRec* loaded;
            var length = new CLong(data.Length);
            if (FT.FT_New_Memory_Face(_freeType, (byte*)data.Data, length, new CLong(data.FaceIndex), &loaded) != 0)
            {
                return null;
            }

            FontLibrary.Vary(_freeType, loaded, data.Weight);
            _faces[index] = (nint)loaded;
            _blobs[index] = HB.hb_blob_reference(data.Blob); // FreeType reads the mapping: kept until this is disposed
        }

        var face = (FT_FaceRec*)_faces[index];
        if (_sizes[index] != pixelSize)
        {
            // 26.6 points at 72 dpi == pixels.
            FT.FT_Set_Char_Size(face, new CLong(0), new CLong((nint)MathF.Round(pixelSize * 64)), 72, 72);
            _sizes[index] = pixelSize;
        }

        return face;
    }

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        // Colour (COLR) glyphs are painted; everything else is a FreeType outline.
        if (_color != null && _color.TryPaint(font, glyph, pixelSize, subpixelX, out image))
        {
            return true;
        }

        FT_FaceRec* face = Face(font, pixelSize);
        if (face == null)
        {
            return false;
        }

        long flags = face->FaceFlags.Value;
        if ((flags & FT.FaceFlagColor) != 0 && (flags & FT.FaceFlagFixedSizes) != 0 && face->NumFixedSizes > 0
            && FontLibrary.ColorBitmapsSupported && TryColorBitmap(face, font, glyph, pixelSize, out image))
        {
            return true;
        }

        var delta = new FT_Vector { X = new CLong((nint)MathF.Round(subpixelX * 64)), Y = new CLong(0) };
        bool oblique = (uint)font.Value < (uint)_library.Count && _library[font.Value].Oblique;
        var slant = new FT_Matrix
        {
            XX = new CLong(0x10000),
            XY = new CLong(ObliqueSlant),
            YX = new CLong(0),
            YY = new CLong(0x10000),
        };
        FT.FT_Set_Transform(face, oblique ? &slant : null, &delta);
        if (FT.FT_Load_Glyph(face, glyph, FT.LoadRender | FT.LoadTargetLight) != 0)
        {
            return false;
        }

        FT_GlyphSlotRec* slot = face->Glyph;
        ref FT_Bitmap bitmap = ref slot->Bitmap;
        if (bitmap.PixelMode != FT.PixelModeGray || bitmap.Buffer == null)
        {
            return true; // empty (space) or unsupported (colour) glyph
        }

        int pitch = Math.Abs(bitmap.Pitch);
        var bitmapBytes = new ReadOnlySpan<byte>(bitmap.Buffer, pitch * (int)bitmap.Rows);
        image = new GlyphImage(
            bitmapBytes, (int)bitmap.Width, (int)bitmap.Rows, bitmap.Pitch, slot->BitmapLeft, slot->BitmapTop);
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
            float pixelsPerEm = sizes[i].YPpem.Value / 64f;
            if (pixelsPerEm <= 0)
            {
                continue;
            }

            bool better = best < 0
                || (bestPpem < pixelSize ? pixelsPerEm > bestPpem : pixelsPerEm >= pixelSize && pixelsPerEm < bestPpem);
            if (better)
            {
                best = i;
                bestPpem = pixelsPerEm;
            }
        }

        if (best < 0 || FT.FT_Select_Size(face, best) != 0)
        {
            return false;
        }

        // The next outline glyph must set its size again.
        _sizes[(uint)font.Value < (uint)_library.Count ? font.Value : 0] = -1;
        var zero = new FT_Vector();
        FT.FT_Set_Transform(face, null, &zero);
        if (FT.FT_Load_Glyph(face, glyph, FT.LoadRender | FT.LoadColor) != 0)
        {
            return false;
        }

        FT_GlyphSlotRec* slot = face->Glyph;
        ref FT_Bitmap bitmap = ref slot->Bitmap;
        if (bitmap.PixelMode != FT.PixelModeBgra || bitmap.Buffer == null || bitmap.Width == 0 || bitmap.Rows == 0)
        {
            return false;
        }

        float scale = pixelSize / bestPpem;
        int sourceWidth = (int)bitmap.Width;
        int sourceHeight = (int)bitmap.Rows;
        int sourcePitch = bitmap.Pitch;
        int targetWidth = Math.Max(1, (int)MathF.Round(sourceWidth * scale));
        int targetHeight = Math.Max(1, (int)MathF.Round(sourceHeight * scale));
        if (_scaled.Length < targetWidth * targetHeight * 4)
        {
            _scaled = new byte[Math.Max(targetWidth * targetHeight * 4, _scaled.Length * 2)];
            _growths++;
        }

        if (_rowSums.Length < targetWidth * 4)
        {
            _rowSums = new float[Math.Max(targetWidth * 4, _rowSums.Length * 2)];
            _growths++;
        }

        Resample(bitmap.Buffer, sourceWidth, sourceHeight, sourcePitch, _scaled, targetWidth, targetHeight);
        int left = (int)MathF.Round(slot->BitmapLeft * scale);
        int top = (int)MathF.Round(slot->BitmapTop * scale);
        int targetPitch = targetWidth * 4;
        Span<byte> pixels = _scaled.AsSpan(0, targetPitch * targetHeight);
        image = new GlyphImage(pixels, targetWidth, targetHeight, targetPitch, left, top, color: true);
        return true;
    }

    // Area-averaging resample of premultiplied BGRA (exact box filter when shrinking; when enlarging each
    // destination pixel takes its one covering source pixel's share, i.e. nearest with blended edges).
    private void Resample(
        byte* src, int sourceWidth, int sourceHeight, int sourcePitch, byte[] dst, int targetWidth, int targetHeight)
    {
        float stepX = (float)sourceWidth / targetWidth;
        float stepY = (float)sourceHeight / targetHeight;
        Span<float> sum = stackalloc float[4];
        float[] rows = _rowSums;
        for (int y = 0; y < targetHeight; y++)
        {
            float y0 = y * stepY, y1 = y0 + stepY;
            Array.Clear(rows, 0, targetWidth * 4);
            for (int sy = (int)y0; sy < sourceHeight && sy < y1; sy++)
            {
                float weightY = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                if (weightY <= 0)
                {
                    continue;
                }

                // A negative pitch stores the rows bottom up.
                byte* row = sourcePitch >= 0
                    ? src + (sy * sourcePitch)
                    : src + ((sourceHeight - 1 - sy) * -sourcePitch);
                for (int x = 0; x < targetWidth; x++)
                {
                    float x0 = x * stepX, x1 = x0 + stepX;
                    sum.Clear();
                    for (int sx = (int)x0; sx < sourceWidth && sx < x1; sx++)
                    {
                        float weightX = Math.Min(x1, sx + 1) - Math.Max(x0, sx);
                        if (weightX <= 0)
                        {
                            continue;
                        }

                        byte* pixel = row + (sx * 4);
                        sum[0] += pixel[0] * weightX;
                        sum[1] += pixel[1] * weightX;
                        sum[2] += pixel[2] * weightX;
                        sum[3] += pixel[3] * weightX;
                    }

                    int offset = x * 4;
                    rows[offset] += sum[0] * weightY;
                    rows[offset + 1] += sum[1] * weightY;
                    rows[offset + 2] += sum[2] * weightY;
                    rows[offset + 3] += sum[3] * weightY;
                }
            }

            float inverseArea = 1f / (stepX * stepY);
            int destination = y * targetWidth * 4;
            for (int i = 0; i < targetWidth * 4; i++)
            {
                dst[destination + i] = (byte)Math.Min(255f, (rows[i] * inverseArea) + 0.5f);
            }
        }
    }

    public void Dispose()
    {
        foreach (nint face in _faces)
        {
            if (face != 0)
            {
                FT.FT_Done_Face((FT_FaceRec*)face);
            }
        }

        foreach (nint blob in _blobs)
        {
            if (blob != 0)
            {
                HB.hb_blob_destroy(blob);
            }
        }

        _faces = _blobs = [];
        _color?.Dispose();
        FT.FT_Done_FreeType(_freeType);
    }
}

/// <summary>The files of an app's own UI faces (<see cref="FontLibrary.CreateDefault(UiFontFiles?)"/>): ids 0 to 4.
/// The bold may be any heavier weight (a semibold, say): it is what <c>Bold()</c> draws.</summary>
public sealed record UiFontFiles
{
    public string? Regular { get; init; }
    public string? Bold { get; init; }
    public string? Italic { get; init; }
    public string? BoldItalic { get; init; }

    /// <summary>
    /// The regular and italic faces' weight where they are a variable font (440 for Inter, say), held
    /// within the font's range; 0 is the font's own. The bold may then be the same file at <see cref="BoldWeight"/>.
    /// </summary>
    public float Weight { get; init; }

    /// <summary>The bold and bold italic faces' weight where they are a variable font; 0 is the font's own.</summary>
    public float BoldWeight { get; init; }

    /// <summary>The monospace face, id 4 (<see cref="FontId.Monospace"/>).</summary>
    public string? Monospace { get; init; }

    /// <summary>
    /// The monospace family's bold, id 5 (<see cref="FontId.MonospaceBold"/>), where its file isn't named as the
    /// regular's is (<c>-Bold</c> for <c>-Regular</c>), or is a medium or semibold; left out, it's found by that name.
    /// </summary>
    public string? MonospaceBold { get; init; }

    /// <summary>The monospace family's italic, id 6, as <see cref="MonospaceBold"/> is found.</summary>
    public string? MonospaceItalic { get; init; }

    /// <summary>The monospace family's bold italic, id 7, as <see cref="MonospaceBold"/> is found.</summary>
    public string? MonospaceBoldItalic { get; init; }
}
