// Compares the C# port of FreeType 2.14.3's auto-hinter (src/autofit) with FreeType itself (FreeType License;
// David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# auto-hinter (CushtyUI.Text.Fonts.AutoHinter) against FreeType's in light mode, glyph by glyph: FreeType
/// opens the font and gives both the same unscaled outlines, so what is compared is the hinting alone. Every
/// comparison is exact: each point, tag and contour end, the metrics, the advance, the linear advances and the
/// side bearing deltas.
/// </summary>
public partial class AutoHinterTests
{
    private static readonly WritingSystem[] LatinAndDummy = [WritingSystem.Latin, WritingSystem.Dummy];

    private static readonly WritingSystem[] Ported =
        [WritingSystem.Latin, WritingSystem.Dummy, WritingSystem.Cjk, WritingSystem.Indic];

    private static readonly int[] Sizes = [9, 10, 11, 12, 13, 14, 16, 18, 24, 32, 48, 96];

    private static readonly string[] TransformedFonts =
        ["NotoSans-Regular.ttf", "NotoSans-Italic.ttf", "NotoSansMono-Regular.ttf"];

    private static string FontDirectory => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Test]
    public async Task NotoSansAtSixteenPixelsIsHintedAsFreeTypeHintsIt()
    {
        Oracle.Require();
        var differences = new Differences("NotoSans-Regular at 16 px");
        Dictionary<WritingSystem, int> loaded =
            CompareFont(FontPath("NotoSans-Regular.ttf"), [16], differences, LatinAndDummy);
        Console.WriteLine(Describe(loaded));
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(0);
    }

    [Test]
    [Arguments("NotoSans-Regular.ttf")]
    [Arguments("NotoSans-Italic.ttf")]
    [Arguments("NotoSans-SemiBold.ttf")]
    [Arguments("NotoSans-SemiBoldItalic.ttf")]
    [Arguments("NotoSansHebrew.ttf")]
    [Arguments("NotoSansMono-Regular.ttf")]
    [Arguments("NotoEmoji-Regular.ttf")]
    public async Task EveryGlyphOfTheTestFontsIsHintedAsFreeTypeHintsItAtEverySize(string font)
    {
        Oracle.Require();
        await CompareEverySize(FontPath(font));
    }

    [Test]
    [Arguments("liberation-sans-fonts/LiberationSans-Regular.ttf")]
    [Arguments("liberation-serif-fonts/LiberationSerif-Italic.ttf")]
    [Arguments("google-noto-vf/NotoSansArabic[wght].ttf")]
    [Arguments("google-droid-sans-fonts/DroidSansDevanagari-Regular.ttf")]
    [Arguments("google-noto-vf/NotoSansDevanagari[wght].ttf")]
    [Arguments("google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc")]
    [Arguments("google-noto-vf/NotoSansOriya[wght].ttf")]
    [Arguments("jomolhari-fonts/Jomolhari-alpha3c-0605331.ttf")]
    public async Task EveryGlyphOfASystemFontIsHintedAsFreeTypeHintsItAtEverySize(string font)
    {
        Oracle.Require();
        string path = Path.Combine("/usr/share/fonts", font);
        if (!File.Exists(path))
        {
            Skip.Test($"{path} isn't installed");
        }

        await CompareEverySize(path);
    }

    [Test]
    [Arguments(0.25)]
    [Arguments(0.5)]
    [Arguments(0.75)]
    [Arguments(1.0 / 3)]
    public async Task AGlyphMovedBySubpixelsIsHintedAsFreeTypeHintsIt(double subpixelX)
    {
        Oracle.Require();
        long deltaX = (long)Math.Round(subpixelX * 64);
        var transform = new FontTransform(0x10000, 0, 0, 0x10000, deltaX, 0);
        await CompareTransformed(transform, $"moved {deltaX}/64 px");
    }

    [Test]
    public async Task AnObliqueGlyphIsHintedAsFreeTypeHintsIt()
    {
        Oracle.Require();

        // The slant CushtyUI gives a family without an italic: x + 0.2 y.
        var transform = new FontTransform(0x10000, 0x3333, 0, 0x10000, 0, 0);
        await CompareTransformed(transform, "oblique");
    }

    private static async Task CompareTransformed(FontTransform transform, string what)
    {
        foreach (string font in TransformedFonts)
        {
            var differences = new Differences($"{font} {what}");
            CompareFont(FontPath(font), Sizes, differences, Ported, transform);
            Console.WriteLine($"{font} {what}: {differences.Compared} loadings, {differences.Count} differ");
            differences.AssertNone();
            await Assert.That(differences.Compared).IsGreaterThan(0);
        }
    }

    private static async Task CompareEverySize(string path)
    {
        string name = Path.GetFileName(path);
        var differences = new Differences(name);
        Dictionary<WritingSystem, int> loaded = CompareFont(path, Sizes, differences, Ported);
        Console.WriteLine($"{name}: {differences.Compared} loadings, {differences.Count} differ; {Describe(loaded)}");
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(0);
    }

    private static string FontPath(string name) => Path.Combine(FontDirectory, name);

    private static string Describe(Dictionary<WritingSystem, int> loaded) =>
        string.Join(", ", loaded.Select(pair => $"{pair.Key} {pair.Value}"));

    /// <summary>
    /// Every glyph of the font at each size, hinted by both, or those of the writing systems in
    /// <paramref name="only"/>: how many glyphs of each writing system were compared.
    /// </summary>
    private static Dictionary<WritingSystem, int> CompareFont(
        string path, int[] sizes, Differences differences, WritingSystem[]? only = null,
        FontTransform? transform = null)
    {
        using Oracle.FreeTypeFace? face = Oracle.FreeTypeFace.Open(File.ReadAllBytes(path));
        if (face is null)
        {
            Assert.Fail($"FreeType can't open {path}");
            return [];
        }

        string name = Path.GetFileNameWithoutExtension(path);
        return CompareFace(face, face, name, sizes, differences, only, transform);
    }

    /// <summary>
    /// Every glyph of a face FreeType has open at each size, hinted by FreeType and by the port reading its
    /// outlines from <paramref name="source"/>: how many glyphs of each writing system were compared.
    /// </summary>
    private static Dictionary<WritingSystem, int> CompareFace(
        Oracle.FreeTypeFace face, IHintingFont source, string name, int[] sizes, Differences differences,
        WritingSystem[]? only = null, FontTransform? transform = null)
    {
        var loaded = new Dictionary<WritingSystem, int>();
        var hinter = new AutoHinter(source);
        var port = new GlyphOutline();
        var oracle = new GlyphOutline();
        FontTransform applied = transform ?? FontTransform.Identity;
        face.SetTransform(applied.Xx, applied.Xy, applied.Yx, applied.Yy, applied.DeltaX, applied.DeltaY);
        foreach (int size in sizes)
        {
            if (!face.SetPixelSize(size, out long xScale, out long yScale))
            {
                Assert.Fail($"FreeType refuses {size} px for {name}");
            }

            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                int error = face.Load(glyph, face.LightFlags, oracle, out bool outline);
                if (error == 0 && !outline)
                {
                    continue;
                }

                bool hinted = hinter.LoadGlyph(glyph, xScale, yScale, port);
                if (hinted)
                {
                    AutoHinter.Transform(
                        port, applied.Xx, applied.Xy, applied.Yx, applied.Yy, applied.DeltaX, applied.DeltaY);
                }

                WritingSystem system = hinter.WritingSystemOf(glyph);
                if (only is not null && !only.Contains(system))
                {
                    continue;
                }

                loaded[system] = loaded.GetValueOrDefault(system) + 1;
                var input = new HintedGlyph(name, size, glyph, system);
                if (error != 0 || !hinted)
                {
                    differences.Compare(input, hinted, error == 0);
                    continue;
                }

                CompareOutlines(input, port, oracle, differences);
            }
        }

        return loaded;
    }

    /// <summary>Counts one glyph, and names the first thing about it that differs.</summary>
    private static void CompareOutlines(
        HintedGlyph input, GlyphOutline port, GlyphOutline oracle, Differences differences)
    {
        if (port.PointCount != oracle.PointCount || port.ContourCount != oracle.ContourCount)
        {
            differences.Compare(input, (port.PointCount, port.ContourCount), (oracle.PointCount, oracle.ContourCount));
            return;
        }

        int points = port.PointCount;
        int contours = port.ContourCount;
        ReadOnlySpan<(string Name, long Port, long Oracle)> values =
        [
            ("advance x", port.AdvanceX, oracle.AdvanceX),
            ("advance y", port.AdvanceY, oracle.AdvanceY),
            ("lsb delta", port.LsbDelta, oracle.LsbDelta),
            ("rsb delta", port.RsbDelta, oracle.RsbDelta),
            ("linear horizontal advance", port.LinearHoriAdvance, oracle.LinearHoriAdvance),
            ("linear vertical advance", port.LinearVertAdvance, oracle.LinearVertAdvance),
            ("width", port.Metrics.Width, oracle.Metrics.Width),
            ("height", port.Metrics.Height, oracle.Metrics.Height),
            ("horizontal bearing x", port.Metrics.HoriBearingX, oracle.Metrics.HoriBearingX),
            ("horizontal bearing y", port.Metrics.HoriBearingY, oracle.Metrics.HoriBearingY),
            ("horizontal advance", port.Metrics.HoriAdvance, oracle.Metrics.HoriAdvance),
            ("vertical bearing x", port.Metrics.VertBearingX, oracle.Metrics.VertBearingX),
            ("vertical bearing y", port.Metrics.VertBearingY, oracle.Metrics.VertBearingY),
            ("vertical advance", port.Metrics.VertAdvance, oracle.Metrics.VertAdvance),
        ];
        ReadOnlySpan<long> portX = port.X.AsSpan(0, points);
        ReadOnlySpan<long> oracleX = oracle.X.AsSpan(0, points);
        ReadOnlySpan<long> portY = port.Y.AsSpan(0, points);
        ReadOnlySpan<long> oracleY = oracle.Y.AsSpan(0, points);
        if (!portX.SequenceEqual(oracleX))
        {
            differences.Compare($"{input} x", portX, oracleX);
            return;
        }

        if (!portY.SequenceEqual(oracleY))
        {
            differences.Compare($"{input} y", portY, oracleY);
            return;
        }

        ReadOnlySpan<byte> portTags = port.Tags.AsSpan(0, points);
        ReadOnlySpan<byte> oracleTags = oracle.Tags.AsSpan(0, points);
        if (!portTags.SequenceEqual(oracleTags))
        {
            differences.Compare($"{input} tags", portTags, oracleTags);
            return;
        }

        ReadOnlySpan<int> portEnds = port.ContourEnds.AsSpan(0, contours);
        ReadOnlySpan<int> oracleEnds = oracle.ContourEnds.AsSpan(0, contours);
        if (!portEnds.SequenceEqual(oracleEnds))
        {
            differences.Compare($"{input} contour ends", portEnds, oracleEnds);
            return;
        }

        foreach ((string name, long portValue, long oracleValue) in values)
        {
            if (portValue != oracleValue)
            {
                differences.Compare($"{input} {name}", portValue, oracleValue);
                return;
            }
        }

        differences.Same();
    }

    /// <summary>What FT_Set_Transform is given: a 16.16 matrix and a 26.6 delta.</summary>
    private readonly record struct FontTransform(long Xx, long Xy, long Yx, long Yy, long DeltaX, long DeltaY)
    {
        public static FontTransform Identity => new(0x10000, 0, 0, 0x10000, 0, 0);
    }

    /// <summary>One glyph loaded at one size, as a comparison's input.</summary>
    private readonly record struct HintedGlyph(string Font, int Size, uint Glyph, WritingSystem System)
    {
        public override string ToString() => $"{Font} {Size} px glyph {Glyph} ({System})";
    }
}
