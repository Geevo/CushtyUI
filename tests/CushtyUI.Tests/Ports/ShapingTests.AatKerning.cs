using System.Buffers.Binary;
using CushtyUI.Text.Fonts;
using HarfBuzz = CushtyUI.Tests.Ports.Oracle.HarfBuzzShaper;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// kerx and ankr tables of each format written for Noto Sans's glyphs, since the fonts in HarfBuzz's tests have
/// none it reads, and then damaged at random: the port against HarfBuzz on each.
/// </summary>
public partial class ShapingTests
{
    private const uint CrossStream = 0x40000000;
    private const uint Vertical = 0x80000000;
    private const uint Backwards = 0x10000000;

    // The entry flags of kerx's state machines.
    private const int Push = 0x8000;
    private const int MarkFlag = 0x8000;
    private const int DontAdvanceFlag = 0x4000;
    private const int NoAction = 0xFFFF;

    private static readonly string[] KerningTexts =
    [
        "AVATAR To Te Vo VA, T. AV",
        "Te x̧̖́ q̣̇́ ÀV́ óe",
        "TTTT AAAA VVVV ToToTo AVAVAV",
    ];

    /// <summary>
    /// kerx subtables of formats 0, 1, 2, 4 and 6, alone and together, across the stream and backwards, with an
    /// ankr table for format 4's anchors: on Noto Sans with no GSUB or GPOS, with and without its GDEF, the same
    /// glyphs and positions as HarfBuzz gives.
    /// </summary>
    [Test]
    public async Task ExtendedKerningShapesAsHarfBuzzDoes()
    {
        Oracle.Require();
        KerningFont font = KerningFont.Load();
        var differences = new Differences("kerx on Noto Sans, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int changed = 0;
        var plainBuffer = new ShapingBuffer();
        foreach ((string name, byte[] kerx) in font.Tables())
        {
            foreach (bool withDefinitions in (bool[])[false, true])
            {
                byte[] data = font.With(kerx, withDefinitions);
                FontFace face = FontFace.Open(data, 0, out _)!;
                var port = new ShapingFont(face);
                var plain = new ShapingFont(FontFace.Open(font.Plain(withDefinitions), 0, out _)!);
                using var oracle = new HarfBuzz(data, 0);
                foreach (int scale in (int[])[port.UnitsPerEm, 37 * 64])
                {
                    port.SetScale(scale, scale);
                    plain.SetScale(scale, scale);
                    oracle.SetScale(scale);
                    for (int text = 0; text < KerningTexts.Length; text++)
                    {
                        for (int set = 0; set < 2; set++)
                        {
                            foreach (ShapingDirection direction in (ShapingDirection[])[ShapingDirection.Invalid,
                                ShapingDirection.RightToLeft])
                            {
                                string input = $"{name}{(withDefinitions ? " with GDEF" : "")} at {scale}, " +
                                    $"text {text}, features {set}, {direction}";
                                CompareAatText(differences, input, port, buffer, oracle, KerningTexts[text],
                                    direction, AatFeatureSets[set]);
                                plainBuffer.Clear();
                                plainBuffer.AddUtf16(KerningTexts[text]);
                                plainBuffer.Direction = direction;
                                plainBuffer.GuessSegmentProperties();
                                TextShaper.Shape(plain, plainBuffer);
                                bool same = PortGlyphs(buffer).AsSpan().SequenceEqual(PortGlyphs(plainBuffer));
                                changed += same ? 0 : 1;
                            }
                        }
                    }
                }
            }
        }

        Console.WriteLine($"kerx: {differences.Compared} runs, {changed} of them moved by it");
        differences.AssertNone();
        await Assert.That(changed).IsGreaterThan(100);
    }

    /// <summary>
    /// The kerx tables above, and the morx tables of HarfBuzz's tests, damaged at random on Noto Sans: shaping ends
    /// without an error and gives what HarfBuzz gives with the same file.
    /// </summary>
    [Test]
    public async Task DamagedAatTablesShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        KerningFont font = KerningFont.Load();
        List<byte[]> seeds = [.. font.Tables().Select(table => AatSeed(KerxTag, table.Kerx))];
        string? inHouse = InHouseFolder();
        if (inHouse is not null)
        {
            string tests = Path.GetFullPath(Path.Combine(inHouse, "..", "..", ".."));
            foreach (string file in Directory.GetFiles(tests, "TestMORX*.ttf", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal))
            {
                if (ReadTablesLeniently(File.ReadAllBytes(file)).TryGetValue(MorxTag, out byte[]? morx))
                {
                    seeds.Add(AatSeed(MorxTag, morx));
                }
            }
        }

        var differences = new Differences("damaged AAT tables, the port against HarfBuzz", shown: 10);
        var buffer = new ShapingBuffer();
        int read = 0;
        FuzzResult result = Fuzz.Run(
            "aat",
            input => read += CompareDamagedAat(differences, font, input, buffer) ? 1 : 0,
            seeds,
            TimeSpan.FromSeconds(8));
        Console.WriteLine($"{result.Inputs} damaged AAT tables, {read} of them read, {differences.Compared} runs");
        result.AssertPassed();
        differences.AssertNone();
        await Assert.That(result.Inputs).IsGreaterThan(200);
    }

    /// <summary>
    /// A kerx subtable marked vertical is left out of horizontal text, as HarfBuzz's source has it. The Windows
    /// build of HarfBuzz the tests compare with applies such subtables to horizontal text and none to vertical, as
    /// if the bit were clear, so this is checked against the font without kerx rather than against it.
    /// </summary>
    [Test]
    public async Task VerticalKerningIsLeftOutOfHorizontalText()
    {
        KerningFont font = KerningFont.Load();
        var port = new ShapingFont(FontFace.Open(font.With(font.VerticalOnly(), true), 0, out _)!);

        // kerx with no subtables, so that the plan is the same.
        var plain = new ShapingFont(FontFace.Open(font.With(font.NoSubtables(), true), 0, out _)!);
        var buffer = new ShapingBuffer();
        var plainBuffer = new ShapingBuffer();
        int same = 0;
        foreach (string text in KerningTexts)
        {
            buffer.Clear();
            buffer.AddUtf16(text);
            buffer.GuessSegmentProperties();
            TextShaper.Shape(port, buffer);
            plainBuffer.Clear();
            plainBuffer.AddUtf16(text);
            plainBuffer.GuessSegmentProperties();
            TextShaper.Shape(plain, plainBuffer);
            same += PortGlyphs(buffer).AsSpan().SequenceEqual(PortGlyphs(plainBuffer)) ? 1 : 0;
        }

        await Assert.That(same).IsEqualTo(KerningTexts.Length);
    }

    // Whether a kerx or morx table has a subtable marked vertical, where the Windows build of HarfBuzz parts from its
    // source (see VerticalKerningIsLeftOutOfHorizontalText).
    private static bool HasVerticalSubtable(bool morph, ReadOnlySpan<byte> table)
    {
        if (table.Length < 8)
        {
            return false;
        }

        long count = BinaryPrimitives.ReadUInt32BigEndian(table[4..]);
        long at = 8;
        for (long chain = 0; chain < (morph ? count : 1); chain++)
        {
            long subtables = count;
            long end = table.Length;
            if (morph)
            {
                if (at + 16 > table.Length)
                {
                    return false;
                }

                long chainLength = BinaryPrimitives.ReadUInt32BigEndian(table[(int)(at + 4)..]);
                if (chainLength < 16)
                {
                    return false;
                }

                long features = BinaryPrimitives.ReadUInt32BigEndian(table[(int)(at + 8)..]);
                subtables = BinaryPrimitives.ReadUInt32BigEndian(table[(int)(at + 12)..]);
                end = Math.Min(table.Length, at + chainLength);
                at += 16 + (features * 12);
            }

            for (long subtable = 0; subtable < subtables && at + 8 <= end; subtable++)
            {
                uint length = BinaryPrimitives.ReadUInt32BigEndian(table[(int)at..]);
                uint coverage = BinaryPrimitives.ReadUInt32BigEndian(table[(int)(at + 4)..]);
                if ((coverage & Vertical) != 0)
                {
                    return true;
                }

                if (length == 0)
                {
                    break;
                }

                at += length;
            }

            at = end;
        }

        return false;
    }

    // A seed: whether the table is morx or kerx, then its bytes.
    private static byte[] AatSeed(uint tag, byte[] table)
    {
        return [tag == MorxTag ? (byte)1 : (byte)0, .. table];
    }

    // Shapes with a damaged table both ways; whether the port read the table rather than leaving it out.
    private static bool CompareDamagedAat(Differences differences, KerningFont font, ReadOnlySpan<byte> input,
        ShapingBuffer buffer)
    {
        if (input.Length < 1)
        {
            return false;
        }

        bool morph = (input[0] & 1) != 0;
        bool trusted = !HasVerticalSubtable(morph, input[1..]);
        byte[] data = morph ? font.WithMorph(input[1..].ToArray()) : font.With(input[1..].ToArray(), true);
        FontFace face = FontFace.Open(data, 0, out _)!;
        var port = new ShapingFont(face);
        using var oracle = new HarfBuzz(data, 0);
        string text = KerningTexts[input.Length % KerningTexts.Length];
        foreach (ShapingDirection direction in (ShapingDirection[])[ShapingDirection.Invalid,
            ShapingDirection.RightToLeft])
        {
            for (int set = 0; set < 3; set++)
            {
                if (!trusted)
                {
                    buffer.Clear();
                    buffer.AddUtf16(text);
                    buffer.Direction = direction;
                    buffer.GuessSegmentProperties();
                    TextShaper.Shape(port, buffer);
                    continue;
                }

                CompareAatText(differences, $"input of {input.Length} bytes, {direction}, features {set}", port,
                    buffer, oracle, text, direction, AatFeatureSets[set]);
            }
        }

        if (differences.Count > 0)
        {
            throw new InvalidOperationException(differences.Report());
        }

        return morph ? port.Aat.Morph.HasData : port.Aat.Kerning.HasData;
    }

    /// <summary>Noto Sans with no GSUB, GPOS or kern, and the glyphs of the kerning texts.</summary>
    private sealed class KerningFont
    {
        private readonly Dictionary<uint, byte[]> _tables;
        private readonly byte[] _anchors;

        private KerningFont(Dictionary<uint, byte[]> tables, FontFace face)
        {
            _tables = tables;
            LetterA = Glyph(face, 'A');
            LetterV = Glyph(face, 'V');
            LetterT = Glyph(face, 'T');
            LetterO = Glyph(face, 'o');
            LetterE = Glyph(face, 'e');
            LetterR = Glyph(face, 'R');
            Comma = Glyph(face, ',');
            Period = Glyph(face, '.');
            Marks = [Glyph(face, 0x300), Glyph(face, 0x301), Glyph(face, 0x307), Glyph(face, 0x316),
                Glyph(face, 0x323), Glyph(face, 0x327)];
            _anchors = AnchorPoints();
        }

        public int LetterA { get; }

        public int LetterV { get; }

        public int LetterT { get; }

        public int LetterO { get; }

        public int LetterE { get; }

        public int LetterR { get; }

        public int Comma { get; }

        public int Period { get; }

        public int[] Marks { get; }

        private int[] Bases => [LetterA, LetterV, LetterT, LetterO, LetterE, LetterR];

        public static KerningFont Load()
        {
            byte[] noto = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSans-Regular.ttf"));
            Dictionary<uint, byte[]> tables = ReadTables(noto);
            foreach (uint tag in (uint[])[GsubTag, GposTag, KernTag])
            {
                tables.Remove(tag);
            }

            return new KerningFont(tables, FontFace.Open(noto, 0, out _)!);
        }

        /// <summary>The font with a kerx table and the ankr table its format 4 anchors read.</summary>
        public byte[] With(byte[] kerx, bool withDefinitions)
        {
            var tables = new Dictionary<uint, byte[]>(_tables) { [KerxTag] = kerx, [AnkrTag] = _anchors };
            if (!withDefinitions)
            {
                tables.Remove(GdefTag);
            }

            return WriteTables(tables);
        }

        /// <summary>kerx with pairs and anchors marked vertical.</summary>
        public byte[] VerticalOnly()
        {
            return Kerx(writer => Pairs(writer, Vertical), writer => Anchors(writer, 2, Vertical));
        }

        /// <summary>kerx with no subtables.</summary>
        public byte[] NoSubtables()
        {
            return Kerx();
        }

        /// <summary>The font with no AAT tables.</summary>
        public byte[] Plain(bool withDefinitions)
        {
            var tables = new Dictionary<uint, byte[]>(_tables);
            if (!withDefinitions)
            {
                tables.Remove(GdefTag);
            }

            return WriteTables(tables);
        }

        /// <summary>The font with a morx table, for its glyphs whatever they are.</summary>
        public byte[] WithMorph(byte[] morx)
        {
            return WriteTables(new Dictionary<uint, byte[]>(_tables) { [MorxTag] = morx });
        }

        /// <summary>kerx tables, each named: one subtable of each format and kind, then all of them in one.</summary>
        public IEnumerable<(string Name, byte[] Kerx)> Tables()
        {
            (string Name, Action<TableWriter> Write)[] subtables =
            [
                ("pairs", writer => Pairs(writer, 0)),
                ("pairs across", writer => Pairs(writer, CrossStream)),
                ("stack", writer => Stack(writer, 0, 0)),
                ("stack across", writer => Stack(writer, CrossStream, 0)),
                ("stack backwards", writer => Stack(writer, Backwards, 0)),
                ("stack tuples", writer => Stack(writer, 0, 2)),
                ("classes", writer => Classes(writer, 0)),
                ("classes across", writer => Classes(writer, CrossStream)),
                ("anchors by coordinates", writer => Anchors(writer, 2, 0)),
                ("anchors by points", writer => Anchors(writer, 1, 0)),
                ("anchors by contour points", writer => Anchors(writer, 0, 0)),
                ("anchors backwards", writer => Anchors(writer, 2, Backwards)),
                ("rows and columns", writer => RowsAndColumns(writer, false)),
                ("rows and columns long", writer => RowsAndColumns(writer, true)),
            ];
            foreach ((string name, Action<TableWriter> write) in subtables)
            {
                yield return (name, Kerx(write));
            }

            yield return ("all", Kerx([.. subtables.Select(subtable => subtable.Write)]));
        }

        private static byte[] Kerx(params Action<TableWriter>[] subtables)
        {
            var writer = new TableWriter();
            writer.U16(2).U16(0).U32(subtables.Length);
            foreach (Action<TableWriter> subtable in subtables)
            {
                subtable(writer);
            }

            return writer.ToArray();
        }

        // The subtable header: its length patched in when it is done, its coverage and format, its tuple count.
        private static int Header(TableWriter writer, uint coverage, int format, int tuples)
        {
            int start = writer.Position;
            writer.U32(0).U32(coverage | (uint)format).U32(tuples);
            return start;
        }

        private static void Finish(TableWriter writer, int start)
        {
            writer.Align();
            writer.SetU32(start, writer.Position - start);
        }

        // Format 0: a sorted list of pairs.
        private void Pairs(TableWriter writer, uint coverage)
        {
            int start = Header(writer, coverage, 0, 0);
            (int Left, int Right, int Value)[] pairs =
            [
                (LetterA, LetterV, -80), (LetterV, LetterA, -90), (LetterT, LetterO, -120), (LetterT, LetterE, -110),
                (LetterV, LetterO, -60), (LetterA, LetterT, -40), (LetterT, Comma, -70),
                (LetterV, Comma, -100), (LetterT, Period, -95), (LetterA, LetterA, 7),
            ];
            Array.Sort(pairs, (x, y) => ((x.Left << 16) | x.Right).CompareTo((y.Left << 16) | y.Right));
            writer.U32(pairs.Length).U32(6).U32(0).U32(0);
            foreach ((int left, int right, int value) in pairs)
            {
                writer.U16(left).U16(right).U16(value);
            }

            Finish(writer, start);
        }

        // Format 1: a state machine that pushes A and T, and kerns them with what follows by its values.
        private void Stack(TableWriter writer, uint coverage, int tuples)
        {
            int start = Header(writer, coverage, 1, tuples);
            int machine = writer.Position;
            writer.U32(7).U32(0).U32(0).U32(0).U32(0);

            // Classes: 4 for A and T, 5 for V and o, 6 for marks.
            writer.SetU32(machine + 4, writer.Position - machine);
            ClassLookup(writer, [.. Pairs([LetterA, LetterT], 4), .. Pairs([LetterV, LetterO], 5), .. Pairs(Marks, 6)]);

            // States 0 and 1 alike; entries: 0 nothing, 1 push, 2 push and kern by values 0, 3 reset, 4 push and
            // stay, kerning by values 2.
            writer.SetU32(machine + 8, writer.Position - machine);
            for (int state = 0; state < 2; state++)
            {
                writer.U16(0).U16(0).U16(0).U16(0).U16(1).U16(2).U16(4);
            }

            writer.SetU32(machine + 12, writer.Position - machine);
            writer.U16(0).U16(0).U16(NoAction);
            writer.U16(0).U16(Push).U16(NoAction);
            writer.U16(0).U16(Push).U16(0);
            writer.U16(0).U16(0x2000).U16(NoAction);
            writer.U16(1).U16(Push | DontAdvanceFlag).U16(4);
            writer.Align();
            writer.SetU32(machine + 16, writer.Position - machine);
            int width = Math.Max(1, tuples);
            foreach (int value in (int[])[-50, -101, 30, -77, 0])
            {
                for (int tuple = 0; tuple < width; tuple++)
                {
                    writer.U16(value + tuple);
                }
            }

            Finish(writer, start);
        }

        // Format 2: left and right classes, their sum the index of the value.
        private void Classes(TableWriter writer, uint coverage)
        {
            int start = Header(writer, coverage, 2, 0);
            writer.U32(3 * 2).U32(0).U32(0).U32(0);
            writer.SetU32(start + 16, writer.Position - start);
            ClassLookup(writer, [.. Pairs([LetterA, LetterV], 3), .. Pairs([LetterT], 6)]);
            writer.SetU32(start + 20, writer.Position - start);
            ClassLookup(writer, [.. Pairs([LetterV, LetterA], 1), .. Pairs([LetterO, LetterE, Comma], 2)]);
            writer.SetU32(start + 24, writer.Position - start);
            foreach (int value in (int[])[0, 0, 0, 0, -70, -20, 0, -15, -130])
            {
                writer.U16(value);
            }

            Finish(writer, start);
        }

        // Format 4: a base marked, then each mark after it attached by the action's type.
        private void Anchors(TableWriter writer, int type, uint coverage)
        {
            int start = Header(writer, coverage, 4, 0);
            int machine = writer.Position;
            writer.U32(6).U32(0).U32(0).U32(0).U32(0);
            writer.SetU32(machine + 4, writer.Position - machine);
            ClassLookup(writer, [.. Pairs(Bases, 4), .. Pairs(Marks, 5)]);
            writer.SetU32(machine + 8, writer.Position - machine);
            for (int state = 0; state < 2; state++)
            {
                writer.U16(0).U16(0).U16(0).U16(0).U16(1).U16(2);
            }

            writer.SetU32(machine + 12, writer.Position - machine);
            writer.U16(0).U16(0).U16(NoAction);
            writer.U16(0).U16(MarkFlag).U16(NoAction);
            writer.U16(0).U16(0).U16(1);
            writer.Align();
            int data = writer.Position - machine;
            writer.SetU32(machine + 16, ((uint)type << 30) | (uint)data);
            foreach (int value in (int[])[0, 1, 1, 0, 300, 620, 40, -15])
            {
                writer.U16(value);
            }

            Finish(writer, start);
        }

        // Format 6: a row for each left glyph and a column for each right, values short or long.
        private void RowsAndColumns(TableWriter writer, bool valuesAreLong)
        {
            int start = Header(writer, 0, 6, 0);
            int size = valuesAreLong ? 4 : 2;
            writer.U32(valuesAreLong ? 1 : 0).U16(2).U16(3).U32(0).U32(0).U32(0).U32(0);
            writer.SetU32(start + 20, writer.Position - start);
            Lookup(writer, [.. Pairs([LetterA, LetterV], 0), .. Pairs([LetterT], 3)], size);
            writer.SetU32(start + 24, writer.Position - start);
            Lookup(
                writer,
                [.. Pairs([LetterV], 0), .. Pairs([LetterA, Period], 1), .. Pairs([LetterO, LetterE], 2)],
                size);
            writer.SetU32(start + 28, writer.Position - start);
            foreach (int value in (int[])[-60, -25, 0, -10, -45, -125])
            {
                if (valuesAreLong)
                {
                    writer.U32(value);
                }
                else
                {
                    writer.U16(value);
                }
            }

            Finish(writer, start);
        }

        // ankr: two anchors for each base and one for each mark.
        private byte[] AnchorPoints()
        {
            var writer = new TableWriter();
            writer.U16(0).U16(0).U32(12).U32(0);
            Lookup(writer, [.. Pairs(Bases, 0), .. Pairs(Marks, 12)], 2);
            writer.Align();
            writer.SetU32(8, writer.Position);
            writer.U32(2).U16(250).U16(700).U16(260).U16(-20);
            writer.U32(1).U16(-5).U16(480);
            return writer.ToArray();
        }

        private static (int Glyph, int Value)[] Pairs(int[] glyphs, int value)
        {
            return [.. glyphs.Select(glyph => (glyph, value))];
        }

        private static void ClassLookup(TableWriter writer, (int Glyph, int Value)[] classes)
        {
            Lookup(writer, classes, 2);
        }

        // A format 6 lookup: glyph and value, sorted by glyph.
        private static void Lookup(TableWriter writer, (int Glyph, int Value)[] values, int valueSize)
        {
            (int Glyph, int Value)[] units = [.. values.DistinctBy(unit => unit.Glyph).OrderBy(unit => unit.Glyph)];
            int unitSize = 2 + valueSize;
            int selector = (int)Math.Log2(Math.Max(1, units.Length));
            int range = unitSize * (1 << selector);
            writer.U16(6).U16(unitSize).U16(units.Length).U16(range).U16(selector)
                .U16((unitSize * units.Length) - range);
            foreach ((int glyph, int value) in units)
            {
                writer.U16(glyph);
                if (valueSize == 4)
                {
                    writer.U32(value);
                }
                else
                {
                    writer.U16(value);
                }
            }
        }

        private static int Glyph(FontFace face, int code)
        {
            return (int)face.GlyphIndex((uint)code);
        }
    }

    /// <summary>Big-endian bytes of a table, written in order and patched where an offset is known later.</summary>
    private sealed class TableWriter
    {
        private readonly List<byte> _bytes = [];

        public int Position => _bytes.Count;

        public TableWriter U16(int value)
        {
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)value);
            return this;
        }

        public TableWriter U32(long value)
        {
            U16((int)(value >> 16));
            return U16((int)value);
        }

        public void SetU32(int at, long value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
            for (int i = 0; i < 4; i++)
            {
                _bytes[at + i] = bytes[i];
            }
        }

        public void Align()
        {
            while (_bytes.Count % 4 != 0)
            {
                _bytes.Add(0);
            }
        }

        public byte[] ToArray()
        {
            return [.. _bytes];
        }
    }
}
