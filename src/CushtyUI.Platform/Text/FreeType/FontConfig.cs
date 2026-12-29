using System.Runtime.InteropServices;

namespace CushtyUI.Text.FreeType;

/// <summary>
/// A fontconfig configuration that fallback fonts are matched in: the system's, or for a test one of its own from a
/// file. The system's is loaded once, on a thread of its own as the first library that looks for fallbacks is made,
/// so the first character no registered font has doesn't wait for fontconfig to start and match once (13 ms with its
/// caches in memory, 20 ms with no user cache). <see cref="Refresh"/> loads it again when a font directory or a
/// configuration file changed, which is how a font installed while the app runs is found.
/// </summary>
internal sealed unsafe class FontConfig
{
    private static readonly Lock SystemGate = new();
    private static FontConfig? s_system;

    private readonly Lock _gate = new();
    private readonly string? _file;
    private nint _config;
    private bool _loaded, _warming;

    private FontConfig(string? file) => _file = file;

    /// <summary>Counts the loads after the first: one more each time <see cref="Refresh"/> found a change.</summary>
    public int Generation { get; private set; }

    /// <summary>The system's configuration, shared by every library.</summary>
    public static FontConfig SystemFonts
    {
        get
        {
            lock (SystemGate)
            {
                s_system ??= new FontConfig(null);
                return s_system;
            }
        }
    }

    /// <summary>A configuration of its own, read from <paramref name="file"/> (a test's font directory).</summary>
    public static FontConfig FromFile(string file) => new(file);

    /// <summary>Loads it on a thread of its own, if nothing has yet; a match meanwhile waits for it.</summary>
    public void Warm()
    {
        lock (_gate)
        {
            if (_loaded || _warming)
            {
                return;
            }

            _warming = true;
        }

        var thread = new Thread(() =>
        {
            lock (_gate)
            {
                EnsureLoaded();
                if (_config != 0)
                {
                    // fontconfig's first match reads its caches' charsets, another 9 ms: done here too.
                    MatchIn(_config, 'a', emoji: false, color: false, out _, out _);
                }
            }
        })
        {
            IsBackground = true,
            Name = "fontconfig",
        };
        thread.Start();
    }

    /// <summary>The file of a font covering <paramref name="codepoint"/>, emoji asked for in colour or not.</summary>
    public bool Match(uint codepoint, bool emoji, bool color, out string? path, out int faceIndex)
    {
        lock (_gate)
        {
            EnsureLoaded();
            if (_config == 0)
            {
                path = null;
                faceIndex = 0;
                return false;
            }

            return MatchIn(_config, codepoint, emoji, color, out path, out faceIndex);
        }
    }

    /// <summary>
    /// The font of <paramref name="family"/> nearest the style; null where none is installed. A family without
    /// the style gives the file of the one it has.
    /// </summary>
    public FontLocation? Match(string family, bool bold, bool italic)
    {
        lock (_gate)
        {
            EnsureLoaded();
            return _config == 0 ? null : MatchFamilyIn(_config, family, bold, italic);
        }
    }

    /// <summary>
    /// Loads the configuration again if a font directory or a configuration file changed since it was loaded
    /// (fontconfig compares their times, to the second): true when it did. Nothing happens before the first load.
    /// </summary>
    public bool Refresh()
    {
        lock (_gate)
        {
            if (_config == 0 || Fc.FcConfigUptoDate(_config) != 0)
            {
                return false;
            }

            nint fresh = Load();
            if (fresh == 0)
            {
                return false;
            }

            Fc.FcConfigDestroy(_config);
            _config = fresh;
            Generation++;
            return true;
        }
    }

    /// <summary>Frees a configuration of its own; the system's is shared and kept.</summary>
    public void Release()
    {
        if (_file == null)
        {
            return;
        }

        lock (_gate)
        {
            if (_config != 0)
            {
                Fc.FcConfigDestroy(_config);
                _config = 0;
            }
        }
    }

    private void EnsureLoaded()
    {
        if (!_loaded)
        {
            _config = Load();
            _loaded = true;
        }
    }

    private nint Load()
    {
        if (_file == null)
        {
            return Fc.FcInitLoadConfigAndFonts();
        }

        nint config = Fc.FcConfigCreate();
        byte[] name = FontLibrary.NullTerminated(_file);
        fixed (byte* file = name)
        {
            if (Fc.FcConfigParseAndLoad(config, file, 1) == 0 || Fc.FcConfigBuildFonts(config) == 0)
            {
                Fc.FcConfigDestroy(config);
                return 0;
            }
        }

        return config;
    }

    private static FontLocation? MatchFamilyIn(nint config, string family, bool bold, bool italic)
    {
        // fontconfig's own numbers for the two weights and slants.
        const int Regular = 80, Bold = 200, Roman = 0, Italic = 100;
        nint pattern = Fc.FcPatternCreate();
        nint match = 0;
        try
        {
            fixed (byte* name = FontLibrary.NullTerminated(family),
                familyKey = "family\0"u8,
                weight = "weight\0"u8,
                slant = "slant\0"u8,
                file = "file\0"u8,
                index = "index\0"u8)
            {
                Fc.FcPatternAddString(pattern, familyKey, name);
                Fc.FcPatternAddInteger(pattern, weight, bold ? Bold : Regular);
                Fc.FcPatternAddInteger(pattern, slant, italic ? Italic : Roman);

                // No FcConfigSubstitute: it puts the fonts that may stand in for the family beside it, and the family
                // itself is what is asked for.
                Fc.FcDefaultSubstitute(pattern);
                int result;
                match = Fc.FcFontMatch(config, pattern, &result);
                byte* filePath;
                int faceNumber = 0;
                if (match == 0 || !IsOf(match, familyKey, family)
                    || Fc.FcPatternGetString(match, file, 0, &filePath) != Fc.ResultMatch)
                {
                    return null;
                }

                Fc.FcPatternGetInteger(match, index, 0, &faceNumber);
                return new FontLocation(Marshal.PtrToStringUTF8((nint)filePath)!, faceNumber & 0xFFFF);
            }
        }
        finally
        {
            if (match != 0)
            {
                Fc.FcPatternDestroy(match);
            }

            Fc.FcPatternDestroy(pattern);
        }
    }

    // Whether a font is of the family by one of its names: fontconfig always answers with the nearest it has.
    private static bool IsOf(nint font, byte* familyKey, string family)
    {
        byte* name;
        for (int i = 0; Fc.FcPatternGetString(font, familyKey, i, &name) == Fc.ResultMatch; i++)
        {
            if (string.Equals(Marshal.PtrToStringUTF8((nint)name), family, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchIn(
        nint config,
        uint codepoint,
        bool emoji,
        bool color,
        out string? path,
        out int faceIndex)
    {
        path = null;
        faceIndex = 0;
        nint pattern = Fc.FcPatternCreate();
        nint charset = Fc.FcCharSetCreate();
        try
        {
            fixed (byte* family = "family\0"u8,
                sans = "sans-serif\0"u8,
                emojiFamily = "emoji\0"u8,
                colorKey = "color\0"u8,
                cs = "charset\0"u8,
                file = "file\0"u8,
                index = "index\0"u8)
            {
                Fc.FcPatternAddString(pattern, family, emoji ? emojiFamily : sans);
                Fc.FcPatternAddBool(pattern, colorKey, color ? 1 : 0);
                Fc.FcCharSetAddChar(charset, codepoint);
                Fc.FcPatternAddCharSet(pattern, cs, charset);
                Fc.FcConfigSubstitute(config, pattern, Fc.MatchPattern);
                Fc.FcDefaultSubstitute(pattern);
                int result;
                nint match = Fc.FcFontMatch(config, pattern, &result);
                if (match == 0)
                {
                    return false;
                }

                try
                {
                    nint has;
                    byte* filePath;
                    int faceNumber = 0;
                    if (Fc.FcPatternGetCharSet(match, cs, 0, &has) != Fc.ResultMatch
                        || Fc.FcCharSetHasChar(has, codepoint) == 0)
                    {
                        return false;
                    }

                    if (Fc.FcPatternGetString(match, file, 0, &filePath) != Fc.ResultMatch)
                    {
                        return false;
                    }

                    Fc.FcPatternGetInteger(match, index, 0, &faceNumber);
                    path = new string((sbyte*)filePath);
                    faceIndex = faceNumber & 0xFFFF;
                    return true;
                }
                finally
                {
                    Fc.FcPatternDestroy(match);
                }
            }
        }
        finally
        {
            Fc.FcCharSetDestroy(charset);
            Fc.FcPatternDestroy(pattern);
        }
    }
}
