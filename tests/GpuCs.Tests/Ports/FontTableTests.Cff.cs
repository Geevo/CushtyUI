using System.Buffers.Binary;
using GpuCs.Text.Fonts;

namespace GpuCs.Tests.Ports;

/// <summary>
/// CFF and CFF2 fonts against FreeType: their tables damaged where the CFF's INDEXes, DICTs and charstrings are.
/// </summary>
public partial class FontTableTests
{
    // The OTTO fonts damaged below: small ones of each system's, where they are installed.
    private static List<(string Name, byte[] Data)> CffDamageSeeds()
    {
        string[] installed =
        [
            "/usr/share/fonts/aajohan-comfortaa-fonts/Comfortaa-Regular.otf",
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

    // Every OTTO font in the system's font folders: an OpenType file whose outlines are CFF or CFF2, or a
    // collection of them.
    private static List<string> InstalledCffFonts()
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
    /// A copy of <paramref name="file"/> with one to eight bytes of its CFF table changed, most often in its first
    /// few hundred bytes, where the header, the INDEXes' counts and the Top DICT are.
    /// </summary>
    private static byte[] DamageCff(byte[] file, Random random)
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
    /// Any OTTO font with its CFF table damaged opens or is refused, and every glyph of a face that opens loads or
    /// is refused, without an exception, a hang or memory without limit.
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
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        Console.WriteLine($"CFF tables fuzzed: {result.Inputs} inputs");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(500);
    }
}
