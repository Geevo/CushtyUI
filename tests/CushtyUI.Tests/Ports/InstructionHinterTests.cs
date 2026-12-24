// Compares CushtyUI's TrueType instruction interpreter with FreeType 2.14.3's (FreeType License; David Turner, Robert
// Wilhelm and Werner Lemberg) as the test oracle, glyph by glyph.

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The instruction hinter (CushtyUI.Text.Fonts.InstructionHinter) against FreeType's bytecode interpreter in its
/// default grayscale mode, every glyph of a font at each size from 9 to 20 pixels: each point and its on-curve tag,
/// each contour end, and the advance must be the same.
/// </summary>
public partial class InstructionHinterTests
{
    // FT_LOAD_NO_BITMAP and FT_LOAD_NO_AUTOHINT: the outline hinted by the font's instructions, even at a size with a
    // bitmap strike, and even in a face FreeType would otherwise auto-hint.
    private const int NativeHintingFlags = (1 << 3) | (1 << 15);

    private static readonly int[] Sizes = [9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];

    private static string FontDirectory => Path.Combine(AppContext.BaseDirectory, "Fonts");

    [Test]
    [Arguments("NotoSans-Regular.ttf")]
    [Arguments("NotoSans-Italic.ttf")]
    [Arguments("NotoSans-SemiBold.ttf")]
    [Arguments("NotoSans-SemiBoldItalic.ttf")]
    [Arguments("NotoSansHebrew.ttf")]
    [Arguments("NotoSansMono-Regular.ttf")]
    public async Task EveryGlyphOfTheTestFontsIsHintedAsFreeTypeHintsIt(string font)
    {
        Oracle.Require();
        await CompareEverySize(Path.Combine(FontDirectory, font), 0);
    }

    [Test]
    [Arguments("Inter-Regular.ttf")]
    [Arguments("Inter-SemiBold.ttf")]
    public async Task EveryGlyphOfTheGallerysFontsIsHintedAsFreeTypeHintsIt(string font)
    {
        Oracle.Require();
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "CushtyUI.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root is null)
        {
            Skip.Test("not run from inside the repository");
        }

        await CompareEverySize(Path.Combine(root, "samples", "Gallery", "Fonts", font), 0);
    }

    [Test]
    [Arguments("segoeui.ttf", 0)]
    [Arguments("segoeuib.ttf", 0)]
    [Arguments("seguisb.ttf", 0)]
    [Arguments("arial.ttf", 0)]
    [Arguments("consola.ttf", 0)]
    [Arguments("times.ttf", 0)]
    [Arguments("calibri.ttf", 0)]
    [Arguments("mingliub.ttc", 0)]
    [Arguments("tahoma.ttf", 0)]
    [Arguments("verdana.ttf", 0)]
    [Arguments("georgia.ttf", 0)]
    [Arguments("cambria.ttc", 0)]
    [Arguments("cambria.ttc", 1)]
    [Arguments("cour.ttf", 0)]
    [Arguments("lucon.ttf", 0)]
    [Arguments("segoeuisl.ttf", 0)]
    [Arguments("SegUIVar.ttf", 0)]
    [Arguments("msgothic.ttc", 0)]
    [Arguments("simsun.ttc", 0)]
    [Arguments("malgun.ttf", 0)]
    [Arguments("YuGothR.ttc", 0)]
    [Arguments("Nirmala.ttc", 0)]
    [Arguments("sylfaen.ttf", 0)]
    [Arguments("gadugi.ttf", 0)]
    [Arguments("webdings.ttf", 0)]
    [Arguments("LeelawUI.ttf", 0)]
    [Arguments("ebrima.ttf", 0)]
    [Arguments("micross.ttf", 0)]
    [Arguments("mmrtext.ttf", 0)]
    [Arguments("javatext.ttf", 0)]
    [Arguments("himalaya.ttf", 0)]
    [Arguments("msyi.ttf", 0)]
    [Arguments("mvboli.ttf", 0)]
    [Arguments("ntailu.ttf", 0)]
    [Arguments("phagspa.ttf", 0)]
    [Arguments("taile.ttf", 0)]
    public async Task EveryGlyphOfAWindowsFontIsHintedAsFreeTypeHintsIt(string font, int index)
    {
        Oracle.Require();
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), font);
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            Skip.Test($"{path} isn't installed");
        }

        await CompareEverySize(path, index);
    }

    [Test]
    public async Task TheInstructionsMoveMostGlyphsAwayFromTheirScaledOutline()
    {
        Oracle.Require();
        string path = Path.Combine(FontDirectory, "NotoSans-Regular.ttf");
        byte[] data = File.ReadAllBytes(path);
        using Oracle.FreeTypeFace? oracle = Oracle.FreeTypeFace.Open(data);
        FontFace face = FontFace.Open(data, 0, out _)!;
        InstructionHinter hinter = InstructionHinter.Create(face)!;
        oracle!.SetPixelSize(12, out _, out _);
        hinter.SetSize(12 * 64);
        var hinted = new GlyphOutline();
        var unhinted = new GlyphOutline();
        int moved = 0;
        int glyphs = 0;
        for (uint glyph = 1; glyph < 200; glyph++)
        {
            const int NoHinting = 1 << 1;
            if (!hinter.LoadGlyph(glyph, hinted) || oracle.Load(glyph, NoHinting, unhinted, out _) != 0
                || hinted.PointCount == 0)
            {
                continue;
            }

            glyphs++;
            for (int point = 0; point < hinted.PointCount; point++)
            {
                if (hinted.Y[point] != unhinted.Y[point])
                {
                    moved++;
                    break;
                }
            }
        }

        // Hinting fits most glyphs' stems and heights to the pixel grid along y.
        await Assert.That(moved).IsGreaterThan(glyphs * 3 / 4);
    }

    [Test]
    [NotInParallel]
    public async Task RenderingByInstructionsAllocatesNothingOnceWarm()
    {
        string path = OperatingSystem.IsWindows() && File.Exists(@"C:\Windows\Fonts\arial.ttf")
            ? @"C:\Windows\Fonts\arial.ttf"
            : Path.Combine(FontDirectory, "NotoSans-Regular.ttf");
        FontFace face = FontFace.Open(File.ReadAllBytes(path), 0, out _)!;
        var renderer = new FontGlyphRenderer(face, GlyphHinting.Instructions);
        var rasterizer = new OutlineRasterizer();
        int glyphs = Math.Min(face.GlyphCount, 400);

        // Every glyph once at both sizes first: the buffers grow to the largest then.
        RenderEveryGlyph(renderer, rasterizer, glyphs, 11);
        RenderEveryGlyph(renderer, rasterizer, glyphs, 24);

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int rendered = 0;
        for (int round = 0; round < 3; round++)
        {
            rendered += RenderEveryGlyph(renderer, rasterizer, glyphs, 11);
            rendered += RenderEveryGlyph(renderer, rasterizer, glyphs, 24);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{rendered} glyphs rendered by {Path.GetFileName(path)}'s instructions, {allocated} B");
        await Assert.That(rendered).IsGreaterThan(0);
        await Allocations.AssertNone(allocated);
    }

    private static int RenderEveryGlyph(FontGlyphRenderer renderer, OutlineRasterizer rasterizer, int glyphs, int size)
    {
        int rendered = 0;
        for (uint glyph = 0; glyph < glyphs; glyph++)
        {
            rendered += renderer.TryRender(glyph, size, 0, 0, rasterizer, out _) ? 1 : 0;
        }

        return rendered;
    }

    private static async Task CompareEverySize(string path, int index)
    {
        Agreement agreement = Compare(path, index, Sizes);
        Console.WriteLine(agreement.Describe());
        await Assert.That(agreement.Compared).IsGreaterThan(0);
        await Assert.That(agreement.Differing).IsEqualTo(0).Because(agreement.Describe());
    }

    /// <summary>Every glyph of the face at each size, hinted by both.</summary>
    internal static Agreement Compare(string path, int index, int[] sizes)
    {
        byte[] data = File.ReadAllBytes(path);
        using Oracle.FreeTypeFace? oracle = Oracle.FreeTypeFace.Open(data, index);
        FontFace? face = FontFace.Open(data, index, out FontError error);
        if (oracle is null || face is null)
        {
            throw new InvalidOperationException($"{path} can't be opened: {error}");
        }

        InstructionHinter hinter = InstructionHinter.Create(face)
            ?? throw new InvalidOperationException($"{path} has no instructions to run");
        var agreement = new Agreement(Path.GetFileName(path));
        var expected = new GlyphOutline();
        var actual = new GlyphOutline();
        foreach (int size in sizes)
        {
            if (!oracle.SetPixelSize(size, out _, out _))
            {
                continue;
            }

            bool ready = hinter.SetSize(size * 64L);
            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                int refused = oracle.Load(glyph, NativeHintingFlags, expected, out bool outline);
                if (refused != 0 || !outline)
                {
                    agreement.OracleRefused++;
                    continue;
                }

                bool loaded = ready && hinter.LoadGlyph(glyph, actual);
                agreement.Add(size, glyph, loaded ? actual : null, expected);
            }
        }

        return agreement;
    }

    /// <summary>How closely the hinter's outlines match the oracle's, and the worst of where they don't.</summary>
    internal sealed class Agreement(string font)
    {
        private readonly List<string> _examples = [];

        public int Compared { get; private set; }

        public int Differing { get; private set; }

        public int OracleRefused { get; set; }

        public long WorstDistance { get; private set; }

        public int Unloaded { get; private set; }

        public void Add(int size, uint glyph, GlyphOutline? actual, GlyphOutline expected)
        {
            Compared++;
            string? difference = actual is null ? "not loaded" : Difference(actual, expected, out long distance);
            if (difference is null)
            {
                return;
            }

            Differing++;
            if (actual is null)
            {
                Unloaded++;
            }

            if (_examples.Count < 12)
            {
                _examples.Add($"glyph {glyph} at {size} px: {difference}");
            }
        }

        public string Describe()
        {
            double share = Compared == 0 ? 0 : 100.0 * (Compared - Differing) / Compared;
            string head = $"{font}: {Compared - Differing}/{Compared} glyph-sizes exact ({share:F2}%), "
                + $"{Unloaded} not loaded, worst {WorstDistance}/64 px, {OracleRefused} refused by the oracle";
            string examples = string.Join(Environment.NewLine, _examples);
            return _examples.Count == 0 ? head : head + Environment.NewLine + examples;
        }

        private string? Difference(GlyphOutline actual, GlyphOutline expected, out long distance)
        {
            distance = 0;
            if (actual.PointCount != expected.PointCount || actual.ContourCount != expected.ContourCount)
            {
                return $"{actual.PointCount} points in {actual.ContourCount} contours, expected "
                    + $"{expected.PointCount} in {expected.ContourCount}";
            }

            string? first = null;
            for (int point = 0; point < actual.PointCount; point++)
            {
                long dx = Math.Abs(actual.X[point] - expected.X[point]);
                long dy = Math.Abs(actual.Y[point] - expected.Y[point]);
                long far = Math.Max(dx, dy);
                if (far > distance)
                {
                    distance = far;
                }

                if (far != 0 && first is null)
                {
                    first = $"point {point} at ({actual.X[point]}, {actual.Y[point]}), expected "
                        + $"({expected.X[point]}, {expected.Y[point]})";
                }

                if ((actual.Tags[point] & 1) != (expected.Tags[point] & 1) && first is null)
                {
                    first = $"point {point} on curve {actual.Tags[point] & 1}, expected {expected.Tags[point] & 1}";
                }
            }

            for (int contour = 0; contour < actual.ContourCount; contour++)
            {
                if (actual.ContourEnds[contour] != expected.ContourEnds[contour] && first is null)
                {
                    first = $"contour {contour} ends at {actual.ContourEnds[contour]}";
                }
            }

            // FT_Load_Glyph rounds a hinted advance to the pixel.
            long advance = expected.Metrics.HoriAdvance;
            long rounded = (actual.AdvanceX + 32) & -64;
            if (first is null && rounded != advance)
            {
                first = $"advance {rounded}, expected {advance}";
            }

            WorstDistance = Math.Max(WorstDistance, distance);
            return first;
        }
    }
}
