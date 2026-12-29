using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>Shared pieces for headless tests: the bundled fonts and golden-image checks.</summary>
internal static class Headless
{
    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    /// <summary>
    /// The system's fonts, for a test of what an app gets from the desktop (fallbacks for scripts the UI font lacks,
    /// emoji): the test is skipped, not passed, on a machine with none.
    /// </summary>
    public static FontLibrary SystemFonts()
    {
        FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null)
        {
            Skip.Test("no system fonts found");
        }

        return fonts;
    }

    /// <summary>
    /// Skips the test when the fonts installed can't draw <paramref name="text"/>, naming what's missing.
    /// </summary>
    public static void SkipUnlessDrawn(FontLibrary fonts, string text, string needed)
    {
        using FontShaper shaper = fonts.CreateShaper();
        var glyphs = new ShapedGlyph[64];
        int count = shaper.Shape(text, FontId.Regular, 16, ref glyphs);
        for (int i = 0; i < count; i++)
        {
            if (GlyphIds.Glyph(glyphs[i].Glyph) == 0)
            {
                Skip.Test($"no {needed} installed");
            }
        }
    }

    /// <summary>
    /// Noto Sans Regular (id 0), SemiBold (id 1), Italic (2), SemiBold Italic (3) and Noto Sans Mono (4), with Noto
    /// Sans Hebrew and Noto Emoji as the only fallbacks, from the test project: goldens don't move with system fonts.
    /// </summary>
    public static FontLibrary BundledFonts()
    {
        var fonts = new FontLibrary();
        fonts.Add(Path.Combine(FontDir, "NotoSans-Regular.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-SemiBold.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-Italic.ttf"));
        fonts.Add(Path.Combine(FontDir, "NotoSans-SemiBoldItalic.ttf"));
        // Ids 4 to 7: FontId.Monospace and its bold and italics.
        fonts.AddMonospace(Path.Combine(FontDir, "NotoSansMono-Regular.ttf"));
        fonts.AddFallback(Path.Combine(FontDir, "NotoSansHebrew.ttf"));
        fonts.AddFallback(Path.Combine(FontDir, "NotoEmoji-Regular.ttf"), emoji: true); // ✔ and monochrome emoji
        fonts.DiscoverFallbacks = false;

        // Light on every system, as the goldens are one set for all of them.
        fonts.Hinting = GlyphHinting.Light;
        return fonts;
    }

    /// <summary>Noto Sans Regular and nothing else, for a test that adds its own fallback: a system's text font may
    /// have the emoji itself.</summary>
    public static FontLibrary TextFontAlone()
    {
        var fonts = new FontLibrary();
        fonts.Add(Path.Combine(FontDir, "NotoSans-Regular.ttf"));
        fonts.DiscoverFallbacks = false;
        return fonts;
    }

    // The test project's folder, written in by the build: Release builds map source paths to /_/, so CallerFilePath
    // no longer says where the goldens are.
    public static string GoldenDir() => Path.Combine(ProjectDir, "Goldens");

    internal static readonly string ProjectDir = FindProjectDir();

    private static string FindProjectDir()
    {
        foreach (var attribute in typeof(Headless).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
        {
            if (attribute is System.Reflection.AssemblyMetadataAttribute { Key: "ProjectDir", Value: { } dir })
            {
                return dir;
            }
        }

        throw new InvalidOperationException("The test assembly has no ProjectDir metadata.");
    }

    /// <summary>Where a failing comparison writes the actual and diff images.</summary>
    public static string FailureDir => Path.Combine(AppContext.BaseDirectory, "golden-failures");

    /// <summary>A golden's name at a scale: <c>grid</c> at 1, <c>grid@2x</c> at 2, <c>text@1.5x</c> at 1.5.</summary>
    public static string GoldenAt(string name, float scale) =>
        scale == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}@{scale:0.#}x");

    // An Intel UHD 620 rounds some blended pixels differently: up to 21 in a glass scene, by 3 or 4 levels of 255.
    // Windows' software driver does in 4 pixels of the icons at 2x, by 4 levels, and an AMD RX 9070 XT up to 22 in a
    // glass scene, by 3. An NVIDIA GPU and Mesa's lavapipe keep to the tolerance there, so only those three are let
    // off, and only by this much.
    private static readonly string[] RoundsDifferently = ["Intel", "AMD", "Microsoft Basic Render Driver"];
    private const int RoundedPixels = 32;
    private const int RoundedLevels = 4;

    /// <summary>
    /// Compares what the host draws with a golden, as the other overload does, letting through the few pixels some
    /// renderers round differently.
    /// </summary>
    public static ImageDiff CheckGolden(HeadlessHost host, string name, int tolerance = 2)
    {
        ImageDiff diff = CheckGolden(host.Capture(), name, tolerance, host.RendererDescription);
        lock (ReportGate)
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "golden-report.txt"),
                $"{DateTime.Now:HH:mm:ss} {name}: {host.RendererDescription}: {diff}\n");
        }

        return diff;
    }

    private static readonly Lock ReportGate = new();

    // As small as the runtime's zlib makes it: every version of a golden stays in the repository's history.
    internal static void SaveGolden(RgbaImage image, string path)
    {
        using FileStream file = File.Create(path);
        Png.Write(image, file, rows =>
        {
            var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize))
            {
                zlib.Write(rows.Span);
            }

            return compressed.ToArray();
        });
    }

    /// <summary>The difference, or a match where it's no more than the renderer's own rounding.</summary>
    internal static ImageDiff LessRounding(ImageDiff diff, string renderer)
    {
        bool rounding = RoundsDifferently.Any(name => renderer.Contains(name, StringComparison.Ordinal))
            && diff.SameSize && diff.PixelsOverTolerance <= RoundedPixels && diff.MaxDelta <= RoundedLevels;
        return rounding ? diff with { PixelsOverTolerance = 0 } : diff;
    }

    /// <summary>
    /// Compares <paramref name="actual"/> with Goldens/<paramref name="name"/>.png: at most
    /// <paramref name="tolerance"/> levels per channel, no pixel over it. CUSHTY_UPDATE_GOLDENS=1 (re)writes the
    /// golden. A missing golden is written and reported as a failure, so a new golden is always looked at.
    /// </summary>
    public static ImageDiff CheckGolden(RgbaImage actual, string name, int tolerance = 2, string renderer = "")
    {
        string path = Path.Combine(GoldenDir(), name + ".png");
        bool update = Environment.GetEnvironmentVariable("CUSHTY_UPDATE_GOLDENS") == "1";
        if (update || !File.Exists(path))
        {
            SaveGolden(actual, path);
            if (update)
            {
                return new ImageDiff(true, 0, 0, -1, -1);
            }

            throw new InvalidOperationException(
                $"Golden {name}.png did not exist; wrote it to {path}. Check it by eye and re-run.");
        }

        RgbaImage expected = Png.Load(path);
        ImageDiff diff = LessRounding(ImageDiff.Compare(expected, actual, tolerance), renderer);
        if (!diff.Within)
        {
            Directory.CreateDirectory(FailureDir);
            Png.Save(actual, Path.Combine(FailureDir, name + ".actual.png"));
            if (diff.SameSize)
            {
                var diffImage = new RgbaImage(expected.Width, expected.Height);
                ImageDiff.Compare(expected, actual, tolerance, diffImage);
                Png.Save(diffImage, Path.Combine(FailureDir, name + ".diff.png"));
            }
        }

        return diff;
    }

    /// <summary>Writes a pair of images that should have matched to <see cref="FailureDir"/>.</summary>
    public static void SaveFailure(string name, RgbaImage expected, RgbaImage actual)
    {
        Directory.CreateDirectory(FailureDir);
        Png.Save(expected, Path.Combine(FailureDir, name + ".expected.png"));
        Png.Save(actual, Path.Combine(FailureDir, name + ".actual.png"));
    }

    internal static ElementInfo TheLine(HeadlessHost host, string text)
    {
        for (int id = 0; id < 10_000; id++)
        {
            if (host.Elements.TryInspect(id, out ElementInfo info) && info.Text == text)
            {
                return info;
            }
        }

        throw new InvalidOperationException("No element holds " + text);
    }
}
