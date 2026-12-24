using System.Diagnostics;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# scan converter (CushtyUI.Text.Fonts' OutlineRasterizer) against FreeType's smooth renderer, the library it
/// takes the place of: the same outline given to both must come back as the same bitmap, byte for byte.
/// </summary>
public class OutlineRasterizerTests
{
    private static readonly int[] Sizes = [9, 12, 16, 24, 48, 96];

    // The sizes the subpixel offsets and the slant are tried at: a small one, a middle one and a big one.
    private static readonly int[] OffsetSizes = [12, 24, 48];

    private const int Light = Oracle.FreeType.LoadTargetLight;
    private const int Unhinted = Oracle.FreeType.LoadNoHinting;
    private const int NoBitmap = Oracle.FreeType.LoadNoBitmap;

    // FT_Matrix of the slant CushtyUI gives synthetic italics: 0x3333 / 0x10000 of the height.
    private const long Upright = 0x10000;
    private const long Slant = 0x3333;

    private readonly record struct Variant(string Name, long Slant, long OffsetX);

    private static readonly Variant[] Plain = [new("plain", 0, 0)];

    private static readonly Variant[] Shifted =
    [
        new("x+0.25", 0, 16),
        new("x+0.5", 0, 32),
        new("x+0.75", 0, 48),
        new("oblique", Slant, 0),
        new("oblique x+0.5", Slant, 32),
    ];

    private static string FontFile(string name)
    {
        return Path.Combine(AppContext.BaseDirectory, "Fonts", name);
    }

    // A CFF font of the system's, the one outline format the bundled fonts don't have, or the first OTTO font
    // installed; none is a skip.
    private static string? SystemCffFont()
    {
        string[] candidates =
        [
            "/usr/share/fonts/abattis-cantarell-fonts/Cantarell-Regular.otf",
            "/usr/share/fonts/aajohan-comfortaa-fonts/Comfortaa-Regular.otf",
            "/usr/share/fonts/urw-base35/NimbusRoman-Regular.otf",
            "/usr/share/fonts/stix-fonts/STIXTwoText-Regular.otf",
        ];
        return candidates.FirstOrDefault(File.Exists) ?? FontTableTests.InstalledCffFonts().FirstOrDefault();
    }

    private static Oracle.FreeType.Face OpenOrThrow(string path)
    {
        return Oracle.FreeType.Open(path) ?? throw new InvalidOperationException($"FreeType can't open {path}");
    }

    private static OutlineSpans Outline(Oracle.FreeType.LoadedOutline loaded)
    {
        return new OutlineSpans(
            loaded.Points,
            loaded.Tags,
            loaded.ContourEnds,
            evenOddFill: (loaded.Flags & Oracle.FreeType.OutlineEvenOddFill) != 0,
            overlap: (loaded.Flags & Oracle.FreeType.OutlineOverlap) != 0);
    }

    // The port's rendering and FreeType's, compared as one: whether both made a bitmap, then where it lies and its
    // size, then every byte. Each call is one rendering compared.
    private static void CompareRendering(
        Differences differences,
        string input,
        OutlineRasterizer rasterizer,
        in OutlineSpans outline,
        int ppem,
        Oracle.FreeType.Rendering expected)
    {
        RasterError error = rasterizer.Render(outline, ppem, out GlyphBitmap bitmap);
        bool portMade = error == RasterError.None;
        bool oracleMade = expected.Error == 0;
        if (portMade != oracleMade)
        {
            differences.Compare(
                input,
                portMade ? "a bitmap" : $"the error {error}",
                oracleMade ? "a bitmap" : $"the error {expected.Error}");
            return;
        }

        if (!portMade)
        {
            differences.Same();
            return;
        }

        string portShape = $"{bitmap.Width} x {bitmap.Rows} at {bitmap.Left}, {bitmap.Top}";
        string oracleShape = $"{expected.Width} x {expected.Rows} at {expected.Left}, {expected.Top}";
        if (portShape != oracleShape)
        {
            differences.Compare(input, portShape, oracleShape);
            return;
        }

        differences.Compare<string, byte>(input, bitmap.Pixels, expected.Pixels);
    }

    // Every glyph of a font, at each size, hinted as CushtyUI loads them and not at all, plain and then with the
    // subpixel offsets and the slant. Returns how many renderings were compared.
    private static int CompareFont(string path, string label)
    {
        using Oracle.FreeType.Face face = OpenOrThrow(path);
        var rasterizer = new OutlineRasterizer();
        var differences = new Differences($"{label}, the port against FreeType", shown: 20);
        int glyphCount = face.GlyphCount;
        int[] modes = [Light | NoBitmap, Unhinted | NoBitmap];
        foreach (int size in Sizes)
        {
            face.SetPixelSize(size);
            bool offsetSize = OffsetSizes.Contains(size);
            foreach (Variant variant in offsetSize ? [.. Plain, .. Shifted] : Plain)
            {
                face.SetTransform(Upright, variant.Slant, 0, Upright, variant.OffsetX, 0);
                foreach (int mode in modes)
                {
                    for (uint glyph = 0; glyph < glyphCount; glyph++)
                    {
                        if (face.Load(glyph, mode) != 0 || !face.HasOutline)
                        {
                            continue;
                        }

                        Oracle.FreeType.LoadedOutline loaded = face.CopyOutline();
                        Oracle.FreeType.Rendering expected = face.Render();
                        string input = $"{label} glyph {glyph} at {size} px, {variant.Name}, "
                            + $"{((mode & Unhinted) != 0 ? "unhinted" : "light")}";
                        OutlineSpans outline = Outline(loaded);
                        CompareRendering(differences, input, rasterizer, outline, loaded.Ppem, expected);
                    }
                }
            }
        }

        face.ClearTransform();
        Console.WriteLine($"{label}: {differences.Compared:N0} renderings compared, {differences.Count} differ");
        differences.AssertNone();
        return differences.Compared;
    }

    /// <summary>
    /// Every glyph of the bundled Noto fonts at six sizes, loaded hinted (FT_LOAD_TARGET_LIGHT) and not at all,
    /// FreeType's outline copied out, rasterised by the port and rendered by FT_Render_Glyph: the same size, the
    /// same place and every byte. At three of the sizes also with the subpixel offsets and the slant.
    /// </summary>
    [Test]
    [Arguments("NotoSans-Regular.ttf")]
    [Arguments("NotoSans-SemiBoldItalic.ttf")]
    [Arguments("NotoSansMono-Regular.ttf")]
    [Arguments("NotoSansHebrew.ttf")]
    public async Task EveryGlyphOfABundledFontRendersAsFreeTypeRendersIt(string font)
    {
        Oracle.Require();

        int compared = CompareFont(FontFile(font), font);

        await Assert.That(compared).IsGreaterThan(5_000);
    }

    /// <summary>The same over a system font of CFF outlines (cubic curves); skipped where there is none.</summary>
    [Test]
    public async Task EveryGlyphOfASystemCffFontRendersAsFreeTypeRendersIt()
    {
        Oracle.Require();
        string? path = SystemCffFont();
        if (path is null)
        {
            Skip.Test("no CFF .otf font in the system's font folders");
        }

        int compared = CompareFont(path, Path.GetFileName(path));

        await Assert.That(compared).IsGreaterThan(1_000);
    }

    // The shapes the hand-made tests give both sides. Coordinates are 26.6: 64 to a pixel.
    private sealed record Shape(
        string Name, OutlinePoint[] Points, byte[] Tags, int[] Ends, int Flags = 0, int Ppem = 100);

    private const byte Conic = OutlineTag.Conic;
    private const byte On = OutlineTag.OnCurve;
    private const byte Cubic = OutlineTag.Cubic;

    private static OutlinePoint At(int x, int y)
    {
        return new OutlinePoint(x * 64, y * 64);
    }

    private static Shape Polygon(string name, int flags, params (int X, int Y)[][] contours)
    {
        var points = new List<OutlinePoint>();
        var ends = new List<int>();
        foreach ((int X, int Y)[] contour in contours)
        {
            foreach ((int x, int y) in contour)
            {
                points.Add(At(x, y));
            }

            ends.Add(points.Count - 1);
        }

        return new Shape(name, [.. points], [.. points.Select(_ => On)], [.. ends], flags);
    }

    private static Shape Circle(string name, int radius, int centreX, int centreY, bool clockwise, int flags = 0)
    {
        // Eight points of a circle on its axes and diagonals' control points, as conics: off-curve points on a
        // square round it, on-curve ones between.
        var points = new List<OutlinePoint>();
        var tags = new List<byte>();
        int[,] square = { { 1, 0 }, { 1, 1 }, { 0, 1 }, { -1, 1 }, { -1, 0 }, { -1, -1 }, { 0, -1 }, { 1, -1 } };
        for (int step = 0; step < 8; step++)
        {
            int at = clockwise ? 7 - step : step;
            bool control = (at & 1) != 0;
            points.Add(At(centreX + (square[at, 0] * radius), centreY + (square[at, 1] * radius)));
            tags.Add(control ? Conic : On);
        }

        return new Shape(name, [.. points], [.. tags], [points.Count - 1], flags, radius * 4);
    }

    private static IEnumerable<Shape> HandMadeShapes()
    {
        const int EvenOdd = Oracle.FreeType.OutlineEvenOddFill;
        const int Overlap = Oracle.FreeType.OutlineOverlap;
        (int, int)[] outer = [(5, 5), (5, 60), (60, 60), (60, 5)];
        (int, int)[] innerSameWay = [(20, 20), (20, 45), (45, 45), (45, 20)];
        (int, int)[] innerOtherWay = [(20, 20), (45, 20), (45, 45), (20, 45)];
        (int, int)[] square = [(30, 30), (30, 90), (90, 90), (90, 30)];
        (int, int)[] star = [(30, 5), (50, 60), (5, 25), (55, 25), (10, 60)];
        (int, int)[] bowtie = [(5, 5), (60, 60), (60, 5), (5, 60)];

        yield return Polygon("square", 0, outer);
        yield return Polygon("square, even-odd", EvenOdd, outer);
        yield return Polygon("nested squares the same way, non-zero (no hole)", 0, outer, innerSameWay);
        yield return Polygon("nested squares the same way, even-odd (a hole)", EvenOdd, outer, innerSameWay);
        yield return Polygon("nested squares the other way, non-zero (a hole)", 0, outer, innerOtherWay);
        yield return Polygon("nested squares the other way, even-odd (a hole)", EvenOdd, outer, innerOtherWay);
        yield return Polygon("pentagram, non-zero", 0, star);
        yield return Polygon("pentagram, even-odd", EvenOdd, star);
        yield return Polygon("pentagram, overlap", Overlap, star);
        yield return Polygon("bowtie, non-zero", 0, bowtie);
        yield return Polygon("bowtie, even-odd, overlap", EvenOdd | Overlap, bowtie);
        yield return Polygon("overlapping squares, overlap flag", Overlap, outer, square);
        yield return Polygon("overlapping squares, no flag", 0, outer, square);

        // Off-curve points alone: the contour starts at the middle of two of them.
        yield return new Shape(
            "a contour of off-curve points only",
            [At(5, 5), At(5, 60), At(60, 60), At(60, 5)],
            [Conic, Conic, Conic, Conic],
            [3]);
        yield return new Shape(
            "a contour starting on an off-curve point",
            [At(5, 40), At(5, 60), At(40, 60), At(60, 5), At(30, 2)],
            [Conic, On, Conic, On, Conic],
            [4]);
        yield return new Shape(
            "a contour starting on an off-curve point and ending on an on-curve one",
            [At(5, 40), At(5, 60), At(40, 60), At(60, 5)],
            [Conic, Conic, Conic, On],
            [3]);
        yield return new Shape(
            "a cubic contour",
            [At(5, 5), At(5, 60), At(30, 80), At(60, 60), At(80, 5), At(40, 20)],
            [On, Cubic, Cubic, On, Cubic, Cubic],
            [5]);
        yield return new Shape(
            "a cubic contour starting on a control point",
            [At(5, 60), At(30, 80), At(60, 60), At(80, 5), At(40, 20), At(5, 5)],
            [Cubic, Cubic, On, Cubic, Cubic, On],
            [5]);
        yield return Circle("circle, anticlockwise", 40, 50, 50, clockwise: false);
        yield return Circle("circle, clockwise", 40, 50, 50, clockwise: true);
        yield return Circle("circle, even-odd", 40, 50, 50, clockwise: false, EvenOdd);

        // Degenerate and empty.
        yield return new Shape("no points and no contours", [], [], []);
        yield return new Shape("one point", [At(7, 7)], [On], [0]);
        yield return new Shape("two points", [At(7, 7), At(20, 30)], [On, On], [1]);
        yield return new Shape("all on one line", [At(7, 7), At(20, 20), At(40, 40)], [On, On, On], [2]);
        yield return new Shape(
            "the same point six times",
            [.. Enumerable.Repeat(At(9, 9), 6)],
            [.. Enumerable.Repeat(On, 6)],
            [5]);
        yield return new Shape(
            "a contour of one point between two triangles",
            [At(5, 5), At(40, 5), At(5, 40), At(20, 20), At(50, 50), At(80, 50), At(50, 80)],
            [On, On, On, On, On, On, On],
            [2, 3, 6]);
        yield return new Shape("a conic of one control point alone", [At(3, 3), At(30, 60)], [On, Conic], [1]);
        yield return new Shape("a flat sliver", [At(5, 5), At(60, 5), At(60, 6)], [On, On, On], [2]);
        yield return new Shape(
            "a thin sliver under a pixel wide",
            [new OutlinePoint(0, 0), new OutlinePoint(64 * 50, 3), new OutlinePoint(64 * 50, 0)],
            [On, On, On],
            [2]);

        // Outlines FreeType turns down.
        yield return new Shape("a lone cubic control point", [At(3, 3), At(30, 60), At(60, 3)], [On, Cubic, On], [2]);
        yield return new Shape(
            "a cubic pair then an on point missing",
            [At(3, 3), At(30, 60), At(40, 60)],
            [On, Cubic, Cubic],
            [2]);
        yield return new Shape("a tag of 3", [At(3, 3), At(30, 60), At(60, 3)], [On, 3, On], [2]);
        yield return new Shape(
            "contours not covering the points", [At(3, 3), At(30, 60), At(60, 3)], [On, On, On], [1]);
        yield return new Shape(
            "contour ends going backwards",
            [At(3, 3), At(30, 60), At(60, 3), At(60, 60)],
            [On, On, On, On],
            [2, 1, 3]);
        yield return new Shape("a contour end past the points", [At(3, 3), At(30, 60), At(60, 3)], [On, On, On], [5]);
    }

    /// <summary>
    /// A contour that ends before it starts is turned down, not read out of bounds. FreeType is not asked: its own
    /// renderer crashes the process on a negative contour end handed to FT_Render_Glyph, so this one is the port's
    /// alone.
    /// </summary>
    [Test]
    public async Task ContourEndsOutOfRangeAreRefused()
    {
        var rasterizer = new OutlineRasterizer();
        OutlinePoint[] points = [At(3, 3), At(30, 60), At(60, 3)];
        byte[] tags = [On, On, On];
        int[][] badEnds = [[-1, 2], [2, 1, 2], [-5], [1, 0], [int.MaxValue], [int.MinValue, 2]];
        foreach (int[] ends in badEnds)
        {
            RasterError error = rasterizer.Render(new OutlineSpans(points, tags, ends), 100, out _);

            await Assert.That(error).IsNotEqualTo(RasterError.None);
        }
    }

    /// <summary>
    /// An outline turned down after some of it has been drawn, or one cut off by its bitmap, leaves nothing of itself
    /// in the glyphs rendered after it, of other widths, which a new rasteriser renders the same.
    /// </summary>
    [Test]
    public async Task ARenderingLeavesNothingForTheNext()
    {
        var used = new OutlineRasterizer();
        OutlinePoint[] slopes = [At(0, 0), At(70, 90), At(90, 10), At(5, 5), At(20, 80), At(60, 40)];
        byte[] refused = [On, On, On, On, Cubic, On];
        byte[] lines = [On, On, On, On, On, On];
        int[] ends = [2, 5];
        for (int size = 3; size < 70; size++)
        {
            RasterError error = used.Render(new OutlineSpans(slopes, refused, ends), 100, out _);
            await Assert.That(error).IsEqualTo(RasterError.InvalidOutline);
            OutlinePoint[] triangle = [At(0, 0), At(size / 2, size), At(size, 0)];
            byte[] fresh = Pixels(new OutlineRasterizer(), triangle);
            byte[] afterRefused = Pixels(used, triangle);
            used.RenderInto(new OutlineSpans(slopes, lines, ends), size, size, new byte[size * size], size);
            byte[] afterCutOff = Pixels(used, triangle);

            await Assert.That(afterRefused.AsSpan().SequenceEqual(fresh)).IsTrue();
            await Assert.That(afterCutOff.AsSpan().SequenceEqual(fresh)).IsTrue();
        }
    }

    private static byte[] Pixels(OutlineRasterizer rasterizer, OutlinePoint[] triangle)
    {
        rasterizer.Render(new OutlineSpans(triangle, [On, On, On], [2]), 100, out GlyphBitmap bitmap);
        return bitmap.Pixels.ToArray();
    }

    private static Oracle.FreeType.Face OpenForShapes()
    {
        Oracle.FreeType.Face face = OpenOrThrow(FontFile("NotoSans-Regular.ttf"));
        face.SetPixelSize(100);
        uint glyph = 0;
        while (glyph < face.GlyphCount && (face.Load(glyph, Unhinted | NoBitmap) != 0 || !face.HasOutline))
        {
            glyph++;
        }

        return face;
    }

    // One outline given to the slot (FT_Render_Glyph, so its box and size and the overlap rendering) and to the
    // port's Render, then to FT_Outline_Get_Bitmap and the port's RenderInto over a bitmap of a few sizes.
    private static void CompareShape(
        Differences differences, Oracle.FreeType.Face face, OutlineRasterizer rasterizer, Shape shape)
    {
        face.SetPixelSize(shape.Ppem);
        Oracle.FreeType.Rendering expected = face.RenderOutline(shape.Points, shape.Tags, shape.Ends, shape.Flags);
        var outline = new OutlineSpans(
            shape.Points,
            shape.Tags,
            shape.Ends,
            (shape.Flags & Oracle.FreeType.OutlineEvenOddFill) != 0,
            (shape.Flags & Oracle.FreeType.OutlineOverlap) != 0);
        CompareRendering(differences, $"{shape.Name} rendered", rasterizer, outline, face.Ppem, expected);

        (int, int, int)[] targets = [(64, 64, 64), (100, 100, 104), (17, 23, 17), (130, 90, 130), (1, 1, 1)];
        foreach ((int width, int rows, int pitch) in targets)
        {
            CompareInto(differences, face, rasterizer, shape, outline, width, rows, pitch);
        }
    }

    private static void CompareInto(
        Differences differences,
        Oracle.FreeType.Face face,
        OutlineRasterizer rasterizer,
        Shape shape,
        in OutlineSpans outline,
        int width,
        int rows,
        int pitch)
    {
        const byte Filler = 0xA5;
        (int oracleError, byte[] oracleBytes) = face.GetBitmap(
            shape.Points, shape.Tags, shape.Ends, shape.Flags, width, rows, pitch, Filler);
        var portBytes = new byte[oracleBytes.Length];
        Array.Fill(portBytes, Filler);
        RasterError error = rasterizer.RenderInto(outline, width, rows, portBytes, pitch);
        string input = $"{shape.Name} into {width} x {rows} (pitch {pitch})";
        if ((error == RasterError.None) != (oracleError == 0))
        {
            differences.Compare(input, error.ToString(), $"error {oracleError}");
            return;
        }

        differences.Compare<string, byte>(input, portBytes, oracleBytes);
    }

    /// <summary>
    /// Outlines made here: even-odd and non-zero fills, self-intersection, a contour of off-curve points only,
    /// cubic curves, degenerate and empty contours, and ones FreeType turns down, rendered through the glyph slot
    /// and through FT_Outline_Get_Bitmap into bitmaps of several sizes (the outline cut off by them).
    /// </summary>
    [Test]
    public async Task HandMadeOutlinesRenderAsFreeTypeRendersThem()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenForShapes();
        var rasterizer = new OutlineRasterizer();
        var differences = new Differences("hand-made outlines, the port against FreeType", shown: 20);

        foreach (Shape shape in HandMadeShapes())
        {
            CompareShape(differences, face, rasterizer, shape);
        }

        Console.WriteLine($"hand-made: {differences.Compared} renderings compared");
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(200);
    }

    // A polygon of many edges: a spiky star of the given radius, whose cells overflow the pool unless the glyph is
    // cut into bands and halves.
    private static Shape Spikes(string name, int points, int radius, int flags = 0)
    {
        var list = new List<OutlinePoint>();
        for (int point = 0; point < points; point++)
        {
            double angle = point * 2 * Math.PI / points;
            double reach = (point & 1) == 0 ? radius : radius * 0.45;
            list.Add(At((int)(radius + (reach * Math.Cos(angle))), (int)(radius + (reach * Math.Sin(angle)))));
        }

        return new Shape(name, [.. list], [.. list.Select(_ => On)], [list.Count - 1], flags, radius * 4);
    }

    // A comb of vertical edges 400 pixels high at most, each from where the last one's top or bottom left off, up or
    // down to a height of its own: whole pixels and parts of one, over several bands or inside one. The tops are level
    // or slope, so a sloped line goes on from where a vertical one stopped, and some edges are left of the origin.
    private static Shape Comb(string name, int edges, int flags = 0)
    {
        const int Highest = 400 * 64;
        var random = new Random(edges);
        var list = new List<OutlinePoint> { new(-1300, -700) };
        int x = -1300;
        for (int edge = 0; edge < edges; edge++)
        {
            int end = random.Next(-700, Highest);
            if (edge % 3 == 0)
            {
                end &= ~63;
            }

            list.Add(new(x, end));
            x += random.Next(1, 300);
            list.Add(new(x, edge % 2 == 0 ? end : random.Next(-700, Highest)));
        }

        list.Add(new(x, -700));
        return new Shape(name, [.. list], [.. list.Select(_ => On)], [list.Count - 1], flags, 1000);
    }

    /// <summary>
    /// A very large glyph, of more pixels than a band has cells, which is cut into bands: the same bitmap as
    /// FreeType's, as is a dense one in a few rows.
    /// </summary>
    [Test]
    public async Task VeryLargeOutlinesAreCutIntoBandsAsFreeTypeCutsThem()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenForShapes();
        var rasterizer = new OutlineRasterizer();
        var differences = new Differences("large outlines, the port against FreeType", shown: 20);

        (int, int)[] wideBar = [(0, 0), (0, 3), (2900, 3), (2900, 0)];
        (int, int)[] tallBar = [(0, 0), (0, 2900), (3, 2900), (3, 0)];
        Shape[] shapes =
        [
            Circle("a circle of 400 px", 400, 400, 400, clockwise: false),
            Circle("a circle of 1500 px", 1500, 1500, 1500, clockwise: true),
            Spikes("200 spikes of 300 px", 200, 300),
            Spikes("2000 spikes of 500 px", 2000, 500),
            Spikes("2001 spikes of 700 px, even-odd", 2001, 700, Oracle.FreeType.OutlineEvenOddFill),
            Spikes("1000 spikes of 90 px, overlap", 1000, 90, Oracle.FreeType.OutlineOverlap),
            Spikes("4000 spikes of 200 px", 4000, 200),
            Comb("a comb of 200 vertical edges", 200),
            Comb("a comb of 301 vertical edges, even-odd", 301, Oracle.FreeType.OutlineEvenOddFill),
            Comb("a comb of 60 vertical edges, overlap", 60, Oracle.FreeType.OutlineOverlap),
            Polygon("a wide flat bar", 0, wideBar),
            Polygon("a tall thin bar", 0, tallBar),
        ];
        foreach (Shape shape in shapes)
        {
            CompareShape(differences, face, rasterizer, shape);
        }

        Console.WriteLine($"large: {differences.Compared} renderings compared");
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(40);
    }

    /// <summary>
    /// Coordinates far outside the bitmap, and ones at the edge of what FreeType accepts (a coordinate beyond
    /// 0x1000000 it turns down), given to FT_Outline_Get_Bitmap.
    /// </summary>
    [Test]
    public async Task CoordinatesFarOutsideTheBitmapRenderAsFreeTypeRendersThem()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenForShapes();
        var rasterizer = new OutlineRasterizer();
        var differences = new Differences("far coordinates, the port against FreeType", shown: 20);

        const int Edge = 0x1000000;
        int[] values =
        [
            0, 1, 63, 64, 640, 100_000, 5_000_000, Edge - 1, Edge, Edge + 1, -Edge, -Edge - 1,
            int.MaxValue, int.MinValue,
        ];
        // FreeType's rasteriser works in C's long, 32 bits on Windows, where a corner millions of units out
        // overflows it and FT_Outline_Get_Bitmap never returns (5,000,000 on a 32 by 32 bitmap): there FreeType is
        // asked only what it can answer, and the far values are compared on Linux.
        const int WindowsReach = 100_000;
        foreach (int far in values)
        {
            if (OperatingSystem.IsWindows() && Math.Abs((long)far) > WindowsReach)
            {
                continue;
            }

            Shape[] shapes =
            [
                new($"a triangle with a corner at x {far}", [new(0, 0), new(far, 640), new(640, 0)], [On, On, On], [2]),
                new($"a triangle with a corner at y {far}", [new(0, 0), new(640, far), new(640, 0)], [On, On, On], [2]),
                new(
                    $"a line along a pixel row to {far}",
                    [new(0, 100), new(far, 100), new(far, 164), new(0, 164)],
                    [On, On, On, On],
                    [3]),
                new($"a curve out to {far}", [new(0, 0), new(far, 3200), new(3200, 0)], [On, Conic, On], [2]),
                new(
                    $"a cubic out to {far}",
                    [new(0, 0), new(far, 3200), new(-far, 3200), new(3200, 0)],
                    [On, Cubic, Cubic, On],
                    [3]),
                new(
                    $"a square at {far}, {far}",
                    [new(far, far), new(far, far - 640), new(far - 640, far - 640), new(far - 640, far)],
                    [On, On, On, On],
                    [3]),
            ];
            foreach (Shape shape in shapes)
            {
                var outline = new OutlineSpans(shape.Points, shape.Tags, shape.Ends);
                foreach ((int width, int rows) in new[] { (32, 32), (7, 90), (200, 3) })
                {
                    CompareInto(differences, face, rasterizer, shape, outline, width, rows, width);
                }
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(OperatingSystem.IsWindows() ? 100 : 200);
    }

    // An outline in the fuzzer's bytes: the flags, the size, then a record of five bytes for each point: its tag,
    // whether it ends a contour and whether its coordinates are scaled far up, and its x and y as 16 bits.
    private static byte[] Encode(Oracle.FreeType.LoadedOutline loaded, int sizeIndex)
    {
        var bytes = new List<byte> { (byte)loaded.Flags, (byte)sizeIndex };
        int contour = 0;
        for (int point = 0; point < loaded.Points.Length; point++)
        {
            bool ends = contour < loaded.ContourEnds.Length && loaded.ContourEnds[contour] == point;
            if (ends)
            {
                contour++;
            }

            bytes.Add((byte)((loaded.Tags[point] & 3) | (ends ? 0x40 : 0)));
            bytes.Add((byte)(loaded.Points[point].X >> 8));
            bytes.Add((byte)loaded.Points[point].X);
            bytes.Add((byte)(loaded.Points[point].Y >> 8));
            bytes.Add((byte)loaded.Points[point].Y);
        }

        return [.. bytes];
    }

    private static readonly int[] FuzzPpems = [16, 48, 100, 400, 1200];

    private static (Shape Shape, int Ppem) Decode(ReadOnlySpan<byte> input)
    {
        const int FlagBits = Oracle.FreeType.OutlineEvenOddFill | Oracle.FreeType.OutlineOverlap;
        int flags = input.Length > 0 ? input[0] & FlagBits : 0;
        int ppem = FuzzPpems[(input.Length > 1 ? input[1] : 0) % FuzzPpems.Length];
        var points = new List<OutlinePoint>();
        var tags = new List<byte>();
        var ends = new List<int>();
        for (int at = 2; at + 5 <= input.Length && points.Count < 3000; at += 5)
        {
            byte record = input[at];
            int x = (short)((input[at + 1] << 8) | input[at + 2]);
            int y = (short)((input[at + 3] << 8) | input[at + 4]);
            int scale = (record & 0x80) != 0 ? 1024 : 1;
            points.Add(new OutlinePoint(x * scale, y * scale));
            tags.Add((byte)(record & 3));
            if ((record & 0x40) != 0)
            {
                ends.Add(points.Count - 1);
            }
        }

        if (points.Count > 0 && (ends.Count == 0 || ends[^1] != points.Count - 1))
        {
            ends.Add(points.Count - 1);
        }

        return (new Shape("fuzzed", [.. points], [.. tags], [.. ends], flags, ppem), ppem);
    }

    private static List<byte[]> FuzzSeeds()
    {
        var seeds = new List<byte[]>();
        using Oracle.FreeType.Face face = OpenOrThrow(FontFile("NotoSans-Regular.ttf"));
        face.SetPixelSize(100);
        uint[] glyphs = [36, 68, 3, 40, 100, 200, 400, 600];
        foreach (uint glyph in glyphs)
        {
            if (face.Load(glyph, Unhinted | NoBitmap) == 0 && face.HasOutline)
            {
                Oracle.FreeType.LoadedOutline loaded = face.CopyOutline();
                if (loaded.Points.Length > 0)
                {
                    seeds.Add(Encode(loaded, 2));
                }
            }
        }

        foreach (Shape shape in HandMadeShapes())
        {
            var loaded = new Oracle.FreeType.LoadedOutline(shape.Points, shape.Tags, shape.Ends, shape.Flags, 100);
            seeds.Add(Encode(loaded, 2));
        }

        return seeds;
    }

    // A fuzzed outline the port and FreeType both render, or both turn down: anything else is thrown.
    private static void FuzzOne(
        ReadOnlySpan<byte> input, Oracle.FreeType.Face face, OutlineRasterizer rasterizer, ref int agreed)
    {
        (Shape shape, int ppem) = Decode(input);
        face.SetPixelSize(ppem);
        Oracle.FreeType.Rendering expected = face.RenderOutline(shape.Points, shape.Tags, shape.Ends, shape.Flags);
        var outline = new OutlineSpans(
            shape.Points,
            shape.Tags,
            shape.Ends,
            (shape.Flags & Oracle.FreeType.OutlineEvenOddFill) != 0,
            (shape.Flags & Oracle.FreeType.OutlineOverlap) != 0);
        RasterError error = rasterizer.Render(outline, face.Ppem, out GlyphBitmap bitmap);
        if ((error == RasterError.None) != (expected.Error == 0))
        {
            throw new InvalidOperationException(
                $"the port gave {error} and FreeType error {expected.Error} for {shape.Points.Length} points");
        }

        if (error != RasterError.None)
        {
            return;
        }

        bool same = bitmap.Left == expected.Left && bitmap.Top == expected.Top && bitmap.Width == expected.Width
            && bitmap.Rows == expected.Rows && bitmap.Pixels.SequenceEqual(expected.Pixels);
        if (!same)
        {
            throw new InvalidOperationException(
                $"the port's {bitmap.Width} x {bitmap.Rows} bitmap differs from "
                + $"FreeType's {expected.Width} x {expected.Rows}");
        }

        agreed++;
    }

    /// <summary>
    /// Random outlines, mutated from real glyphs and the hand-made ones, many of them invalid: where FreeType
    /// renders one the port makes the same bitmap, where it turns one down so does the port, and nothing throws or
    /// takes long.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task RandomOutlinesRenderAsFreeTypeRendersThem()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenForShapes();
        var rasterizer = new OutlineRasterizer();
        int agreed = 0;
        FuzzResult result = Fuzz.Run(
            "outline",
            input => FuzzOne(input, face, rasterizer, ref agreed),
            FuzzSeeds(),
            TimeSpan.FromSeconds(5));

        Console.WriteLine($"fuzz: {result.Inputs} outlines, {agreed} rendered and the same");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(100);
    }

    /// <summary>
    /// Once warm, rendering allocates nothing: the glyphs of a size and the two sizes either side of it again, with
    /// the one rasteriser (counted under NativeAOT only).
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task RenderingAllocatesNothingOnceWarm()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenOrThrow(FontFile("NotoSans-Regular.ttf"));
        var loaded = new List<Oracle.FreeType.LoadedOutline>();
        foreach (int size in new[] { 16, 48, 96 })
        {
            face.SetPixelSize(size);
            for (uint glyph = 0; glyph < Math.Min(face.GlyphCount, 400); glyph++)
            {
                if (face.Load(glyph, Unhinted | NoBitmap) == 0 && face.HasOutline)
                {
                    loaded.Add(face.CopyOutline());
                }
            }
        }

        // One of every glyph's flags set both ways, so the overlap and even-odd paths are in the measure.
        var rasterizer = new OutlineRasterizer();
        int rendered = RenderAll(rasterizer, loaded);
        RenderAll(rasterizer, loaded);

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            rendered += RenderAll(rasterizer, loaded);
            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(rendered).IsGreaterThan(500);
        await Allocations.AssertNone(bytes);
    }

    private static int RenderAll(OutlineRasterizer rasterizer, List<Oracle.FreeType.LoadedOutline> loaded)
    {
        int rendered = 0;
        for (int index = 0; index < loaded.Count; index++)
        {
            Oracle.FreeType.LoadedOutline glyph = loaded[index];
            var outline = new OutlineSpans(
                glyph.Points, glyph.Tags, glyph.ContourEnds, overlap: (index & 1) == 0);
            if (rasterizer.Render(outline, glyph.Ppem, out GlyphBitmap bitmap) == RasterError.None)
            {
                rendered += bitmap.Pixels.Length > 0 ? 1 : 0;
            }
        }

        return rendered;
    }

    // The middle of several runs of a whole font's rendering, in microseconds a glyph.
    private static double Median(Func<double> run)
    {
        var timings = new List<double>();
        for (int repeat = 0; repeat < 9; repeat++)
        {
            timings.Add(run());
        }

        timings.Sort();
        return timings[timings.Count / 2];
    }

    /// <summary>
    /// The port's rendering against FT_Render_Glyph's on outlines already loaded, all the glyphs of NotoSans-Regular
    /// at 16 and 48 px: the median of nine runs. It asserts only that both finished; the numbers are printed.
    /// </summary>
    [Test]
    [NotInParallel]
    public void RenderingSpeedAgainstFreeType()
    {
        Oracle.Require();
        using Oracle.FreeType.Face face = OpenOrThrow(FontFile("NotoSans-Regular.ttf"));
        var rasterizer = new OutlineRasterizer();
        foreach (int size in new[] { 16, 48 })
        {
            face.SetPixelSize(size);
            var outlines = new List<Oracle.FreeType.LoadedOutline>();
            var glyphs = new List<uint>();
            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                if (face.Load(glyph, Light | NoBitmap) == 0 && face.HasOutline)
                {
                    Oracle.FreeType.LoadedOutline loaded = face.CopyOutline();
                    if (loaded.Points.Length > 0)
                    {
                        outlines.Add(loaded);
                        glyphs.Add(glyph);
                    }
                }
            }

            double port = Median(() => TimePort(rasterizer, outlines));
            double freeType = Median(() => TimeFreeType(face, glyphs));
            Console.WriteLine(
                $"{size} px, {outlines.Count} glyphs: port {port:0.00} us a glyph, "
                + $"FreeType {freeType:0.00} us a glyph, port/FreeType {port / freeType:0.00}");
        }
    }

    private static double TimePort(OutlineRasterizer rasterizer, List<Oracle.FreeType.LoadedOutline> outlines)
    {
        long ticks = 0;
        foreach (Oracle.FreeType.LoadedOutline loaded in outlines)
        {
            OutlineSpans outline = Outline(loaded);
            long started = Stopwatch.GetTimestamp();
            RasterError error = rasterizer.Render(outline, loaded.Ppem, out GlyphBitmap bitmap);
            ticks += Stopwatch.GetTimestamp() - started;
            GC.KeepAlive(bitmap.Pixels.Length + (int)error);
        }

        return ticks * 1e6 / Stopwatch.Frequency / outlines.Count;
    }

    private static double TimeFreeType(Oracle.FreeType.Face face, List<uint> glyphs)
    {
        long ticks = 0;
        foreach (uint glyph in glyphs)
        {
            face.Load(glyph, Light | NoBitmap);
            long started = Stopwatch.GetTimestamp();
            int error = face.RenderOnly();
            ticks += Stopwatch.GetTimestamp() - started;
            GC.KeepAlive(error);
        }

        return ticks * 1e6 / Stopwatch.Frequency / glyphs.Count;
    }
}
