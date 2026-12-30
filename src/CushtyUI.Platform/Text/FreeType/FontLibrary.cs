using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// The set of fonts an app can use, memory-mapped once and shared read-only by the application-thread
/// shaper and the render-thread rasterizer (each keeps faces of its own, so neither needs locks). Fonts are only
/// ever appended: the shaper may add a fallback font while the render thread draws, and a glyph never reaches the
/// render thread before the font it names is published.
/// </summary>
public sealed class FontLibrary : IDisposable
{
    internal readonly record struct FontData(
        MappedFontFile File, int FaceIndex, string Path, bool Fallback, bool Emoji = false, bool NoLigatures = false,
        bool Oblique = false, float Weight = 0);

    // 'wght', a variable font's weight axis.
    private const uint WeightAxis = ('w' << 24) | ('g' << 16) | ('h' << 8) | 't';

    // Sets a face of a variable font to its weight, the other axes at their defaults; the weight is held within the
    // axis's range. A face with no weight axis is left as it is.
    internal static void Vary(FontFace face, float weight)
    {
        if (weight <= 0 || face.GetVariations(out _) is not { } variations)
        {
            return;
        }

        int count = Math.Min(variations.Axes.Count, 16);
        Span<long> coordinates = stackalloc long[count];
        bool found = false;
        for (int axis = 0; axis < count; axis++)
        {
            FontVariationAxis info = variations.Axes[axis];
            long value = info.Default;
            if (info.Tag == WeightAxis)
            {
                long fixedWeight = (long)MathF.Round(weight * 65536);
                value = Math.Clamp(fixedWeight, info.Minimum, info.Maximum);
                found = true;
            }

            coordinates[axis] = value;
        }

        if (found)
        {
            face.SetDesignCoordinates(coordinates);
        }
    }

    private FontData[] _fonts = new FontData[8];
    private int _count;
    private readonly Lock _gate = new();

    internal int Count => Volatile.Read(ref _count);
    // A shaper or rasterizer takes its own reference to a font's file, so one still drawing after the library is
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
    /// <paramref name="emoji"/> marks an emoji font: emoji (and characters followed by U+FE0F) prefer it. Every text
    /// of the app falls back to it, so call it as the app starts; <see cref="UiFontFiles.Fallbacks"/> lists fonts in
    /// an order of their own, for a theme or for monospace text, and can be changed while the app runs.
    /// </summary>
    public bool AddFallback(string path, int faceIndex = 0, bool emoji = false)
        => AddCore(path, faceIndex, fallback: true, emoji) >= 0;

    /// <summary>
    /// How TrueType glyphs are fitted to the pixel grid: <c>CUSHTY_HINTING=light</c> or <c>instructions</c>, else
    /// by the font's own instructions on Windows, whose faces are hinted for small sizes by hand (Segoe UI's strokes
    /// come out darker and crisper at 9 to 12 px than light hinting makes them), and light elsewhere, as the desktops
    /// there set it.
    /// Set it before the first glyph is drawn: a face keeps the hinting it was first drawn with.
    /// </summary>
    public GlyphHinting Hinting { get; set; } = DefaultHinting;

    private static readonly GlyphHinting DefaultHinting = HintingFromEnvironment();

    /// <summary>
    /// Whether colour bitmap glyphs (CBDT/CBLC as in Noto Color Emoji on many distributions, sbix as in Apple
    /// Color Emoji) are drawn in colour; <c>CUSHTY_COLOR_EMOJI=0</c> turns them off along with COLR painting.
    /// </summary>
    public static bool ColorBitmapsSupported { get; } = Environment.GetEnvironmentVariable("CUSHTY_COLOR_EMOJI") != "0";

    private int AddCore(
        string path,
        int faceIndex,
        bool fallback,
        bool emoji = false,
        bool noLigatures = false,
        bool oblique = false,
        int reuseFrom = 0,
        float weight = 0)
    {
        lock (_gate)
        {
            for (int i = reuseFrom; i < _count; i++)
            {
                bool same = _fonts[i].Path == path
                    && _fonts[i].FaceIndex == faceIndex
                    && _fonts[i].NoLigatures == noLigatures
                    && _fonts[i].Oblique == oblique
                    && _fonts[i].Weight == weight;
                // A glyph of ids 0 to 7 is drawn in the window's own face of that id, which a theme can change: one of
                // those is a font of its own as a fallback.
                bool isUiFace = i < UiFaces && !_fonts[i].Fallback;
                if (same && !(fallback && isUiFace))
                {
                    // Only the shaper (the thread calling this) reads these two; the other fields are unchanged.
                    if ((emoji && !_fonts[i].Emoji) || (fallback && !_fonts[i].Fallback))
                    {
                        _fonts[i] = _fonts[i] with
                        {
                            Emoji = emoji || _fonts[i].Emoji,
                            Fallback = fallback || _fonts[i].Fallback,
                        };
                    }

                    return i;
                }
            }

            if (MappedFontFile.Open(path) is not { } file)
            {
                return -1;
            }

            if (_count == _fonts.Length)
            {
                var grown = new FontData[_fonts.Length * 2];
                _fonts.CopyTo(grown, 0);
                Volatile.Write(ref _fonts, grown);
            }

            _fonts[_count] = new FontData(file, faceIndex, path, fallback, emoji, noLigatures, oblique, weight);
            Volatile.Write(ref _count, _count + 1);
            return _count - 1;
        }
    }

    /// <summary>
    /// Registers a regular (id 0), bold (id 1), italic (id 2) and bold italic (id 3) UI sans-serif from well-known
    /// system locations (a missing italic is the upright font), and a monospace face (id 4,
    /// <see cref="FontId.Monospace"/>; the regular where there is none). <c>CUSHTY_FONT</c>, <c>CUSHTY_FONT_BOLD</c>,
    /// <c>CUSHTY_FONT_ITALIC</c>, <c>CUSHTY_FONT_BOLD_ITALIC</c> and <c>CUSHTY_FONT_MONO</c> (with
    /// <c>CUSHTY_FONT_MONO_BOLD</c>, <c>_ITALIC</c> and <c>_BOLD_ITALIC</c>) override them. Returns null
    /// if none is found.
    /// Characters these fonts lack are drawn with fallback fonts found on demand (fontconfig on Linux,
    /// a list of well-known fonts elsewhere); <c>CUSHTY_FONT_FALLBACK=0</c> turns that off.
    /// </summary>
    public static FontLibrary? CreateDefault() => CreateDefault(null);

    /// <summary>
    /// As <see cref="CreateDefault()"/>, with the app's own UI faces in <paramref name="app"/> (files it ships, say)
    /// taking the place of the system's. The environment variables still win, and a face the app leaves out (or
    /// whose file is missing) comes from the system as before.
    /// </summary>
    public static FontLibrary? CreateDefault(UiFontFiles? app)
    {
        UiFontFiles? asked = app; // with the names of families, which the system's faces take the place of below
        if (OperatingSystem.IsMacOS())
        {
            app = MacSystemFaces(app);
        }

        if (OperatingSystem.IsLinux())
        {
            app = AndroidFonts.Under(app);
        }

        string? regular = Pick("CUSHTY_FONT", app?.Regular) ?? FirstExisting(RegularCandidates);
        if (regular == null)
        {
            return null;
        }

        string bold = Pick("CUSHTY_FONT_BOLD", app?.Bold) ?? FirstExisting(BoldCandidates) ?? regular;
        string italic = Pick("CUSHTY_FONT_ITALIC", app?.Italic) ?? FirstExisting(ItalicCandidates) ?? regular;
        string boldItalic = Pick("CUSHTY_FONT_BOLD_ITALIC", app?.BoldItalic)
            ?? FirstExisting(BoldItalicCandidates)
            ?? bold;
        string monospace = Pick("CUSHTY_FONT_MONO", app?.Monospace) ?? FirstExisting(MonospaceCandidates) ?? regular;
        var library = new FontLibrary();
        float weight = app?.Weight ?? 0;
        float boldWeight = app?.BoldWeight ?? 0;
        library.AddFace(regular, oblique: false, weight);
        library.AddFace(bold, oblique: false, boldWeight);
        library.AddFace(italic, oblique: false, weight);
        library.AddFace(boldItalic, oblique: false, boldWeight);
        if (!OperatingSystem.IsMacOS() || Pick("CUSHTY_FONT_MONO", app?.Monospace) != null
            || !library.AddSanFranciscoMono())
        {
            library.AddMonospace(
                monospace,
                Pick("CUSHTY_FONT_MONO_BOLD", app?.MonospaceBold),
                Pick("CUSHTY_FONT_MONO_ITALIC", app?.MonospaceItalic),
                Pick("CUSHTY_FONT_MONO_BOLD_ITALIC", app?.MonospaceBoldItalic));
        }

        library.DiscoverFallbacks = Environment.GetEnvironmentVariable("CUSHTY_FONT_FALLBACK") != "0";
        if (library.DiscoverFallbacks && NativeResolver.Has("fontconfig"))
        {
            // Started now, fontconfig is ready by the time a page first shows a character the UI faces lack.
            library._fontConfig = FontConfig.SystemFonts;
            library._fontConfig.Warm();
        }

        if (asked is not null && NamesAFamily(asked))
        {
            library.OwnFaces = library.FacesOf(asked);
        }

        library.UseFallbacks(asked);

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
        FindMonospaceStyles(regular, ref bold, ref italic, ref boldItalic);
        // Each face takes its own id, a file used twice too, so ids 4 to 7 are the family's whatever it has.
        AddFace(regular, oblique: false);
        AddFace(bold, oblique: false);
        AddFace(italic ?? regular, oblique: italic == null);
        AddFace(boldItalic ?? bold, oblique: boldItalic == null);
    }

    // The styles of a monospace family not given, beside its regular file; a bold there isn't is the regular.
    private static void FindMonospaceStyles(
        string regular, [NotNull] ref string? bold, ref string? italic, ref string? boldItalic)
    {
        bold ??= FirstExisting(MonospaceStyle(regular, "Bold")) ?? regular;
        italic ??= FirstExisting(MonospaceStyle(regular, "Italic"));
        boldItalic ??= FirstExisting(MonospaceStyle(regular, "BoldItalic"));
    }

    // The UI's faces, ids 0 to 7 (FontId.Regular to FontId.MonospaceBoldItalic).
    internal const int UiFaces = 8;

    /// <summary>
    /// The app's own fonts by the ids they stand for (0 to 7), where it named a family for some; null where each is
    /// the font of its number here.
    /// </summary>
    internal int[]? OwnFaces { get; private set; }

    private static bool NamesAFamily(UiFontFiles app) =>
        FamilyIn(app.Regular) != null || FamilyIn(app.Bold) != null || FamilyIn(app.Italic) != null
        || FamilyIn(app.BoldItalic) != null || FamilyIn(app.Monospace) != null;

    // What isn't a file that is there is a family's name, or nothing the system has either.
    private static string? FamilyIn(string? font) =>
        string.IsNullOrEmpty(font) || Existing(font) != null ? null : font;

    /// <summary>The fonts the app started with, by the ids they stand for (0 to 7).</summary>
    internal int[] StartFaces()
    {
        FillUiFaces();
        return OwnFaces is { } own ? [.. own] : [0, 1, 2, 3, 4, 5, 6, 7];
    }

    /// <summary>
    /// The fonts chosen for a window, by the id each takes the place of (0 to 7): a face they leave out, one that isn't
    /// there and one an environment variable names stay as in <paramref name="under"/>, the start's where not given. A
    /// family named for the regular or the monospace gives the styles left out too. Files asked for before are not
    /// opened again, so changing back and forth adds nothing.
    /// </summary>
    internal int[] FacesOf(UiFontFiles chosen, int[]? under = null)
    {
        int[] faces = under is null ? StartFaces() : [.. under];
        if (Count == 0)
        {
            return faces;
        }

        string? family = FromEnvironment("CUSHTY_FONT") == null ? FamilyIn(chosen.Regular) : null;
        Choose(faces, FontId.Regular, "CUSHTY_FONT", chosen.Regular, chosen.Weight);
        Choose(faces, FontId.Bold, "CUSHTY_FONT_BOLD", chosen.Bold ?? family, chosen.BoldWeight);
        Choose(faces, FontId.Italic, "CUSHTY_FONT_ITALIC", chosen.Italic ?? family, chosen.Weight);
        Choose(
            faces, FontId.BoldItalic, "CUSHTY_FONT_BOLD_ITALIC", chosen.BoldItalic ?? family, chosen.BoldWeight);

        string? bold = Existing(chosen.MonospaceBold);
        string? italic = Existing(chosen.MonospaceItalic);
        string? boldItalic = Existing(chosen.MonospaceBoldItalic);
        bool leansItalic = false, leansBoldItalic = false;
        if (Existing(chosen.Monospace) is { } monospace && FromEnvironment("CUSHTY_FONT_MONO") == null)
        {
            // A whole family: the styles it has no file for are made from those it has, as AddMonospace makes them.
            Choose(faces, FontId.Monospace, "CUSHTY_FONT_MONO", monospace);
            FindMonospaceStyles(monospace, ref bold, ref italic, ref boldItalic);
            leansItalic = italic == null;
            leansBoldItalic = boldItalic == null;
            italic ??= monospace;
            boldItalic ??= bold;
        }
        else if (FromEnvironment("CUSHTY_FONT_MONO") == null)
        {
            string? monospaceFamily = FamilyIn(chosen.Monospace);
            Choose(faces, FontId.Monospace, "CUSHTY_FONT_MONO", monospaceFamily);
            bold ??= monospaceFamily;
            italic ??= monospaceFamily;
            boldItalic ??= monospaceFamily;
        }

        Choose(faces, FontId.MonospaceBold, "CUSHTY_FONT_MONO_BOLD", bold);
        Choose(faces, FontId.MonospaceItalic, "CUSHTY_FONT_MONO_ITALIC", italic, oblique: leansItalic);
        Choose(faces, FontId.MonospaceBoldItalic, "CUSHTY_FONT_MONO_BOLD_ITALIC", boldItalic, oblique: leansBoldItalic);
        return faces;
    }

    private UiFontFiles? _own;

    /// <summary>The fallbacks the app lists for itself, as <see cref="FallbacksOf"/> gives them.</summary>
    internal int[][]? OwnFallbacks { get; private set; }

    /// <summary>Takes the fallbacks <paramref name="app"/> lists for the app's own.</summary>
    internal void UseFallbacks(UiFontFiles? app)
    {
        _own = app;
        OwnFallbacks = FallbacksOf(theme: null, app: null);
    }

    /// <summary>
    /// The fonts a window looks in for the characters its text's font lacks, by that font's id (0 to 7): its theme's
    /// lists, or where that leaves one out those set for every window, then those the app started with; null where none
    /// has any. Each is in the text's own style.
    /// </summary>
    internal int[][]? FallbacksOf(UiFontFiles? theme, UiFontFiles? app)
    {
        IReadOnlyList<string>? text = theme?.Fallbacks ?? app?.Fallbacks ?? _own?.Fallbacks;
        IReadOnlyList<string>? monospace =
            theme?.MonospaceFallbacks ?? app?.MonospaceFallbacks ?? _own?.MonospaceFallbacks ?? text;
        if (text is not { Count: > 0 } && monospace is not { Count: > 0 })
        {
            return null;
        }

        var listed = new int[UiFaces][];
        for (int id = 0; id < UiFaces; id++)
        {
            listed[id] = Listed(id < FontId.Monospace.Value ? text : monospace, style: id % FontId.Monospace.Value);
        }

        return listed;
    }

    private int[] Listed(IReadOnlyList<string>? names, int style)
    {
        var fonts = new List<int>();
        foreach (string name in names ?? [])
        {
            if (Named.Find(name) is { } regular)
            {
                fonts.Add(Named.FaceOf(new FontId(regular.Value + style)));
            }
        }

        return [.. fonts];
    }

    // A glyph says which font it is drawn with by its id, and 0 to 7 there mean the window's own faces: any other has
    // to come after them. In a library of fewer an id past the last is the regular, as added here.
    private void FillUiFaces()
    {
        while (Count is > 0 and < UiFaces)
        {
            FontData regular = this[0];
            AddCore(
                regular.Path, regular.FaceIndex, fallback: false, noLigatures: regular.NoLigatures,
                oblique: regular.Oblique, reuseFrom: int.MaxValue, weight: regular.Weight);
        }
    }

    private NamedFonts? _named;

    /// <summary>The families asked for by name or file on an element.</summary>
    internal NamedFonts Named => _named ?? Interlocked.CompareExchange(ref _named, new(this), null) ?? _named;

    /// <summary>A style of a family asked for by name: its index here, or -1 where its file can't be read.</summary>
    internal int AddNamed(FontLocation font, float weight, bool oblique, bool emoji)
    {
        FillUiFaces();
        return AddCore(
            font.Path, font.FaceIndex, fallback: false, emoji, oblique: oblique, reuseFrom: UiFaces, weight: weight);
    }

    /// <summary>The file of a family's style beside its regular one, by the usual names; null without one.</summary>
    internal static string? StyleBeside(string regular, bool bold, bool italic) =>
        FirstExisting(MonospaceStyle(regular, bold ? (italic ? "BoldItalic" : "Bold") : "Italic"));

    private void Choose(
        int[] faces, FontId id, string variable, string? file, float weight = 0, bool oblique = false)
    {
        string? found = Existing(file);
        if (FamilyIn(file) is { } family)
        {
            const int Styles = 4; // a family's, in the order of the ids
            if (FromEnvironment(variable) == null && Named.Find(family) is { } regular)
            {
                faces[id.Value] = Named.FaceOf(new FontId(regular.Value + (id.Value % Styles)));
            }

            return;
        }

        bool changes = found != null || weight > 0;
        if (!changes || FromEnvironment(variable) != null)
        {
            return;
        }

        FontData own = this[faces[id.Value]];
        int face = found != null
            ? AddCore(found, faceIndex: 0, fallback: false, oblique: oblique, reuseFrom: UiFaces, weight: weight)
            : AddCore(
                own.Path, own.FaceIndex, fallback: false, oblique: own.Oblique, reuseFrom: UiFaces, weight: weight);
        if (face >= 0)
        {
            faces[id.Value] = face;
        }
    }

    private void AddFace(string path, bool oblique, float weight = 0)
    {
        if (AddCore(path, faceIndex: 0, fallback: false, oblique: oblique, reuseFrom: int.MaxValue, weight: weight) < 0)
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

    // A Mac's UI font, San Francisco: one variable file upright and one leaning, at the weights the system draws its
    // text and its bold with (semibold, as Segoe's and Noto's bold here are). An app's own faces keep their places.
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static UiFontFiles? MacSystemFaces(UiFontFiles? app)
    {
        const string Upright = "/System/Library/Fonts/SFNS.ttf";
        const string Leaning = "/System/Library/Fonts/SFNSItalic.ttf";
        const float Regular = 400;
        const float Semibold = 600;
        if (!File.Exists(Upright))
        {
            return app;
        }

        string italic = File.Exists(Leaning) ? Leaning : Upright;
        UiFontFiles faces = app ?? new UiFontFiles();
        return faces with
        {
            Regular = faces.Regular ?? Upright,
            Bold = faces.Bold ?? Upright,
            Italic = faces.Italic ?? italic,
            BoldItalic = faces.BoldItalic ?? italic,
            Weight = faces.Weight == 0 ? Regular : faces.Weight,
            BoldWeight = faces.BoldWeight == 0 ? Semibold : faces.BoldWeight,
        };
    }

    // A Mac's monospace font where it has it, SF Mono: one variable file upright and one leaning, at the regular and
    // bold weights. False where it hasn't, and Menlo is taken.
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private bool AddSanFranciscoMono()
    {
        const string Upright = "/System/Library/Fonts/SFNSMono.ttf";
        const string Leaning = "/System/Library/Fonts/SFNSMonoItalic.ttf";
        const float Regular = 400;
        const float Bold = 700;
        if (!File.Exists(Upright))
        {
            return false;
        }

        bool leans = File.Exists(Leaning);
        string italic = leans ? Leaning : Upright;
        AddCore(Upright, faceIndex: 0, fallback: false, oblique: false, reuseFrom: int.MaxValue, weight: Regular);
        AddCore(Upright, faceIndex: 0, fallback: false, oblique: false, reuseFrom: int.MaxValue, weight: Bold);
        AddCore(italic, faceIndex: 0, fallback: false, oblique: !leans, reuseFrom: int.MaxValue, weight: Regular);
        AddCore(italic, faceIndex: 0, fallback: false, oblique: !leans, reuseFrom: int.MaxValue, weight: Bold);
        return true;
    }

    private static string? Pick(string variable, string? app) => FromEnvironment(variable) ?? Existing(app);

    private static string? FromEnvironment(string variable) => Existing(Environment.GetEnvironmentVariable(variable));

    /// <summary>
    /// Where a file is, or null: where it says, else beside the app, as one shipped with it is ("Fonts/Lora.ttf")
    /// whatever folder the app was started from, a shortcut's say.
    /// </summary>
    internal static string? Existing(string? file)
    {
        if (string.IsNullOrEmpty(file))
        {
            return null;
        }

        if (File.Exists(file))
        {
            return file;
        }

        string besideApp = Path.Combine(AppContext.BaseDirectory, file);
        return File.Exists(besideApp) ? besideApp : null;
    }

    /// <summary>
    /// Whether colour glyphs (COLR emoji) are painted in colour; <c>CUSHTY_COLOR_EMOJI=0</c> turns them off, and emoji
    /// then come from a monochrome emoji font.
    /// </summary>
    public static bool ColorGlyphsSupported { get; } = Environment.GetEnvironmentVariable("CUSHTY_COLOR_EMOJI") != "0";

    private static GlyphHinting HintingFromEnvironment()
    {
        string? named = Environment.GetEnvironmentVariable("CUSHTY_HINTING");
        if (Enum.TryParse(named, ignoreCase: true, out GlyphHinting hinting))
        {
            return hinting;
        }

        return OperatingSystem.IsWindows() ? GlyphHinting.Instructions : GlyphHinting.Light;
    }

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

    /// <summary>Where installed fonts are looked for on Linux; null where there is no fontconfig.</summary>
    internal FontConfig? Config => _fontConfig ?? (NativeResolver.Has("fontconfig") ? FontConfig.SystemFonts : null);

    /// <summary>
    /// Fallbacks and families are looked for in a fontconfig file of the test's own, with fonts of its own.
    /// </summary>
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
            else if (!FoundByTheSystem(codepoint) && !_candidatesAdded)
            {
                _candidatesAdded = true;
                if (OperatingSystem.IsLinux())
                {
                    AndroidFonts.AddFallbacks(this);
                }

                if (ColorGlyphsSupported)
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

    // Emoji are asked for in colour (color=true) when the match can be drawn in colour: COLR paint or colour
    // bitmaps (CBDT, sbix). Otherwise, with colour turned off, without (color=false), so glyphs are drawn as
    // coverage: COLR-only fonts have no outlines to draw. Noto Color Emoji (COLRv1 on Fedora, CBDT on
    // Debian/Ubuntu) and Noto Emoji are the usual matches.
    private void FontConfigLookup(FontConfig config, uint codepoint)
    {
        bool emoji = IsEmoji(codepoint);
        if (emoji && (ColorGlyphsSupported || ColorBitmapsSupported)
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

    // On a Mac, the font its own text system draws the character with, registered; the well-known fonts are then the
    // last word, for a character it has no font for.
    private bool FoundByTheSystem(uint codepoint) => OperatingSystem.IsMacOS() && CoreTextLookup(codepoint);

    // The font a Mac draws the character with, as its own text does: the system font's cascade for it, learnt as a file
    // and a face read by CushtyUI's own font code. False where the system has none, or isn't to be asked.
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private bool CoreTextLookup(uint codepoint)
    {
        if (!CoreTextFonts.Match(codepoint, out string? path, out string? postScriptName))
        {
            return false;
        }

        bool emoji = IsEmoji(codepoint);
        int faceIndex = FaceWith(path!, postScriptName, codepoint);
        if (faceIndex < 0)
        {
            return false;
        }

        // Apple Color Emoji is colour bitmaps alone: with colour off it has nothing to draw.
        if (emoji && !HasDrawableColor(path!, faceIndex))
        {
            return false;
        }

        return AddCore(path!, faceIndex, fallback: true, emoji) >= 0;
    }

    // Which face of a file (a .ttc holds several) has the character: the one named where it does, else the first
    // that does; -1 where none does or the file can't be read, and the well-known fonts are asked instead.
    private static int FaceWith(string path, string? postScriptName, uint codepoint)
    {
        const int MostFaces = 64;
        if (MappedFontFile.Open(path) is not { } file)
        {
            return -1;
        }

        try
        {
            int first = -1;
            for (int index = 0; index < MostFaces; index++)
            {
                if (FontFace.Open(file.Memory, index, out _) is not { } face)
                {
                    break;
                }

                if (face.GlyphIndex(codepoint) == 0)
                {
                    continue;
                }

                if (face.PostScriptName == postScriptName)
                {
                    return index;
                }

                if (first < 0)
                {
                    first = index;
                }
            }

            return first;
        }
        finally
        {
            file.Release();
        }
    }

    // On the heap: a path is the app's or fontconfig's, of any length, and a stackalloc of it could end the thread.
    internal static byte[] NullTerminated(string path)
    {
        byte[] name = new byte[System.Text.Encoding.UTF8.GetByteCount(path) + 1];
        System.Text.Encoding.UTF8.GetBytes(path, name);
        return name;
    }

    private static bool HasDrawableColor(string path, int faceIndex)
    {
        if (MappedFontFile.Open(path) is not { } file)
        {
            return false;
        }

        FontFace? face = FontFace.Open(file.Memory, faceIndex, out _);
        bool painted = face is not null && face.HasColorGlyphs;
        bool bitmaps = face is not null && face.HasColorBitmaps;
        file.Release();
        return (ColorGlyphsSupported && painted) || (ColorBitmapsSupported && bitmaps);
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

    // COLR emoji fonts, used where fontconfig is not available (unverified paths).
    private static readonly string[] ColorEmojiCandidates =
    [
        @"C:\Windows\Fonts\seguiemj.ttf",
    ];

    // Colour bitmap (sbix) emoji, used where fontconfig is not available (unverified path).
    private static readonly string[] ColorBitmapEmojiCandidates =
    [
        "/System/Library/Fonts/Apple Color Emoji.ttc",
    ];

    // Used where fontconfig is not available (Windows, macOS), registered on first need, the first that has a
    // character drawing it. On macOS the CJK fonts come before Arial Unicode, which covers CJK too but with Arial's
    // line height and its own designs, so it is left the characters no other font has.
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
        "/System/Library/Fonts/PingFang.ttc",
        "/System/Library/Fonts/Hiragino Sans GB.ttc",
        "/System/Library/Fonts/AppleSDGothicNeo.ttc",
        "/System/Library/Fonts/Supplemental/GeezaPro.ttc",
        "/System/Library/Fonts/Supplemental/Devanagari Sangam MN.ttc",
        "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
    ];

    /// <summary>Creates a shaper for one thread (the application thread).</summary>
    internal FontShaper CreateShaper() => new(this);

    /// <summary>Creates a rasterizer for one thread (the render thread).</summary>
    internal FontRasterizer CreateRasterizer() => new(this);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            for (int i = 0; i < _count; i++)
            {
                _fonts[i].File.Release();
            }

            _count = 0;
            _fontConfig?.Release();
        }
    }
}
