using System.Buffers.Binary;
using System.Diagnostics;
using CushtyUI.Text.Fonts;
using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Hostile instructions: a font's programs and glyph programs mutated, and programs written to loop, recurse and
/// overflow, must end in a bounded time rather than hang or throw.
/// </summary>
public partial class InstructionHinterTests
{
    // The opcodes the hand-written programs use, by the spec's names.
    private const byte PUSHB_1 = 0xB0;
    private const byte PUSHB_2 = 0xB1;
    private const byte PUSHW_1 = 0xB8;
    private const byte JMPR = 0x1C;
    private const byte FDEF = 0x2C;
    private const byte ENDF = 0x2D;
    private const byte CALL = 0x2B;
    private const byte LOOPCALL = 0x2A;
    private const byte DUP = 0x20;
    private const byte SLOOP = 0x17;
    private const byte ALIGNRP = 0x3C;
    private const byte SHPIX = 0x38;
    private const byte RCVT = 0x45;
    private const byte WS = 0x42;
    private const byte IUP_Y = 0x30;
    private const byte FLIPPT = 0x80;

    private static readonly int[] FuzzedSizes = [7, 13, 40];

    // Each with whether it must stop with an error: those a real font can't mean do; the rest run to their end
    // within the limits, as a font may loop over points it doesn't have.
    public static IEnumerable<Func<(string, byte[], bool)>> HostilePrograms()
    {
        // A jump back to itself.
        yield return () => ("endless jump", [PUSHW_1, 0xFF, 0xFD, JMPR], true);

        // A function that calls itself.
        yield return () => ("recursion", [PUSHB_1, 0, FDEF, PUSHB_1, 0, CALL, ENDF, PUSHB_1, 0, CALL], true);

        // A loop call of an empty function as many times as a word counts, past the limit a font's size sets,
        // and of one that loops itself.
        byte[] loopCall = [PUSHB_1, 0, FDEF, ENDF, PUSHW_1, 0x7F, 0xFF, PUSHB_1, 0, LOOPCALL];
        yield return () => ("long loop call", loopCall, true);
        byte[] nested =
        [
            PUSHB_1, 0, FDEF, PUSHW_1, 0x7F, 0xFF, PUSHB_1, 1, LOOPCALL, ENDF,
            PUSHB_1, 1, FDEF, ENDF,
            PUSHW_1, 0x7F, 0xFF, PUSHB_1, 0, LOOPCALL,
        ];
        yield return () => ("nested loop calls", nested, true);

        // A stack that grows without end.
        yield return () => ("stack overflow", [PUSHB_1, 1, DUP, PUSHW_1, 0xFF, 0xFE, JMPR], true);

        // Loops over more points than there are.
        yield return () => ("long loop", [PUSHW_1, 0x7F, 0xFF, SLOOP, ALIGNRP], false);
        yield return () => ("long shift", [PUSHW_1, 0x7F, 0xFF, SLOOP, PUSHB_1, 64, SHPIX], false);
        yield return () => ("long flip", [PUSHW_1, 0x7F, 0xFF, SLOOP, FLIPPT], false);

        // Control values and storage far past their ends.
        yield return () => ("far control value", [PUSHW_1, 0x7F, 0xFF, RCVT], false);
        yield return () => ("far storage", [PUSHW_1, 0x7F, 0xFF, PUSHB_1, 1, WS], false);

        // A definition that never ends, and an end with no definition.
        yield return () => ("open definition", [PUSHB_1, 0, FDEF, PUSHB_2, 1, 2], true);
        yield return () => ("stray end", [ENDF, IUP_Y], true);
    }

    [Test]
    [MethodDataSource(nameof(HostilePrograms))]
    public async Task AHostileProgramEndsQuickly(string what, byte[] program, bool stops)
    {
        var profile = new MaximumProfile(
            MaxTwilightPoints: 16,
            MaxStorage: 8,
            MaxFunctionDefs: 64,
            MaxInstructionDefs: 0,
            MaxStackElements: 64,
            MaxSizeOfInstructions: program.Length,
            MaxComponentDepth: 1);
        var interpreter = new InstructionInterpreter(profile, controlValueCount: 4, glyphCount: 10)
        {
            PixelsPerEm = 12,
            PointSize = 12 * 64,
            Scale = 0x10000,
            UnscaledScale = 0x10000,
            StartState = GraphicsState.Default,
            WorkBudget = 10_000_000,
        };

        var clock = Stopwatch.StartNew();
        InstructionError asFontProgram = interpreter.RunFontProgram(program);
        GlyphZone points = interpreter.Points;
        points.Reserve(24, 2);
        points.PointCount = 24;
        points.ContourCount = 2;
        points.ContourEnds[0] = 9;
        points.ContourEnds[1] = 19;
        interpreter.BeginGlyph();
        interpreter.WorkBudget = 10_000_000;
        InstructionError asGlyphProgram = interpreter.RunGlyphProgram(program, program.Length);
        clock.Stop();

        Console.WriteLine($"{what}: {asFontProgram} as the font program, {asGlyphProgram} as a glyph's, "
            + $"{clock.Elapsed.TotalMilliseconds:F1} ms");
        bool stopped = asFontProgram != InstructionError.None && asGlyphProgram != InstructionError.None;
        await Assert.That(stopped).IsEqualTo(stops);
        await Assert.That(clock.Elapsed).IsLessThan(TimeSpan.FromSeconds(1));
    }

    [Test]
    public async Task MutatedFontProgramsAreRunWithoutFailing()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(FontDirectory, "NotoSans-Regular.ttf"));
        (long Offset, long Length)[] regions = TableRegions(font, ["fpgm", "prep", "cvt "]);
        byte[] seed = Gather(font, regions);
        FuzzResult result = Fuzz.Run(
            "instructions-programs",
            input => HintAll(Scatter(font, regions, input), glyphs: 40),
            [seed],
            TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} mutated font programs run");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(100);
    }

    [Test]
    public async Task MutatedGlyphProgramsAreRunWithoutFailing()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(FontDirectory, "NotoSans-Regular.ttf"));
        (long Offset, long Length)[] regions = GlyphProgramRegions(font, glyphs: 120);
        byte[] seed = Gather(font, regions);
        FuzzResult result = Fuzz.Run(
            "instructions-glyphs",
            input => HintAll(Scatter(font, regions, input), glyphs: 120),
            [seed],
            TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} sets of mutated glyph programs run, {regions.Length} glyphs each");
        result.AssertPassed();

        // Each set hints 115 glyphs: about 1,000 sets fit the time alone, but only some 50 beside other tests.
        await Assert.That(result.Inputs).IsGreaterThan(20);
    }

    [Test]
    public async Task MutatedOutlinesAreHintedWithoutFailing()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(FontDirectory, "NotoSans-Regular.ttf"));
        FontFace face = FontFace.Open(font, 0, out _)!;
        GlyphLocations locations = face.Locations;
        long start = locations.GlyphsOffset + locations.Get(font, 1, out _);
        (long Offset, long Length)[] regions = [(start, Math.Min(6000, locations.GlyphsLength - start))];
        byte[] seed = Gather(font, regions);
        FuzzResult result = Fuzz.Run(
            "instructions-outlines",
            input => HintAll(Scatter(font, regions, input), glyphs: 60),
            [seed],
            TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} mutated outlines hinted");
        result.AssertPassed();

        // Some 70 fit the time beside other tests, many more alone.
        await Assert.That(result.Inputs).IsGreaterThan(20);
    }

    // The face's first glyphs hinted at a few sizes; an outline that can't be read is refused.
    private static void HintAll(byte[] font, uint glyphs)
    {
        FontFace? face = FontFace.Open(font, 0, out _);
        InstructionHinter? hinter = face is null ? null : InstructionHinter.Create(face);
        if (hinter is null)
        {
            throw new InvalidDataException("not a face with instructions");
        }

        var outline = new GlyphOutline();
        foreach (int size in FuzzedSizes)
        {
            if (!hinter.SetSize(size * 64L))
            {
                continue;
            }

            for (uint glyph = 0; glyph < Math.Min(glyphs, face!.GlyphCount); glyph++)
            {
                hinter.LoadGlyph(glyph, outline);
            }
        }
    }

    private static (long Offset, long Length)[] TableRegions(byte[] font, string[] tags)
    {
        FontFace face = FontFace.Open(font, 0, out _)!;
        var regions = new List<(long, long)>();
        foreach (string tag in tags)
        {
            uint value = BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(tag));
            if (face.Directory!.TryFind(value, out SfntTable table))
            {
                regions.Add((table.Offset, table.Length));
            }
        }

        return [.. regions];
    }

    // The instruction bytes of the first simple glyphs, each after its contour ends and length.
    private static (long Offset, long Length)[] GlyphProgramRegions(byte[] font, uint glyphs)
    {
        FontFace face = FontFace.Open(font, 0, out _)!;
        GlyphLocations locations = face.Locations;
        var regions = new List<(long, long)>();
        for (uint glyph = 0; glyph < Math.Min(glyphs, face.GlyphCount); glyph++)
        {
            long at = locations.GlyphsOffset + locations.Get(font, glyph, out long length);
            if (length < 10)
            {
                continue;
            }

            short contours = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan((int)at));
            if (contours <= 0)
            {
                continue;
            }

            long lengthAt = at + 10 + (2 * contours);
            int instructions = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan((int)lengthAt));
            if (instructions > 0)
            {
                regions.Add((lengthAt + 2, instructions));
            }
        }

        return [.. regions];
    }

    private static byte[] Gather(byte[] font, (long Offset, long Length)[] regions)
    {
        var gathered = new List<byte>();
        foreach ((long offset, long length) in regions)
        {
            gathered.AddRange(font.AsSpan((int)offset, (int)length));
        }

        return [.. gathered];
    }

    // The font with the regions filled from the input in turn, as far as it goes; the rest of each is left.
    private static byte[] Scatter(byte[] font, (long Offset, long Length)[] regions, ReadOnlySpan<byte> input)
    {
        byte[] copy = (byte[])font.Clone();
        int taken = 0;
        foreach ((long offset, long length) in regions)
        {
            int count = (int)Math.Min(length, input.Length - taken);
            if (count <= 0)
            {
                break;
            }

            input.Slice(taken, count).CopyTo(copy.AsSpan((int)offset));
            taken += count;
        }

        return copy;
    }
}
