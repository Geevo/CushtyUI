using System.Buffers.Binary;
using CushtyUI.Text.Fonts;
using HarfBuzz = CushtyUI.Tests.Ports.Oracle.HarfBuzzShaper;

namespace CushtyUI.Tests.Ports;

/// <summary>AAT's morx, kerx, ankr and trak against HarfBuzz, on every font of its tests that has them.</summary>
public partial class ShapingTests
{
    private const uint MorxTag = 0x6D6F7278;
    private const uint MortTag = 0x6D6F7274;
    private const uint KerxTag = 0x6B657278;
    private const uint TrakTag = 0x7472616B;
    private const uint AnkrTag = 0x616E6B72;
    private const uint FeatTag = 0x66656174;
    private const uint StatTag = 0x53544154;

    // The tables grafted from one font onto another.
    private static readonly uint[] AatTags = [MorxTag, KerxTag, AnkrTag, TrakTag, FeatTag];

    // A STAT of version 1.1 with no axes, which is all trak asks for before it is applied.
    private static readonly byte[] EmptyStyleAttributes =
        [0, 1, 0, 1, 0, 8, 0, 0, 0, 0, 0, 20, 0, 0, 0, 0, 0, 20, 0, 2];

    // OpenType features that AAT's feature names map from, on and off: each picks other morx subtables.
    private static readonly (uint Tag, uint Value, uint Start, uint End)[][] AatFeatureSets =
    [
        [],
        [(Tag("liga"), 0, 0, uint.MaxValue), (Tag("kern"), 0, 0, uint.MaxValue)],
        [(Tag("dlig"), 1, 0, uint.MaxValue), (Tag("smcp"), 1, 2, 9)],
        [(Tag("onum"), 1, 0, uint.MaxValue), (Tag("frac"), 1, 0, uint.MaxValue), (Tag("swsh"), 1, 0, 6)],
        [(Tag("c2sc"), 1, 0, uint.MaxValue), (Tag("salt"), 2, 0, uint.MaxValue), (Tag("ss01"), 1, 3, 12)],
        [(Tag("calt"), 0, 0, uint.MaxValue), (Tag("case"), 1, 0, uint.MaxValue), (Tag("zero"), 1, 0, 4)],
        [(Tag("sups"), 1, 0, uint.MaxValue), (Tag("pnum"), 1, 0, uint.MaxValue), (Tag("hlig"), 1, 0, 8)],
    ];

    /// <summary>
    /// Every face of the fonts in HarfBuzz's tests with a morx, kerx or trak table, the fuzzers' damaged ones among
    /// them: text of the characters each maps, in both directions, at two sizes and two point sizes, with no
    /// features and with features that pick other subtables, the same glyphs and positions as HarfBuzz gives.
    /// </summary>
    [Test]
    public async Task AatFontsShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        string? inHouse = InHouseFolder();
        if (inHouse is null)
        {
            Console.WriteLine("HarfBuzz's source is not beside native/out; its fonts are skipped.");
            return;
        }

        string tests = Path.GetFullPath(Path.Combine(inHouse, "..", "..", ".."));
        string[] files = [.. Directory.GetFiles(tests, "*", SearchOption.AllDirectories)
            .Where(file => file.Contains($"{Path.DirectorySeparatorChar}fonts{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))];
        Array.Sort(files, StringComparer.Ordinal);
        var differences = new Differences("AAT fonts, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int faces = 0;
        int mortOnly = 0;
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            int count = FontFile.CountFaces(data);
            for (int index = 0; index < count; index++)
            {
                FontFace? face = FontFace.Open(data, index, out _);
                if (face?.Directory is not { } directory || !(directory.TryFind(MorxTag, out _) ||
                    directory.TryFind(KerxTag, out _) || directory.TryFind(TrakTag, out _)))
                {
                    mortOnly += face?.Directory?.TryFind(MortTag, out _) == true ? 1 : 0;
                    continue;
                }

                // mort, morx's forerunner, is not ported: HarfBuzz applies it where a font has no morx.
                if (!directory.TryFind(MorxTag, out _) && directory.TryFind(MortTag, out _))
                {
                    mortOnly++;
                    continue;
                }

                faces++;
                string name = $"{Path.GetFileName(file)}#{index}";
                CompareAatFace(differences, name, data, index, face, buffer, directory.TryFind(TrakTag, out _));
            }
        }

        Console.WriteLine($"AAT fonts: {faces} faces, {differences.Compared} runs, {mortOnly} with mort left out");
        differences.AssertNone();
        await Assert.That(faces).IsGreaterThan(40);
    }

    /// <summary>
    /// The morx, kerx, ankr, trak and feat tables of every font in HarfBuzz's tests, most of the fuzzers' too
    /// damaged elsewhere to open, grafted onto Noto Sans with no GSUB or GPOS, and onto it with its GDEF: the same
    /// glyphs and positions as HarfBuzz gives with the same file.
    /// </summary>
    [Test]
    public async Task AatTablesOnAnotherFontShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        string? inHouse = InHouseFolder();
        if (inHouse is null)
        {
            Console.WriteLine("HarfBuzz's source is not beside native/out; its fonts are skipped.");
            return;
        }

        string tests = Path.GetFullPath(Path.Combine(inHouse, "..", "..", ".."));
        string[] files = [.. Directory.GetFiles(tests, "*", SearchOption.AllDirectories)
            .Where(file => file.Contains($"{Path.DirectorySeparatorChar}fonts{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))];
        Array.Sort(files, StringComparer.Ordinal);
        byte[] noto = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSans-Regular.ttf"));
        Dictionary<uint, byte[]> baseTables = ReadTables(noto);
        foreach (uint tag in (uint[])[GsubTag, GposTag, KernTag])
        {
            baseTables.Remove(tag);
        }

        var differences = new Differences("AAT tables on Noto Sans, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int grafted = 0;
        foreach (string file in files)
        {
            Dictionary<uint, byte[]> found = ReadTablesLeniently(File.ReadAllBytes(file));
            if (!AatTags.Any(found.ContainsKey))
            {
                continue;
            }

            grafted++;
            foreach (bool withDefinitions in (bool[])[false, true])
            {
                var tables = new Dictionary<uint, byte[]>(baseTables);
                if (!withDefinitions)
                {
                    tables.Remove(GdefTag);
                }

                foreach (uint tag in AatTags)
                {
                    if (found.TryGetValue(tag, out byte[]? table))
                    {
                        tables[tag] = table;
                    }
                }

                bool tracked = tables.ContainsKey(TrakTag);
                if (tracked)
                {
                    tables[StatTag] = EmptyStyleAttributes;
                }

                byte[] data = WriteTables(tables);
                FontFace face = FontFace.Open(data, 0, out _)!;
                string name = $"{Path.GetFileName(file)} on Noto Sans{(withDefinitions ? " with GDEF" : "")}";
                CompareAatFace(differences, name, data, 0, face, buffer, tracked);
            }
        }

        Console.WriteLine($"AAT tables grafted: {grafted} fonts, {differences.Compared} runs");
        differences.AssertNone();
        await Assert.That(grafted).IsGreaterThan(80);
    }

    // The tables of a font file however damaged its directory: each cut to the file, those past it left out.
    private static Dictionary<uint, byte[]> ReadTablesLeniently(byte[] font)
    {
        var tables = new Dictionary<uint, byte[]>();
        if (font.Length < 12)
        {
            return tables;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < count && 12 + ((i + 1) * 16) <= font.Length; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (i * 16), 16);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(record);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (offset < font.Length && !tables.ContainsKey(tag))
            {
                int kept = (int)Math.Min(length, (uint)font.Length - offset);
                tables[tag] = font.AsSpan((int)offset, kept).ToArray();
            }
        }

        return tables;
    }

    private static void CompareAatFace(Differences differences, string name, byte[] data, int index, FontFace face,
        ShapingBuffer buffer, bool tracked)
    {
        string[] texts = AatTexts(face);
        if (texts.Length == 0)
        {
            return;
        }

        var port = new ShapingFont(face);
        using var oracle = new HarfBuzz(data, index);
        float[] pointSizes = tracked ? [0, 9, 24.5f] : [0];
        foreach (float points in pointSizes)
        {
            port.PointSize = points;
            oracle.SetPointSize(points);
            foreach (int scale in (int[])[port.UnitsPerEm, 37 * 64])
            {
                port.SetScale(scale, scale);
                oracle.SetScale(scale);
                for (int text = 0; text < texts.Length; text++)
                {
                    for (int set = 0; set < AatFeatureSets.Length; set++)
                    {
                        foreach (ShapingDirection direction in (ShapingDirection[])[ShapingDirection.Invalid,
                            ShapingDirection.RightToLeft])
                        {
                            string input = $"{name} at {scale}/{points}pt, text {text}, features {set}, {direction}";
                            CompareAatText(differences, input, port, buffer, oracle, texts[text], direction,
                                AatFeatureSets[set]);
                        }
                    }
                }
            }
        }
    }

    private static void CompareAatText(Differences differences, string input, ShapingFont port, ShapingBuffer buffer,
        HarfBuzz oracle, string text, ShapingDirection direction,
        (uint Tag, uint Value, uint Start, uint End)[] features)
    {
        buffer.Clear();
        buffer.AddUtf16(text);
        buffer.BeginningOfText = true;
        buffer.EndOfText = true;
        buffer.Direction = direction;
        buffer.GuessSegmentProperties();
        if (!ShapingBuffer.IsHorizontal(buffer.Direction))
        {
            return;
        }

        FontFeature[] portFeatures = [.. features.Select(feature =>
            new FontFeature(feature.Tag, feature.Value, feature.Start, feature.End))];
        int nativeDirection = (int)buffer.Direction;
        uint script = buffer.Script;
        TextShaper.Shape(port, buffer, portFeatures);
        HarfBuzz.Glyph[] expected = oracle.Shape(text, nativeDirection, script, null, features);
        differences.Compare(input, PortGlyphs(buffer), expected);
    }

    // Text of the characters a face maps: runs of them in order, and every pair of the first few, which a kerning
    // table or a state machine may act on.
    private static string[] AatTexts(FontFace face)
    {
        var mapped = new List<int>();
        for (int code = 0x20; code < 0x30000 && mapped.Count < 96; code++)
        {
            bool surrogate = code is >= 0xD800 and <= 0xDFFF;
            if (!surrogate && face.GlyphIndex((uint)code) != 0)
            {
                mapped.Add(code);
            }
        }

        // A face with no cmap, as the fuzzers' often are, shapes its .notdef, which state machines still act on.
        if (mapped.Count == 0)
        {
            return ["AVAT ffi Te", "الع abc"];
        }

        var texts = new List<string>();
        for (int start = 0; start < mapped.Count; start += 16)
        {
            texts.Add(string.Concat(mapped.Skip(start).Take(16).Select(char.ConvertFromUtf32)));
        }

        var pairs = new System.Text.StringBuilder();
        int few = Math.Min(mapped.Count, 12);
        for (int first = 0; first < few; first++)
        {
            for (int second = 0; second < few; second++)
            {
                pairs.Append(char.ConvertFromUtf32(mapped[first])).Append(char.ConvertFromUtf32(mapped[second]));
            }
        }

        texts.Add(pairs.ToString());

        // Marks, which kerx's state machines skip and attach.
        texts.Add("Te x\u0327\u0316\u0301 q\u0323\u0307\u0301 AV fi");
        return [.. texts];
    }

    private static uint Tag(string text)
    {
        return ((uint)text[0] << 24) | ((uint)text[1] << 16) | ((uint)text[2] << 8) | text[3];
    }
}
