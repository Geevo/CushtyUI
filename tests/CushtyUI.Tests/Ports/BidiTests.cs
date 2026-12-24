using System.Globalization;
using System.Runtime.InteropServices;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# bidirectional algorithm (CushtyUI.Text.Unicode.BidiResolver) against Unicode's conformance tests and
/// against SheenBidi, the library it takes the place of.
/// </summary>
public class BidiTests
{
    private const uint LastCodePoint = 0x10FFFF;

    // Removed by rule X9: the conformance files write its level as x.
    private const sbyte NoLevel = -1;

    // SBBidiType's numbering, from 1.
    private static readonly BidiClass[] SheenBidiTypes =
    [
        default, BidiClass.LeftToRight, BidiClass.RightToLeft, BidiClass.ArabicLetter, BidiClass.BoundaryNeutral,
        BidiClass.NonspacingMark, BidiClass.ArabicNumber, BidiClass.EuropeanNumber, BidiClass.EuropeanTerminator,
        BidiClass.EuropeanSeparator, BidiClass.CommonSeparator, BidiClass.WhiteSpace, BidiClass.SegmentSeparator,
        BidiClass.ParagraphSeparator, BidiClass.OtherNeutral, BidiClass.LeftToRightIsolate,
        BidiClass.RightToLeftIsolate, BidiClass.FirstStrongIsolate, BidiClass.PopDirectionalIsolate,
        BidiClass.LeftToRightEmbedding, BidiClass.RightToLeftEmbedding, BidiClass.LeftToRightOverride,
        BidiClass.RightToLeftOverride, BidiClass.PopDirectionalFormat,
    ];

    // The classes as the data files abbreviate them, in BidiClass's order.
    private static readonly string[] ClassAbbreviations =
    [
        "L", "R", "AL", "EN", "ES", "ET", "AN", "CS", "NSM", "BN", "B", "S", "WS", "ON",
        "LRE", "LRO", "RLE", "RLO", "PDF", "LRI", "RLI", "FSI", "PDI",
    ];

    [Test]
    public async Task EveryCodePointsClassIsSheenBidis()
    {
        Oracle.Require();

        var differences = new Differences("Bidi_Class, the generated table against SheenBidi");
        for (uint codePoint = 0; codePoint <= LastCodePoint; codePoint++)
        {
            BidiClass oracle = SheenBidiTypes[Oracle.SheenBidi.BidiType(codePoint)];
            differences.Compare(new CodePoint(codePoint), (int)BidiResolver.ClassOf(codePoint), (int)oracle);
        }

        differences.AssertNone();
        await Assert.That(BidiResolver.UnicodeVersion).IsEqualTo("17.0.0");
    }

    /// <summary>BidiTest.txt: every sequence of classes up to a length, in each paragraph direction it lists.</summary>
    [Test]
    public async Task PassesBidiTest()
    {
        string path = Corpus.Require("ucd/BidiTest.txt");
        var resolver = new BidiResolver();
        var differences = new Differences("BidiTest.txt");
        var classes = new List<BidiClass>();
        sbyte[] expectedLevels = [];
        int[] expectedOrder = [];
        var levels = new sbyte[64];
        var order = new List<int>();
        int lineNumber = 0;

        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.StartsWith("@Levels:", StringComparison.Ordinal))
            {
                expectedLevels = ParseLevels(line.AsSpan("@Levels:".Length));
                continue;
            }

            if (line.StartsWith("@Reorder:", StringComparison.Ordinal))
            {
                expectedOrder = ParseNumbers(line.AsSpan("@Reorder:".Length));
                continue;
            }

            if (line[0] == '@')
            {
                continue;
            }

            int semicolon = line.IndexOf(';');
            classes.Clear();
            foreach (Range part in SplitOnSpaces(line.AsSpan(0, semicolon)))
            {
                classes.Add(ParseClass(line.AsSpan(0, semicolon)[part]));
            }

            int directions = int.Parse(line.AsSpan(semicolon + 1), CultureInfo.InvariantCulture);
            ReadOnlySpan<BidiClass> paragraph = CollectionsMarshal.AsSpan(classes);
            if (levels.Length < paragraph.Length)
            {
                levels = new sbyte[paragraph.Length * 2];
            }

            for (int bit = 0; bit < 3; bit++)
            {
                if ((directions & (1 << bit)) == 0)
                {
                    continue;
                }

                // Bit 0 is the first strong character's direction, bit 1 left to right, bit 2 right to left.
                var direction = (BidiDirection)bit;
                Span<sbyte> resolved = levels.AsSpan(0, paragraph.Length);
                sbyte baseLevel = resolver.ResolveClasses(paragraph, direction, resolved);
                BidiResolver.ResetLineEnds(paragraph, resolved, baseLevel);
                MarkRemoved(paragraph, resolved);
                VisualOrder(resolved, order);

                var input = new FileLine(lineNumber, direction);
                differences.Compare<FileLine, sbyte>(input, resolved, expectedLevels);
                differences.Compare<FileLine, int>(input, CollectionsMarshal.AsSpan(order), expectedOrder);
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(1_000_000);
    }

    /// <summary>BidiCharacterTest.txt: real characters, so brackets are paired and paragraph levels checked.</summary>
    [Test]
    public async Task PassesBidiCharacterTest()
    {
        string path = Corpus.Require("ucd/BidiCharacterTest.txt");
        var resolver = new BidiResolver();
        var differences = new Differences("BidiCharacterTest.txt");
        var classes = new List<BidiClass>();
        var order = new List<int>();
        int lineNumber = 0;

        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = line.Split(';');
            uint[] text = ParseCodePoints(fields[0]);
            BidiDirection direction = fields[1] switch
            {
                "0" => BidiDirection.LeftToRight,
                "1" => BidiDirection.RightToLeft,
                _ => BidiDirection.FirstStrong,
            };
            sbyte expectedBaseLevel = sbyte.Parse(fields[2], CultureInfo.InvariantCulture);
            sbyte[] expectedLevels = ParseLevels(fields[3]);
            int[] expectedOrder = ParseNumbers(fields[4]);

            var levels = new sbyte[text.Length];
            int length = resolver.ResolveParagraph(text, direction, levels, out sbyte baseLevel);
            classes.Clear();
            foreach (uint codePoint in text)
            {
                classes.Add(BidiResolver.ClassOf(codePoint));
            }

            ReadOnlySpan<BidiClass> paragraph = CollectionsMarshal.AsSpan(classes);
            BidiResolver.ResetLineEnds(paragraph, levels, baseLevel);
            MarkRemoved(paragraph, levels);
            VisualOrder(levels, order);

            var input = new FileLine(lineNumber, direction);
            differences.Compare(input, length, text.Length);
            differences.Compare(input, baseLevel, expectedBaseLevel);
            differences.Compare<FileLine, sbyte>(input, levels, expectedLevels);
            differences.Compare<FileLine, int>(input, CollectionsMarshal.AsSpan(order), expectedOrder);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(300_000);
    }

    // Characters of every class, the brackets and their canonical twins, and each kind of paragraph end.
    private static readonly uint[] Alphabet =
    [
        'a', 'b', 'Z', '1', '2', 0x05D0, 0x05D1, 0x0627, 0x0628, 0x0661, 0x0662, ',', '.', ':', '+', '-', '$', '%',
        ' ', ' ', '\t', '\n', '\r', 0x2029, 0x0085, 0x001F, '(', ')', '[', ']', '{', '}', 0x2329, 0x232A, 0x3008,
        0x3009, 0x0300, 0x064B, 0x00AD, 0x200B, 0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068,
        0x2069, 0x200E, 0x200F, 0x061C, '!', '"', 0x1F600,
    ];

    /// <summary>
    /// The levels SheenBidi gives, for the conformance file's texts and for random ones, paragraph by paragraph
    /// as the text shaper asks for them: the first paragraph's direction from its first strong character, the
    /// rest following the first.
    /// </summary>
    [Test]
    public async Task LevelsAreSheenBidisParagraphByParagraph()
    {
        Oracle.Require();
        string path = Corpus.Require("ucd/BidiCharacterTest.txt");
        var resolver = new BidiResolver();
        var differences = new Differences("levels, the port against SheenBidi");

        foreach (string line in File.ReadLines(path))
        {
            if (line.Length > 0 && line[0] != '#')
            {
                CompareWithSheenBidi(resolver, ParseCodePoints(line.AsSpan(0, line.IndexOf(';'))), differences);
            }
        }

        const int RandomTexts = 200_000;
        const int LongestText = 48;
        var random = new Random(9);
        var text = new uint[LongestText];
        for (int sample = 0; sample < RandomTexts; sample++)
        {
            int length = 1 + random.Next(LongestText);
            for (int index = 0; index < length; index++)
            {
                text[index] = Alphabet[random.Next(Alphabet.Length)];
            }

            CompareWithSheenBidi(resolver, text.AsSpan(0, length), differences);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(RandomTexts);

        // Seen in 448 of the 200,000 random texts. None would mean SheenBidi has changed, and the note with it.
        await Assert.That(s_sheenBidiEndOfSequence).IsEqualTo(448);
    }

    // A text the two disagree on is cut down, a character at a time, to the shortest that they still disagree
    // on: that is what the failure shows.
    private static void CompareWithSheenBidi(BidiResolver resolver, ReadOnlySpan<uint> text, Differences differences)
    {
        if (Agree(resolver, text))
        {
            differences.Same();
            return;
        }

        uint[] smallest = text.ToArray();
        bool shortened = true;
        while (shortened)
        {
            shortened = false;
            for (int index = 0; index < smallest.Length; index++)
            {
                uint[] without = [.. smallest.AsSpan(0, index), .. smallest.AsSpan(index + 1)];
                if (without.Length > 0 && !Agree(resolver, without))
                {
                    smallest = without;
                    shortened = true;
                    break;
                }
            }
        }

        if (EndsASequenceOfSeveralRunsInAnIsolate(smallest))
        {
            differences.Same();
            s_sheenBidiEndOfSequence++;
            return;
        }

        CompareParagraphs(resolver, smallest, differences);
    }

    // How many texts SheenBidi resolved its own way, below.
    private static int s_sheenBidiEndOfSequence;

    // Where SheenBidi 3.0.0 leaves the standard. Rule X10 takes the level after an isolating run sequence as the
    // paragraph's when the sequence ends in an isolate initiator with no matching pop. SheenBidi does so for a
    // sequence of one level run, but for one that an earlier isolate joined from several it takes the level of
    // the character after, the isolate's content: in FSI SPACE PDI Z RLM RLI Z, left to right, the RLI is a
    // neutral between RLM and the paragraph's left to right, so level 0, and SheenBidi gives 1. The port follows
    // the standard, as Unicode's reference implementation does, so a text is passed over when its shortest
    // disagreeing form has a matched isolate and then an unmatched initiator.
    private static bool EndsASequenceOfSeveralRunsInAnIsolate(ReadOnlySpan<uint> text)
    {
        int open = 0;
        bool matchedBefore = false;
        foreach (uint codePoint in text)
        {
            BidiClass bidiClass = BidiResolver.ClassOf(codePoint);
            bool initiator = bidiClass is BidiClass.LeftToRightIsolate or BidiClass.RightToLeftIsolate
                or BidiClass.FirstStrongIsolate;
            if (initiator)
            {
                open++;
            }
            else if (bidiClass == BidiClass.PopDirectionalIsolate && open > 0)
            {
                open--;
                matchedBefore = true;
            }
            else if (bidiClass == BidiClass.ParagraphSeparator)
            {
                open = 0;
                matchedBefore = false;
            }
        }

        return matchedBefore && open > 0;
    }

    private static bool Agree(BidiResolver resolver, ReadOnlySpan<uint> text)
    {
        var probe = new Differences("probe");
        CompareParagraphs(resolver, text, probe);
        return probe.Count == 0;
    }

    private static void CompareParagraphs(BidiResolver resolver, ReadOnlySpan<uint> text, Differences differences)
    {
        Span<sbyte> levels = stackalloc sbyte[text.Length];
        Span<sbyte> oracleLevels = stackalloc sbyte[text.Length];
        var direction = BidiDirection.FirstStrong;
        byte oracleRequest = Oracle.SheenBidi.LevelDefaultLeftToRight;
        int at = 0;
        while (at < text.Length)
        {
            int oracleLength = Oracle.SheenBidi.ResolveParagraph(
                text, at, oracleRequest, oracleLevels, out sbyte oracleBaseLevel);
            int length = resolver.ResolveParagraph(text[at..], direction, levels, out sbyte baseLevel);

            var input = new TextAt(text.ToArray(), at);
            differences.Compare(input, length, oracleLength);
            differences.Compare(input, baseLevel, oracleBaseLevel);
            if (length != oracleLength || length == 0)
            {
                return;
            }

            differences.Compare<TextAt, sbyte>(input, levels[..length], oracleLevels[..length]);
            if (at == 0)
            {
                direction = baseLevel == 1 ? BidiDirection.RightToLeft : BidiDirection.LeftToRight;
                oracleRequest = (byte)oracleBaseLevel;
            }

            at += length;
        }
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task ResolvingAParagraphAllocatesNothingOnceTheResolverHasSeenItsLength()
    {
        uint[] text =
        [
            'a', ' ', '(', 0x05D0, 0x05D1, ' ', '1', '2', ',', '3', ')', ' ', 0x2067, 0x0627, 0x0628, 0x064B, 0x2069,
            ' ', '[', 'b', ']', 0x202B, 'c', 0x202C, '.', '\n',
        ];
        var levels = new sbyte[text.Length];
        var resolver = new BidiResolver();
        resolver.ResolveParagraph(text, BidiDirection.FirstStrong, levels, out _);

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int resolved = 0;
        for (int round = 0; round < 1_000; round++)
        {
            resolved += resolver.ResolveParagraph(text, BidiDirection.FirstStrong, levels, out _);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(resolved).IsEqualTo(text.Length * 1_000);
        await Assert.That(allocated).IsEqualTo(0L);
    }

    [Test]
    public async Task AnyCodePointsResolveWithoutAnErrorOrALongWait()
    {
        byte[] seed = MemoryMarshal.AsBytes(Alphabet.AsSpan()).ToArray();
        var resolver = new BidiResolver();
        FuzzResult result = Fuzz.Run(
            "bidi",
            input =>
            {
                ReadOnlySpan<uint> text = MemoryMarshal.Cast<byte, uint>(input);
                var levels = new sbyte[text.Length];
                int at = 0;
                while (at < text.Length)
                {
                    at += resolver.ResolveParagraph(text[at..], BidiDirection.FirstStrong, levels, out _);
                }
            },
            [seed, Nested(0x2067, 400), Nested(0x202B, 400), Nested('(', 400)],
            TimeSpan.FromSeconds(2));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    // The same opener many times over, then a letter: deeper than the algorithm's limits.
    private static byte[] Nested(uint opener, int depth)
    {
        var text = new uint[depth + 1];
        text.AsSpan(0, depth).Fill(opener);
        text[depth] = 0x05D0;
        return MemoryMarshal.AsBytes(text.AsSpan()).ToArray();
    }

    private readonly record struct FileLine(int Line, BidiDirection Direction)
    {
        public override string ToString()
        {
            return $"line {Line}, {Direction}";
        }
    }

    private readonly record struct TextAt(uint[] Text, int Offset)
    {
        public override string ToString()
        {
            return $"[{string.Join(' ', Text.Select(codePoint => codePoint.ToString("X4")))}] from {Offset}";
        }
    }

    private static void MarkRemoved(ReadOnlySpan<BidiClass> classes, Span<sbyte> levels)
    {
        for (int index = 0; index < classes.Length; index++)
        {
            if (BidiResolver.IsRemoved(classes[index]))
            {
                levels[index] = NoLevel;
            }
        }
    }

    // Rule L2: from the highest level down to the lowest odd one, each run at or above the level is reversed.
    private static void VisualOrder(ReadOnlySpan<sbyte> levels, List<int> order)
    {
        order.Clear();
        int highest = 0;
        int lowestOdd = int.MaxValue;
        for (int index = 0; index < levels.Length; index++)
        {
            if (levels[index] == NoLevel)
            {
                continue;
            }

            order.Add(index);
            highest = Math.Max(highest, levels[index]);
            if ((levels[index] & 1) != 0)
            {
                lowestOdd = Math.Min(lowestOdd, levels[index]);
            }
        }

        for (int level = highest; level >= lowestOdd; level--)
        {
            int start = 0;
            while (start < order.Count)
            {
                if (levels[order[start]] < level)
                {
                    start++;
                    continue;
                }

                int end = start;
                while (end < order.Count && levels[order[end]] >= level)
                {
                    end++;
                }

                order.Reverse(start, end - start);
                start = end;
            }
        }
    }

    private static BidiClass ParseClass(ReadOnlySpan<char> abbreviation)
    {
        for (int index = 0; index < ClassAbbreviations.Length; index++)
        {
            if (abbreviation.SequenceEqual(ClassAbbreviations[index]))
            {
                return (BidiClass)index;
            }
        }

        throw new InvalidDataException($"'{abbreviation}' is not a bidi class");
    }

    private static List<Range> SplitOnSpaces(ReadOnlySpan<char> text)
    {
        var parts = new List<Range>();
        int at = 0;
        while (at < text.Length)
        {
            if (char.IsWhiteSpace(text[at]))
            {
                at++;
                continue;
            }

            int end = at;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            parts.Add(at..end);
            at = end;
        }

        return parts;
    }

    private static sbyte[] ParseLevels(ReadOnlySpan<char> text)
    {
        List<Range> parts = SplitOnSpaces(text);
        var levels = new sbyte[parts.Count];
        for (int index = 0; index < parts.Count; index++)
        {
            ReadOnlySpan<char> part = text[parts[index]];
            levels[index] = part is "x" ? NoLevel : sbyte.Parse(part, CultureInfo.InvariantCulture);
        }

        return levels;
    }

    private static int[] ParseNumbers(ReadOnlySpan<char> text)
    {
        List<Range> parts = SplitOnSpaces(text);
        var numbers = new int[parts.Count];
        for (int index = 0; index < parts.Count; index++)
        {
            numbers[index] = int.Parse(text[parts[index]], CultureInfo.InvariantCulture);
        }

        return numbers;
    }

    private static uint[] ParseCodePoints(ReadOnlySpan<char> text)
    {
        List<Range> parts = SplitOnSpaces(text);
        var codePoints = new uint[parts.Count];
        for (int index = 0; index < parts.Count; index++)
        {
            codePoints[index] = uint.Parse(text[parts[index]], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return codePoints;
    }
}
