// Fuzzes the C# port of FreeType 2.14.3's auto-hinter (src/autofit) with made-up outlines (FreeType License;
// David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

public partial class AutoHinterTests
{
    /// <summary>
    /// The characters a fuzzed font can map: the Latin, CJK and Indic standard characters, the digits, and blue
    /// zone characters of Latin and CJK, so every writing system's metrics are worked out from fuzzed outlines.
    /// </summary>
    private static readonly uint[] FuzzedCharacters =
    [
        '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', 'C', 'E', 'H', 'L', 'O', 'T', 'Z', 'b', 'c', 'd', 'e',
        'f', 'g', 'h', 'j', 'k', 'l', 'm', 'o', 'p', 'q', 'r', 's', 'x', 'y', 'z', 0x0B13, 0x0F40, 0x4E2A,
        0x4E3A, 0x4E3B, 0x4EBA, 0x4ED6, 0x4EEC, 0x56D7, 0x540C, 0x7530, 0x519B,
    ];

    private static readonly int[] FuzzedSizes = [7, 16, 41];

    [Test]
    public async Task MadeUpOutlinesAreHintedWithoutFailing()
    {
        Oracle.Require();
        List<byte[]> seeds = [EncodeSeed(FontPath("NotoSans-Regular.ttf"), "oOH0xmgp")];
        string cjk = "/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc";
        if (File.Exists(cjk))
        {
            seeds.Add(EncodeSeed(cjk, "田囗他们个为o"));
        }

        string tibetan = "/usr/share/fonts/jomolhari-fonts/Jomolhari-alpha3c-0605331.ttf";
        if (File.Exists(tibetan))
        {
            seeds.Add(EncodeSeed(tibetan, "ཀo0"));
        }

        // The seeds reach the writing systems they're made for, so the mutations start from hinted glyphs.
        var reached = new HashSet<WritingSystem>();
        foreach (byte[] seed in seeds)
        {
            var font = FuzzedFont.Read(seed);
            var hinter = new AutoHinter(font);
            var outline = new GlyphOutline();
            long scale = ScaleOf(16 * 64, font.UnitsPerEm);
            for (uint glyph = 1; glyph < font.GlyphCount; glyph++)
            {
                if (hinter.LoadGlyph(glyph, scale, scale, outline))
                {
                    reached.Add(hinter.WritingSystemOf(glyph));
                }
            }
        }

        Console.WriteLine($"the seeds are hinted as {string.Join(", ", reached.Order())}");
        await Assert.That(reached).Contains(WritingSystem.Latin);
        FuzzResult result = Fuzz.Run("autohinter", HintFuzzedFont, seeds, TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} made-up fonts hinted");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    /// <summary>Every glyph of the font the input makes, hinted at a few sizes and slanted.</summary>
    private static void HintFuzzedFont(ReadOnlySpan<byte> input)
    {
        var font = FuzzedFont.Read(input);
        var hinter = new AutoHinter(font);
        var unscaled = new GlyphOutline();
        var hinted = new GlyphOutline();
        foreach (int size in FuzzedSizes)
        {
            long scale = ScaleOf(size * 64, font.UnitsPerEm);
            for (uint glyph = 0; glyph < font.GlyphCount; glyph++)
            {
                if (!hinter.LoadGlyph(glyph, scale, scale, hinted))
                {
                    continue;
                }

                AutoHinter.Transform(hinted, 0x10000, 0x3333, 0, 0x10000, 21, 0);
                if (!font.LoadUnscaled(glyph, unscaled) || unscaled.PointCount != hinted.PointCount)
                {
                    throw new InvalidOperationException($"glyph {glyph} lost or gained points");
                }

                if (!hinted.IsValid())
                {
                    throw new InvalidOperationException($"glyph {glyph} was hinted into an invalid outline");
                }
            }
        }
    }

    /// <summary>FT_DivFix as FT_Set_Char_Size uses it for a scale, in 64-bit arithmetic.</summary>
    private static long ScaleOf(long value, long divisor) => ((value << 16) + (divisor / 2)) / divisor;

    /// <summary>
    /// The input format of <see cref="FuzzedFont"/>, written from a real font's glyphs: each character's glyph,
    /// one after another from glyph 1, with the font's em.
    /// </summary>
    private static byte[] EncodeSeed(string path, string characters)
    {
        using Oracle.FreeTypeFace face = Oracle.FreeTypeFace.Open(File.ReadAllBytes(path))!;
        int[] codes = [.. characters.EnumerateRunes().Select(rune => rune.Value)];
        var bytes = new List<byte> { (byte)codes.Length };
        AppendInt16(bytes, face.UnitsPerEm);
        bytes.Add(1);
        foreach (uint character in FuzzedCharacters)
        {
            int index = Array.IndexOf(codes, (int)character);
            bytes.Add((byte)(index + 1));
        }

        // Five bytes kept for later, then an empty glyph 0.
        bytes.AddRange(new byte[5 + 4]);
        var outline = new GlyphOutline();
        foreach (int code in codes)
        {
            if (!face.LoadUnscaled(face.GlyphOf((uint)code), outline) || outline.PointCount > 255)
            {
                outline.Resize(0, 0);
            }

            bytes.Add((byte)outline.PointCount);
            bytes.Add((byte)outline.ContourCount);
            AppendInt16(bytes, (int)outline.Metrics.HoriAdvance);
            for (int contour = 0; contour < outline.ContourCount; contour++)
            {
                bytes.Add((byte)outline.ContourEnds[contour]);
            }

            for (int point = 0; point < outline.PointCount; point++)
            {
                AppendInt16(bytes, (int)outline.X[point]);
                AppendInt16(bytes, (int)outline.Y[point]);
                bytes.Add(outline.Tags[point]);
            }
        }

        return [.. bytes];
    }

    private static void AppendInt16(List<byte> bytes, int value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }

    /// <summary>
    /// A font made from fuzz input: a glyph count, an em, whether it has a Unicode map, the glyph each of
    /// <see cref="FuzzedCharacters"/> maps to, then each glyph from glyph 0 as a point count, a contour count, an
    /// advance, the contour ends and the points (x, y and tag). What the input runs out before is 0. A glyph whose
    /// contours don't end in order at its last point can't be loaded, as a font's loader would refuse it.
    /// </summary>
    private sealed class FuzzedFont(
        int unitsPerEm, bool hasUnicodeMap, GlyphOutline[] glyphs, (uint Character, uint Glyph)[] map) : IHintingFont
    {
        private readonly GlyphOutline[] _glyphs = glyphs;
        private readonly (uint Character, uint Glyph)[] _map = map;

        public int UnitsPerEm { get; } = unitsPerEm;

        public int GlyphCount => _glyphs.Length;

        public bool HasUnicodeMap { get; } = hasUnicodeMap;

        public static FuzzedFont Read(ReadOnlySpan<byte> input)
        {
            var reader = new FuzzReader(input);
            int glyphCount = 1 + (reader.Byte() % 12);

            // FreeType opens a TrueType font only with an em of 16 to 16384 units.
            int unitsPerEm = 16 + (reader.UInt16() % 16369);
            bool hasUnicodeMap = reader.Byte() != 0;
            var map = new List<(uint, uint)>();
            foreach (uint character in FuzzedCharacters)
            {
                int glyph = reader.Byte() % glyphCount;
                if (glyph != 0)
                {
                    map.Add((character, (uint)glyph));
                }
            }

            reader.Skip(5);
            var glyphs = new GlyphOutline[glyphCount];
            for (int glyph = 0; glyph < glyphCount; glyph++)
            {
                glyphs[glyph] = ReadGlyph(ref reader);
            }

            return new FuzzedFont(unitsPerEm, hasUnicodeMap, glyphs, [.. map.OrderBy(entry => entry.Item1)]);
        }

        private static GlyphOutline ReadGlyph(ref FuzzReader reader)
        {
            var outline = new GlyphOutline();
            int points = reader.Byte();
            int contours = reader.Byte();
            int advance = reader.UInt16();
            outline.Resize(points, contours);
            for (int contour = 0; contour < contours; contour++)
            {
                outline.ContourEnds[contour] = reader.Byte();
            }

            for (int point = 0; point < points; point++)
            {
                outline.X[point] = reader.Int16();
                outline.Y[point] = reader.Int16();
                outline.Tags[point] = (byte)(reader.Byte() & 3);
            }

            outline.GetControlBox(out long xMin, out long yMin, out long xMax, out long yMax);
            outline.Metrics = new GlyphMetrics
            {
                Width = xMax - xMin,
                Height = yMax - yMin,
                HoriBearingX = xMin,
                HoriBearingY = yMax,
                HoriAdvance = advance,
                VertBearingX = xMin - (advance / 2),
                VertBearingY = yMax,
                VertAdvance = yMax - yMin,
            };
            outline.LinearHoriAdvance = advance;
            outline.LinearVertAdvance = yMax - yMin;
            outline.AdvanceX = advance;
            return outline;
        }

        public uint GlyphOf(uint character)
        {
            foreach ((uint mapped, uint glyph) in _map)
            {
                if (mapped == character)
                {
                    return glyph;
                }
            }

            return 0;
        }

        public uint NextCharacter(uint character, out uint glyph)
        {
            foreach ((uint mapped, uint mappedGlyph) in _map)
            {
                if (mapped > character)
                {
                    glyph = mappedGlyph;
                    return mapped;
                }
            }

            glyph = 0;
            return 0;
        }

        public bool LoadUnscaled(uint glyph, GlyphOutline into)
        {
            if (glyph >= (uint)_glyphs.Length || !_glyphs[glyph].IsValid())
            {
                return false;
            }

            into.CopyFrom(_glyphs[glyph]);
            return true;
        }

        public bool TryGetAdvance(uint glyph, out long advance)
        {
            advance = glyph < (uint)_glyphs.Length ? _glyphs[glyph].Metrics.HoriAdvance : 0;
            return glyph < (uint)_glyphs.Length;
        }
    }

    /// <summary>Reads big-endian values from fuzz input, 0 past its end.</summary>
    private ref struct FuzzReader(ReadOnlySpan<byte> input)
    {
        private readonly ReadOnlySpan<byte> _input = input;
        private int _position;

        public int Byte() => _position < _input.Length ? _input[_position++] : 0;

        public int UInt16() => (Byte() << 8) | Byte();

        public int Int16() => (short)UInt16();

        public void Skip(int count) => _position += count;
    }
}
