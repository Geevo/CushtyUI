using System.Buffers.Binary;
using CushtyUI.Text.Fonts;
using FreeType = CushtyUI.Tests.Ports.Oracle.FreeTypeTables;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// CFF and CFF2 fonts against FreeType: their tables damaged where the CFF's INDEXes, DICTs and charstrings are.
/// </summary>
public partial class FontTableTests
{
    // The OTTO fonts damaged below: small ones of each system's, where they are installed, a CFF2 one among them.
    internal static List<(string Name, byte[] Data)> CffDamageSeeds()
    {
        string[] installed =
        [
            "/usr/share/fonts/aajohan-comfortaa-fonts/Comfortaa-Regular.otf",
            "/usr/share/fonts/abattis-cantarell-vf-fonts/Cantarell-VF.otf",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "ROGFonts-Regular_0.otf"),
        ];
        List<(string, byte[])> seeds = [];
        foreach (string path in installed)
        {
            if (File.Exists(path))
            {
                seeds.Add((Path.GetFileName(path), File.ReadAllBytes(path)));
            }
        }

        return seeds;
    }

    // Every glyph hinted at 15 pixels an em, as FreeType's FT_Set_Pixel_Sizes scales a face of its units per em.
    private static void HintAll(FontFace face, FontGlyphOutline outline)
    {
        long scale = FixedMath.DivFix(15 * 64, Math.Max(face.UnitsPerEm, 1));
        for (uint glyph = 0; glyph <= face.GlyphCount; glyph++)
        {
            face.LoadHintedGlyph(glyph, scale, scale, outline);
        }
    }

    // The CFF2 fonts compared across their design space, where they are installed: the first face of each.
    private static readonly string[] Cff2VariableFonts =
    [
        "/usr/share/fonts/abattis-cantarell-vf-fonts/Cantarell-VF.otf",
        "/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc",
        "/usr/share/fonts/google-noto-serif-cjk-vf-fonts/NotoSerifCJK-VF.ttc",
    ];

    // Every OTTO font in the system's font folders: an OpenType file whose outlines are CFF or CFF2, or a
    // collection of them.
    internal static List<string> InstalledCffFonts()
    {
        string folder = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
            : "/usr/share/fonts";
        List<string> found = [];
        byte[] magic = new byte[16];
        if (!Directory.Exists(folder))
        {
            return found;
        }

        foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".otf" or ".otc" or ".ttc"))
            {
                continue;
            }

            using (FileStream stream = File.OpenRead(path))
            {
                if (stream.Read(magic) < magic.Length)
                {
                    continue;
                }

                if (magic.AsSpan(0, 4).SequenceEqual("ttcf"u8))
                {
                    stream.Position = BinaryPrimitives.ReadUInt32BigEndian(magic.AsSpan(12));
                    if (stream.Read(magic, 0, 4) < 4)
                    {
                        continue;
                    }
                }
            }

            if (magic.AsSpan(0, 4).SequenceEqual("OTTO"u8))
            {
                found.Add(path);
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }

    // Where the CFF or CFF2 table is and how long, or (0, 0) without one.
    private static (int Start, int Length) CffTable(byte[] file)
    {
        int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            int entry = 12 + (16 * i);
            string tag = System.Text.Encoding.ASCII.GetString(file, entry, 4);
            if (tag is "CFF " or "CFF2")
            {
                int start = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 8));
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 12));
                return (start, Math.Min(length, file.Length - start));
            }
        }

        return (0, 0);
    }

    /// <summary>
    /// Every glyph of every CFF and CFF2 face installed loads as FreeType loads it in font units, unhinted: the
    /// same contours, points and cubic tags, the same advance and bearings, or an error from both.
    /// </summary>
    [Test]
    public async Task EveryInstalledCffFontsOutlinesAreFreeTypes()
    {
        Oracle.Require();
        List<string> fonts = InstalledCffFonts();
        if (fonts.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("installed CFF outlines, the port against FreeType", shown: 40);
        var tally = new Tally();
        foreach (string path in fonts)
        {
            CompareFile(differences, tally, Path.GetFileName(path), File.ReadAllBytes(path), Checks.Glyphs);
        }

        Console.WriteLine($"Installed CFF fonts: {tally}");
        differences.AssertNone();
        await Assert.That(tally.CffFaces).IsGreaterThan(0);
    }

    /// <summary>
    /// Every glyph of every CFF2 font loads as FreeType loads it at points across the design space: the same
    /// points, moved by the charstrings' blends through the item variation store, and the same advances, from HVAR.
    /// </summary>
    [Test]
    public async Task VariedCff2OutlinesAreFreeTypes()
    {
        Oracle.Require();
        string[] fonts = [.. Cff2VariableFonts.Where(File.Exists)];
        if (fonts.Length == 0)
        {
            Skip.Test("no CFF2 font installed");
        }

        var differences = new Differences("varied CFF2 outlines, the port against FreeType", shown: 40);
        var tally = new Tally();
        int moved = 0;
        foreach (string path in fonts)
        {
            CompareVariedGlyphs(differences, tally, Path.GetFileName(path), File.ReadAllBytes(path), ref moved);
        }

        Console.WriteLine(
            $"Varied CFF2 outlines: {tally.Files.Count} fonts, {tally.Faces} points, {tally.Glyphs} glyphs, "
            + $"{moved} moved");
        differences.AssertNone();
        await Assert.That(moved).IsGreaterThan(1000);
    }

    /// <summary>
    /// The CFF2 fonts with HVAR hidden, whose advances then stay hmtx's at every point while their outlines move.
    /// </summary>
    [Test]
    public async Task VariedCff2OutlinesWithoutHvarAreFreeTypes()
    {
        Oracle.Require();
        string[] fonts = [.. Cff2VariableFonts.Take(1).Where(File.Exists)];
        if (fonts.Length == 0)
        {
            Skip.Test("no CFF2 font installed");
        }

        var differences = new Differences("varied CFF2 outlines without HVAR, the port against FreeType", shown: 40);
        var tally = new Tally();
        int moved = 0;
        foreach (string path in fonts)
        {
            byte[] data = WithoutTable(File.ReadAllBytes(path), "HVAR");
            CompareVariedGlyphs(differences, tally, $"{Path.GetFileName(path)} without HVAR", data, ref moved);
        }

        Console.WriteLine($"Varied CFF2 outlines without HVAR: {tally.Faces} points, {tally.Glyphs} glyphs");
        differences.AssertNone();
        await Assert.That(moved).IsGreaterThan(100);
    }

    /// <summary>
    /// A copy of <paramref name="file"/> with one to eight bytes of its CFF table changed, most often in its first
    /// few hundred bytes, where the header, the INDEXes' counts and the Top DICT are.
    /// </summary>
    internal static byte[] DamageCff(byte[] file, Random random)
    {
        byte[] damaged = (byte[])file.Clone();
        (int start, int length) = CffTable(file);
        int changes = random.Next(1, 9);
        for (int change = 0; change < changes && length > 0; change++)
        {
            int within = random.Next(2) == 0 ? Math.Min(length, 400) : length;
            int at = start + random.Next(within);
            damaged[at] = random.Next(4) switch
            {
                0 => 0,
                1 => 0xFF,
                2 => (byte)(damaged[at] ^ (1 << random.Next(8))),
                _ => (byte)random.Next(256),
            };
        }

        return damaged;
    }

    /// <summary>
    /// OTTO fonts with their CFF tables damaged, the same damage each run: where FreeType opens a copy the port
    /// opens it, and loads each glyph FreeType loads, and refuses each FreeType refuses.
    /// </summary>
    [Test]
    public async Task DamagedCffTablesReadAsFreeTypeReadsThem()
    {
        Oracle.Require();
        List<(string Name, byte[] Data)> seeds = CffDamageSeeds();
        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("damaged CFF tables, the port against FreeType", shown: 40);
        var tally = new Tally();
        var random = new Random(31);
        foreach ((string name, byte[] data) in seeds)
        {
            for (int copy = 0; copy < 3000; copy++)
            {
                byte[] damaged = DamageCff(data, random);
                CompareFile(differences, tally, $"{name} CFF damaged {copy}", damaged, Checks.Glyphs);
            }
        }

        Console.WriteLine($"Damaged CFF: {tally}");
        differences.AssertNone();
        await Assert.That(tally.Refused).IsGreaterThan(100);
        await Assert.That(tally.CffFaces).IsGreaterThan(1_000);
    }

    /// <summary>
    /// A CFF2 font with its table damaged, set two thirds of the way to each axis's greatest value and to its
    /// least: where FreeType sets the point the port does, and every glyph's blends load there as FreeType's do.
    /// </summary>
    [Test]
    public async Task DamagedCff2TablesVaryAsFreeTypeVariesThem()
    {
        Oracle.Require();
        string? path = Cff2VariableFonts.FirstOrDefault(File.Exists);
        if (path is null)
        {
            Skip.Test("no CFF2 font installed");
        }

        byte[] data = File.ReadAllBytes(path);
        var differences = new Differences("damaged CFF2 tables varied, the port against FreeType", shown: 40);
        var random = new Random(41);
        var outline = new FontGlyphOutline();
        var oracleOutline = new OracleOutline();
        int points = 0;
        int glyphs = 0;
        for (int copy = 0; copy < 400; copy++)
        {
            byte[] damaged = DamageCff(data, random);
            string name = $"{Path.GetFileName(path)} CFF2 damaged {copy}";
            using FreeType.Face? oracle = FreeType.Face.Open(damaged, 0, out _);
            FontFace? port = FontFace.Open(damaged, 0, out _);
            differences.Compare($"{name} opened", port != null, oracle != null);
            FontVariations? variations = port?.GetVariations(out _);
            if (port == null || oracle == null || variations == null)
            {
                continue;
            }

            foreach (int thirds in (int[])[2, -2])
            {
                long[] point = new long[variations.Axes.Count];
                for (int axis = 0; axis < point.Length; axis++)
                {
                    FontVariationAxis range = variations.Axes[axis];
                    long span = thirds > 0 ? range.Maximum - range.Default : range.Default - range.Minimum;
                    point[axis] = range.Default + (span * thirds / 3);
                }

                string at = $"{name} at ({Point(point)})";
                FontError error = port.SetDesignCoordinates(point);
                int oracleError = oracle.SetDesign(point);
                differences.Compare(
                    $"{at} set (port {error}, FreeType {oracleError})", error == FontError.None, oracleError == 0);
                if (error != FontError.None || oracleError != 0)
                {
                    continue;
                }

                points++;
                for (uint glyph = 0; glyph < port.GlyphCount; glyph++)
                {
                    CompareGlyph(differences, at, port, oracle, glyph, outline, oracleOutline);
                    glyphs++;
                }
            }
        }

        Console.WriteLine($"Damaged CFF2 varied: {points} points, {glyphs} glyphs");
        differences.AssertNone();
        await Assert.That(points).IsGreaterThan(400);
    }

    /// <summary>
    /// Any OTTO font with its CFF table damaged opens or is refused, and every glyph of a face that opens loads or
    /// is refused, in font units and hinted at a size, without an exception, a hang or memory without limit.
    /// </summary>
    [Test]
    public async Task AnyCffTableOpensOrIsRefusedWithoutAnErrorOrALongWait()
    {
        // Each font and copies of it damaged in its CFF table, from which the fuzzer's own changes go on.
        List<byte[]> seeds = [];
        var random = new Random(37);
        foreach ((string _, byte[] data) in CffDamageSeeds())
        {
            seeds.Add(data);
            for (int copy = 0; copy < 50; copy++)
            {
                seeds.Add(DamageCff(data, random));
            }
        }

        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var outline = new FontGlyphOutline();
        FuzzResult result = Fuzz.Run(
            "CFF tables",
            input =>
            {
                FontFace? face = FontFace.Open(input.ToArray(), 0, out _);
                if (face != null)
                {
                    ReadAll(face, outline);
                    HintAll(face, outline);
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        Console.WriteLine($"CFF tables fuzzed: {result.Inputs} inputs");
        result.AssertPassed();

        // Each input loads every glyph twice, of fonts of a thousand glyphs: alone about 1,300 in the time, beside
        // the rest of the class's tests as few as 130.
        await Assert.That(result.Inputs).IsGreaterThan(100);
    }
}
