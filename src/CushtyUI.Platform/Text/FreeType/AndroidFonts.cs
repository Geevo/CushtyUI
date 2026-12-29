namespace CushtyUI.Text.FreeType;

/// <summary>
/// Android's own fonts, in /system/fonts. Android has no fontconfig and none of the desktop's font folders, so its
/// Roboto stands in for the UI faces an app doesn't ship, and its emoji and script fonts are the fallbacks. NativeAOT
/// on Android runs as Linux (on bionic), so these are looked for on Linux only, where a desktop has none of them.
/// </summary>
internal static class AndroidFonts
{
    private const string Folder = "/system/fonts/";
    private const string Regular = Folder + "Roboto-Regular.ttf";

    // Emoji in colour bitmaps (CBDT), the same file Android's own text draws them from.
    private const string Emoji = Folder + "NotoColorEmoji.ttf";

    // Symbols, then the scripts a UI meets most beyond Latin, Greek and Cyrillic (Roboto's own).
    private static readonly string[] Fallbacks =
    [
        Folder + "NotoSansSymbols-Regular-Subsetted.ttf",
        Folder + "NotoSansSymbols-Regular-Subsetted2.ttf",
        Folder + "NotoSansCJK-Regular.ttc",
        Folder + "NotoNaskhArabic-Regular.ttf",
        Folder + "NotoSansHebrew-Regular.ttf",
        Folder + "NotoSansDevanagari-Regular.otf",
        Folder + "NotoSansThai-Regular.ttf",
    ];

    /// <summary>
    /// The app's UI faces with Android's where it named none or its file is missing, or the app's as they are off
    /// Android. Bold is Roboto Medium, the weight Android's own buttons and titles use.
    /// </summary>
    public static UiFontFiles? Under(UiFontFiles? app)
    {
        if (!File.Exists(Regular))
        {
            return app;
        }

        app ??= new UiFontFiles();
        return app with
        {
            Regular = There(app.Regular) ?? Regular,
            Bold = There(app.Bold) ?? Folder + "Roboto-Medium.ttf",
            Italic = There(app.Italic) ?? Folder + "Roboto-Italic.ttf",
            BoldItalic = There(app.BoldItalic) ?? Folder + "Roboto-MediumItalic.ttf",
            Monospace = There(app.Monospace) ?? Folder + "DroidSansMono.ttf",
        };
    }

    // A face the app named, where its file is there: a missing one is Android's.
    private static string? There(string? path) => path != null && File.Exists(path) ? path : null;

    /// <summary>The regular file of a family Android has, "Noto Serif" say; null where it has none.</summary>
    public static string? FileOf(string family)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(Regular))
        {
            return null;
        }

        string file = Folder + family.Replace(" ", "", StringComparison.Ordinal);
        return There(file + "-Regular.ttf") ?? There(file + ".ttf");
    }

    /// <summary>Registers the emoji and script fonts that are there as fallbacks.</summary>
    public static void AddFallbacks(FontLibrary library)
    {
        if (FontLibrary.ColorBitmapsSupported && File.Exists(Emoji))
        {
            library.AddFallback(Emoji, emoji: true);
        }

        foreach (string path in Fallbacks)
        {
            if (File.Exists(path))
            {
                library.AddFallback(path);
            }
        }
    }
}
