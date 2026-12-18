using System.Buffers.Binary;
using GpuCs.Text.Fonts;

namespace GpuCs.Tests.Ports;

/// <summary>The shaper on damaged layout tables, and what shaping allocates once warm.</summary>
public partial class ShapingTests
{
    private const uint GdefTag = 0x47444546;
    private const uint GsubTag = 0x47535542;
    private const uint GposTag = 0x47504F53;
    private const uint KernTag = 0x6B65726E;

    // The tables a fuzzed input carries, in its order; the rest of the font is the seed font's, unchanged.
    private static readonly uint[] LayoutTags = [GdefTag, GsubTag, GposTag, KernTag];

    private static readonly string[] FuzzedTexts =
    [
        "office ffi Tj AV x̧̖́ ½ 1⁄2",
        "́a‍b‌c ﬁ \U0001F44D\U0001F3FD",
        "שָׁלוֹם עוֹלָם",
        "ﬀ Å q̣̇́ a͏́ 边\U000E0101",
    ];

    /// <summary>
    /// Shaping with GDEF, GSUB, GPOS and kern damaged anywhere ends without an exception, a hang or memory
    /// without limit, whatever the tables say.
    /// </summary>
    [Test]
    public async Task DamagedLayoutTablesShapeWithoutAnError()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Fonts");
        byte[][] bases =
        [
            File.ReadAllBytes(Path.Combine(folder, "NotoSans-Regular.ttf")),
            File.ReadAllBytes(Path.Combine(folder, "NotoSansHebrew.ttf")),
        ];
        List<byte[]> seeds = [];
        for (int font = 0; font < bases.Length; font++)
        {
            seeds.Add(LayoutSeed(bases[font], font));
        }

        var buffer = new ShapingBuffer();
        FontFeature[] features =
        [
            new(0x6C696761, 0, 2, 5),
            new(0x736D6370, 1),
            new(0x73616C74, 3, 0, 4),
            new(0x6B65726E, 0, 6, uint.MaxValue),
        ];
        FuzzResult result = Fuzz.Run(
            "shaping",
            input => ShapeFuzzedFont(input, bases, buffer, features),
            seeds,
            TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} damaged layout tables shaped with");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(200);
    }

    // The seed: which base font, then each layout table's length and bytes.
    private static byte[] LayoutSeed(byte[] font, int baseIndex)
    {
        var tables = ReadTables(font);
        using var stream = new MemoryStream();
        stream.WriteByte((byte)baseIndex);
        Span<byte> length = stackalloc byte[4];
        foreach (uint tag in LayoutTags)
        {
            byte[] table = tables.TryGetValue(tag, out byte[]? found) ? found : [];
            BinaryPrimitives.WriteInt32BigEndian(length, table.Length);
            stream.Write(length);
        }

        foreach (uint tag in LayoutTags)
        {
            if (tables.TryGetValue(tag, out byte[]? found))
            {
                stream.Write(found);
            }
        }

        return stream.ToArray();
    }

    private static void ShapeFuzzedFont(ReadOnlySpan<byte> input, byte[][] bases, ShapingBuffer buffer,
        FontFeature[] features)
    {
        if (input.Length < 1 + (LayoutTags.Length * 4))
        {
            return;
        }

        byte[] font = bases[input[0] % bases.Length];
        Dictionary<uint, byte[]> tables = ReadTables(font);
        int at = 1 + (LayoutTags.Length * 4);
        for (int i = 0; i < LayoutTags.Length; i++)
        {
            int length = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(input[(1 + (i * 4))..]),
                (uint)(input.Length - at));
            tables[LayoutTags[i]] = input.Slice(at, length).ToArray();
            at += length;
        }

        byte[] file = WriteTables(tables);
        FontFace? face = FontFace.Open(file, 0, out _);
        if (face == null)
        {
            return;
        }

        var port = new ShapingFont(face);
        foreach (int scale in (int[])[port.UnitsPerEm, 13 * 64])
        {
            port.SetScale(scale, scale);
            port.XPpem = 13;
            port.YPpem = 13;
            foreach (string text in FuzzedTexts)
            {
                foreach (ShapingDirection direction in (ShapingDirection[])[ShapingDirection.Invalid,
                    ShapingDirection.RightToLeft])
                {
                    buffer.Clear();
                    buffer.AddUtf16(text);
                    buffer.Direction = direction;
                    buffer.GuessSegmentProperties();
                    TextShaper.Shape(port, buffer, features);
                    buffer.Clear();
                    buffer.AddUtf16(text);
                    buffer.GuessSegmentProperties();
                    TextShaper.Shape(port, buffer);
                }
            }
        }
    }

    // The tables of a font file, each a copy of its bytes, by tag.
    private static Dictionary<uint, byte[]> ReadTables(byte[] font)
    {
        var tables = new Dictionary<uint, byte[]>();
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (i * 16), 16);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(record);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables[tag] = font.AsSpan(offset, length).ToArray();
        }

        return tables;
    }

    // An sfnt of the tables, in tag order, each at a 4-byte boundary; checksums are left 0.
    private static byte[] WriteTables(Dictionary<uint, byte[]> tables)
    {
        uint[] tags = [.. tables.Keys.Order()];
        int position = 12 + (tags.Length * 16);
        var file = new List<byte>();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)tags.Length);
        file.AddRange(header.ToArray());
        var records = new byte[tags.Length * 16];
        var body = new List<byte>();
        for (int i = 0; i < tags.Length; i++)
        {
            byte[] table = tables[tags[i]];
            Span<byte> record = records.AsSpan(i * 16, 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tags[i]);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)(position + body.Count));
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)table.Length);
            body.AddRange(table);
            while (body.Count % 4 != 0)
            {
                body.Add(0);
            }
        }

        file.AddRange(records);
        file.AddRange(body);
        return [.. file];
    }

    /// <summary>
    /// Shaping the texts of each script again, with the plan made and the buffer grown by the first time, allocates
    /// nothing: on fonts with GSUB and GPOS, with kern alone, without either, varied, and with AAT's morx, kerx,
    /// ankr and trak, with features and without.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task ShapingAllocatesNothingOnceWarm()
    {
        var ports = new List<ShapingFont>();
        foreach (Font font in AllFonts.Value)
        {
            FontFace? face = FontFace.Open(font.Data, 0, out _);
            if (face == null)
            {
                continue;
            }

            if (face.GetVariations(out _) is { } variations)
            {
                face.SetDesignCoordinates([.. variations.Axes.Select(axis => axis.Maximum)]);
            }

            var port = new ShapingFont(face);
            port.SetScale(13 * 64, 13 * 64);
            ports.Add(port);
        }

        ports.AddRange(AatPorts());
        var buffer = new ShapingBuffer();
        FontFeature[] features = [new(0x6C696761, 0, 2, 5), new(0x736D6370, 1)];
        string[] texts =
        [
            .. DefaultTexts, .. JoiningAndHebrewTexts, .. IndicTexts, .. KhmerAndMyanmarTexts, .. UseTexts,
            .. ThaiAndHangulTexts,
        ];
        int warm = ShapeAll(ports, buffer, features, texts);
        int glyphs;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            glyphs = ShapeAll(ports, buffer, features, texts);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Console.WriteLine($"{ports.Count} fonts, {glyphs} glyphs shaped again: {allocated} B");
        await Assert.That(glyphs).IsEqualTo(warm);
        await Allocations.AssertNone(allocated);
    }

    private static int ShapeAll(List<ShapingFont> ports, ShapingBuffer buffer, FontFeature[] features,
        string[] texts)
    {
        int glyphs = 0;
        foreach (ShapingFont port in ports)
        {
            foreach (string text in texts)
            {
                buffer.Clear();
                buffer.AddUtf16(text);
                buffer.GuessSegmentProperties();
                TextShaper.Shape(port, buffer, features);
                glyphs += buffer.Count;
                if (port.Aat.Morph.HasData)
                {
                    buffer.Clear();
                    buffer.AddUtf16(text);
                    buffer.GuessSegmentProperties();
                    TextShaper.Shape(port, buffer);
                    glyphs += buffer.Count;
                }
            }
        }

        return glyphs;
    }

    // Fonts with AAT tables: kerx of every format on Noto Sans, and HarfBuzz's morx and trak test fonts.
    private static List<ShapingFont> AatPorts()
    {
        KerningFont kerning = KerningFont.Load();
        List<byte[]> files = [kerning.With(kerning.Tables().Last().Kerx, true)];
        if (InHouseFolder() is { } inHouse)
        {
            string tests = Path.GetFullPath(Path.Combine(inHouse, "..", "..", ".."));
            foreach (string pattern in (string[])["TestMORX*.ttf", "TRAK.ttf", "aat-trak.ttf"])
            {
                files.AddRange(Directory.GetFiles(tests, pattern, SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal).Select(File.ReadAllBytes));
            }
        }

        var ports = new List<ShapingFont>();
        foreach (byte[] file in files)
        {
            if (FontFace.Open(file, 0, out _) is { } face)
            {
                var port = new ShapingFont(face) { PointSize = 9 };
                port.SetScale(13 * 64, 13 * 64);
                ports.Add(port);
            }
        }

        return ports;
    }
}
