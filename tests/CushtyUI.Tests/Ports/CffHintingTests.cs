using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The port's CFF hinter against FreeType's: the Adobe engine's hint maps, with which FreeType's CFF driver hints
/// a glyph under FT_LOAD_TARGET_LIGHT. Every glyph of every CFF face installed at six sizes, the same outline in
/// 26.6 pixels, the same metrics fitted to whole pixels, and the port's rasteriser making the same bitmap of the
/// port's outline as FT_Render_Glyph of FreeType's.
/// </summary>
public class CffHintingTests
{
    private static readonly int[] Sizes = [9, 12, 16, 24, 48, 96];

    // A face of many glyphs, a CJK one, at fewer sizes: the six take minutes.
    private const int ManyGlyphs = 10_000;
    private static readonly int[] ManyGlyphSizes = [12, 24, 48];

    // Past 2000 pixels an em the engine's numbers can't hold a hinted glyph, and FreeType loads it unhinted.
    private static readonly int[] TooBigSizes = [1999, 2001, 2500];

    private const int LightOutline = Oracle.FreeType.LoadTargetLight | Oracle.FreeType.LoadNoBitmap;

    /// <summary>What the comparison of one face keeps from glyph to glyph, so it allocates little.</summary>
    private sealed class Scratch
    {
        public readonly OutlineRasterizer Rasterizer = new();
        public readonly FontGlyphOutline Outline = new();
        public OutlinePoint[] Points = new OutlinePoint[64];
        public int[] Ends = new int[16];
        public int Glyphs;
        public int Renderings;
    }

    /// <summary>
    /// Every glyph of every installed CFF and CFF2 face, hinted by the port and by FreeType at 9 to 96 pixels: the
    /// same points, the same box, bearings and advances, and the same bitmap.
    /// </summary>
    [Test]
    public async Task EveryInstalledCffGlyphHintsAndRendersAsFreeTypeDoes()
    {
        Oracle.Require();
        List<string> fonts = FontTableTests.InstalledCffFonts();
        if (fonts.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("CFF glyphs hinted, the port against FreeType", shown: 40);
        var scratch = new Scratch();
        int faces = 0;
        foreach (string path in fonts)
        {
            byte[] data = File.ReadAllBytes(path);
            int count = 1;
            for (int index = 0; index < count; index++)
            {
                string name = $"{Path.GetFileName(path)} face {index}";
                using Oracle.FreeType.Face? oracle = Oracle.FreeType.Open(data, index);
                FontFace? port = FontFace.Open(data, index, out _);
                if (oracle is null || port is null)
                {
                    differences.Compare($"{name} opened", port != null, oracle != null);
                    continue;
                }

                count = oracle.FaceCount;
                faces++;
                int[] sizes = oracle.GlyphCount > ManyGlyphs ? ManyGlyphSizes : Sizes;
                CompareFace(differences, scratch, name, port, oracle, sizes, render: true);
            }
        }

        Console.WriteLine(
            $"CFF hinting: {fonts.Count} files, {faces} faces, {scratch.Glyphs} glyphs, {scratch.Renderings} bitmaps");
        differences.AssertNone();
        await Assert.That(scratch.Glyphs).IsGreaterThan(0);
    }

    /// <summary>
    /// The OTTO fonts with their CFF tables damaged, hinted at two sizes: where FreeType loads a glyph the port
    /// loads the same, and refuses each FreeType refuses.
    /// </summary>
    [Test]
    public async Task DamagedCffGlyphsHintAsFreeTypeHintsThem()
    {
        Oracle.Require();
        List<(string Name, byte[] Data)> seeds = FontTableTests.CffDamageSeeds();
        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("damaged CFF glyphs hinted, the port against FreeType", shown: 40);
        var scratch = new Scratch();
        var random = new Random(43);
        int faces = 0;
        foreach ((string name, byte[] data) in seeds)
        {
            for (int copy = 0; copy < 500; copy++)
            {
                byte[] damaged = FontTableTests.DamageCff(data, random);
                string at = $"{name} damaged {copy}";
                using Oracle.FreeType.Face? oracle = Oracle.FreeType.Open(damaged);
                FontFace? port = FontFace.Open(damaged, 0, out _);
                if (oracle is null || port is null)
                {
                    differences.Compare($"{at} opened", port != null, oracle != null);
                    continue;
                }

                faces++;
                CompareFace(differences, scratch, at, port, oracle, [11, 20], render: true);
            }
        }

        Console.WriteLine($"Damaged CFF hinting: {faces} faces, {scratch.Glyphs} glyphs");
        differences.AssertNone();
        await Assert.That(faces).IsGreaterThan(300);
    }

    /// <summary>
    /// The OTTO fonts at sizes about and past the 2000 pixels an em the engine's 16.16 numbers hold hinted, where
    /// FreeType loads the glyph again unhinted and scales it: the same points and metrics, not rendered.
    /// </summary>
    [Test]
    public async Task CffGlyphsTooBigToHintLoadUnhintedAsFreeTypeLoadsThem()
    {
        Oracle.Require();
        List<(string Name, byte[] Data)> seeds = FontTableTests.CffDamageSeeds();
        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("CFF glyphs too big to hint, the port against FreeType", shown: 40);
        var scratch = new Scratch();
        foreach ((string name, byte[] data) in seeds)
        {
            using Oracle.FreeType.Face oracle = Oracle.FreeType.Open(data)!;
            FontFace port = FontFace.Open(data, 0, out _)!;
            CompareFace(differences, scratch, name, port, oracle, TooBigSizes, render: false);
        }

        Console.WriteLine($"CFF glyphs too big to hint: {scratch.Glyphs} glyphs");
        differences.AssertNone();
        await Assert.That(scratch.Glyphs).IsGreaterThan(0);
    }

    private static void CompareFace(
        Differences differences,
        Scratch scratch,
        string name,
        FontFace port,
        Oracle.FreeType.Face oracle,
        int[] sizes,
        bool render)
    {
        foreach (int size in sizes)
        {
            if (!oracle.SetPixelSize(size))
            {
                differences.Compare($"{name} at {size} px set", false, true);
                continue;
            }

            for (uint glyph = 0; glyph < oracle.GlyphCount; glyph++)
            {
                string at = $"{name} glyph {glyph} at {size} px";
                CompareGlyph(differences, scratch, at, port, oracle, glyph, render);
            }
        }
    }

    private static void CompareGlyph(
        Differences differences,
        Scratch scratch,
        string at,
        FontFace port,
        Oracle.FreeType.Face oracle,
        uint glyph,
        bool render)
    {
        scratch.Glyphs++;
        int oracleError = oracle.Load(glyph, LightOutline);
        FontGlyphOutline outline = scratch.Outline;
        FontError error = port.LoadHintedGlyph(glyph, oracle.XScale, oracle.YScale, outline);
        if ((error == FontError.None) != (oracleError == 0))
        {
            differences.Compare(
                $"{at} loaded (port {error}, FreeType 0x{oracleError:X2})", error == FontError.None, oracleError == 0);
            return;
        }

        if (error != FontError.None || !oracle.HasOutline)
        {
            differences.Same();
            return;
        }

        Oracle.FreeType.LoadedOutline loaded = oracle.CopyOutline();
        int points = outline.Points;
        int contours = outline.Contours;
        if (points != loaded.Points.Length || contours != loaded.ContourEnds.Length)
        {
            differences.Compare(
                $"{at} points and contours", (points, contours), (loaded.Points.Length, loaded.ContourEnds.Length));
            return;
        }

        if (scratch.Points.Length < points)
        {
            scratch.Points = new OutlinePoint[Math.Max(points, scratch.Points.Length * 2)];
        }

        if (scratch.Ends.Length < contours)
        {
            scratch.Ends = new int[Math.Max(contours, scratch.Ends.Length * 2)];
        }

        Span<OutlinePoint> portPoints = scratch.Points.AsSpan(0, points);
        for (int point = 0; point < points; point++)
        {
            portPoints[point] = new OutlinePoint((int)outline.X[point], (int)outline.Y[point]);
        }

        Span<int> portEnds = scratch.Ends.AsSpan(0, contours);
        for (int contour = 0; contour < contours; contour++)
        {
            portEnds[contour] = outline.ContourEnds[contour];
        }

        if (!portPoints.SequenceEqual(loaded.Points))
        {
            differences.Compare<string, OutlinePoint>($"{at} points", portPoints, loaded.Points);
            return;
        }

        if (!outline.Tags.SequenceEqual(loaded.Tags) || !portEnds.SequenceEqual(loaded.ContourEnds))
        {
            differences.Compare<string, byte>($"{at} tags", outline.Tags, loaded.Tags);
            return;
        }

        Oracle.FreeType.SlotMetrics expected = oracle.Metrics;
        var metrics = new Oracle.FreeType.SlotMetrics(
            outline.Width,
            outline.Height,
            outline.BearingX,
            outline.BearingY,
            outline.HorizontalAdvance,
            outline.LinearHorizontalAdvance,
            outline.HorizontalAdvance);
        if (metrics != expected || !render)
        {
            differences.Compare($"{at} metrics", metrics, expected);
            return;
        }

        Oracle.FreeType.Rendering rendering = oracle.Render();
        RasterError rasterError = scratch.Rasterizer.Render(
            new OutlineSpans(portPoints, outline.Tags, portEnds), loaded.Ppem, out GlyphBitmap bitmap);
        scratch.Renderings++;
        if ((rasterError == RasterError.None) != (rendering.Error == 0))
        {
            differences.Compare($"{at} rendered", rasterError.ToString(), rendering.Error.ToString());
            return;
        }

        if (rendering.Error != 0)
        {
            differences.Same();
            return;
        }

        string portShape = $"{bitmap.Width} x {bitmap.Rows} at {bitmap.Left}, {bitmap.Top}";
        string oracleShape = $"{rendering.Width} x {rendering.Rows} at {rendering.Left}, {rendering.Top}";
        if (portShape != oracleShape)
        {
            differences.Compare($"{at} bitmap", portShape, oracleShape);
            return;
        }

        differences.Compare<string, byte>($"{at} bitmap", bitmap.Pixels, rendering.Pixels);
    }
}
