using System.Globalization;
using CushtyUI.Text.Unicode;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# line and word breakers (CushtyUI.Text.Unicode) against Unicode's conformance tests and against
/// libunibreak, the library they take the place of.
/// </summary>
public class BreakTests
{
    private const char BreakMark = '÷';
    private const char NoBreakMark = '×';

    // A conformance line: ÷ or × before each code point and after the last, then a comment.
    private static (uint[] Text, byte[] BreakAfter) ParseBreakTest(string line)
    {
        int comment = line.IndexOf('#');
        ReadOnlySpan<char> marks = comment >= 0 ? line.AsSpan(0, comment) : line;
        var text = new List<uint>();
        var breakAfter = new List<byte>();
        bool first = true;
        foreach (Range part in marks.Split(' '))
        {
            ReadOnlySpan<char> token = marks[part].Trim();
            if (token.IsEmpty)
            {
                continue;
            }

            if (token[0] is BreakMark or NoBreakMark)
            {
                if (!first)
                {
                    breakAfter.Add((byte)(token[0] == BreakMark ? 1 : 0));
                }

                first = false;
                continue;
            }

            text.Add(uint.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        return ([.. text], [.. breakAfter]);
    }

    private readonly record struct FileLine(int Line, string Text)
    {
        public override string ToString()
        {
            return $"line {Line} ({Text.Trim()})";
        }
    }

    [Test]
    public async Task PassesLineBreakTest()
    {
        string path = Corpus.Require("ucd/auxiliary/LineBreakTest.txt");
        var breaker = new LineBreaker();
        var differences = new Differences("LineBreakTest.txt", shown: 80);
        int lineNumber = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            (uint[] text, byte[] expected) = ParseBreakTest(line);
            var breaks = new byte[text.Length];
            breaker.FindBreaks(text, breaks);
            for (int index = 0; index < breaks.Length; index++)
            {
                bool mayBreak = breaks[index] is LineBreaker.Mandatory or LineBreaker.Allowed;
                breaks[index] = (byte)(mayBreak ? 1 : 0);
            }

            var input = new FileLine(lineNumber, line[..line.IndexOf('#')]);
            differences.Compare<FileLine, byte>(input, breaks, expected);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(19_000);
    }

    [Test]
    public async Task PassesWordBreakTest()
    {
        string path = Corpus.Require("ucd/auxiliary/WordBreakTest.txt");
        var breaker = new WordBreaker();
        var differences = new Differences("WordBreakTest.txt");
        int lineNumber = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            (uint[] text, byte[] expected) = ParseBreakTest(line);
            var breaks = new byte[text.Length];
            breaker.FindBreaks(text, breaks);

            var input = new FileLine(lineNumber, line[..line.IndexOf('#')]);
            differences.Compare<FileLine, byte>(input, breaks, expected);
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(1_800);
    }

    // Letters of several scripts, digits, the punctuation the rules single out, and the controls.
    private static readonly string[] Alphabet =
    [
        "a", "b", "Z", "é", "1", "2", " ", " ", " ", "\n", "\r", "\t", " ", "­", "​", ".", ",", ";",
        ":", "!", "?", "-", "'", "\"", "(", ")", "[", "]", "/", "%", "$", "+", "=", "_", "–", "—",
        "…", "“", "”", "‘", "’", "«", "»", "א", "ا", "中", "あ",
        "カ", "가", "ก", "क", "्", "́", "‍", "\U0001F600", "\U0001F44D",
        "\U0001F3FD", "\U0001F1E9", "\U0001F1EA",
    ];

    // What libunibreak says after a text's last character unless it is a line end: the caller decides. The
    // breaker gives rule LB3's answer, a mandatory break, and CushtyUI's layout asks only whether a break is allowed.
    private const byte UniBreakIndeterminate = 4;

    // Characters whose line breaking rules are not Unicode 15.0's any more, which libunibreak 6.1 still follows:
    // quotation marks (LB15a, LB15b, LB19a), prefixes, postfixes and the solidus round brackets and digits (LB25),
    // hyphens at a word's start (LB20a), a tab or soft hyphen after Hebrew (LB21a), Devanagari's virama (LB28a)
    // and the joiner. A text is compared only without them; with them the two differ in hundreds of ways.
    private static readonly string[] ChangedSince15 =
    [
        "‘", "’", "“", "”", "«", "»", "\"", "'", "$", "%", "+", "/", "-", "–",
        "\t", "­", "א", "क", "्", "‍",
    ];

    private const int RandomTexts = 100_000;
    private const int LongestText = 24;

    private static string[] RandomParts(Random random, string[] alphabet)
    {
        var parts = new string[1 + random.Next(LongestText)];
        for (int index = 0; index < parts.Length; index++)
        {
            parts[index] = alphabet[random.Next(alphabet.Length)];
        }

        return parts;
    }

    /// <summary>
    /// The line breaks libunibreak gives, byte for byte, surrogate pairs included, over random texts of the
    /// characters whose rules Unicode 15.0 and 17.0 share. What still differs is cut to its shortest form and is of
    /// two kinds: a space, a full stop or comma and a digit, which rule LB15c (Unicode 16) breaks before; and a
    /// flag's two indicators after earlier ones and a space or a line end, where libunibreak carries its count of
    /// indicators across and splits the flag.
    /// </summary>
    [Test]
    public async Task LineBreaksAreLibunibreaksWhereItsRulesAreStillUnicodes()
    {
        Oracle.Require();
        string[] alphabet = [.. Alphabet.Except(ChangedSince15)];
        var breaker = new LineBreaker();
        var random = new Random(4);
        var differences = new Differences("line breaks, the port against libunibreak");
        int decimalAfterSpace = 0;
        int indicatorsAfterSpace = 0;
        for (int sample = 0; sample < RandomTexts; sample++)
        {
            string[] parts = RandomParts(random, alphabet);
            if (!LinesDisagree(breaker, parts))
            {
                differences.Same();
                continue;
            }

            string[] smallest = Shrink.Smallest<string>(parts, text => LinesDisagree(breaker, text));
            bool decimalPoint = smallest is [" ", "." or "," or ";" or ":", "1" or "2"];
            bool indicators = smallest.Length >= 4 && IsIndicator(smallest[^1]) && IsIndicator(smallest[^2])
                && smallest.Count(IsIndicator) >= 3 && !smallest.All(IsIndicator);
            if (decimalPoint)
            {
                decimalAfterSpace++;
                differences.Same();
            }
            else if (indicators)
            {
                indicatorsAfterSpace++;
                differences.Same();
            }
            else
            {
                differences.Compare(Describe(smallest), "differs", "");
            }
        }

        differences.AssertNone();
        await Assert.That(decimalAfterSpace).IsGreaterThan(0);
        await Assert.That(indicatorsAfterSpace).IsGreaterThan(0);
    }

    /// <summary>
    /// The word boundaries libunibreak gives over random texts of every character, but for two kinds where it
    /// leaves the standard and WordBreakTest.txt: after a zero width joiner, which rule WB4 passes over, it breaks
    /// (1 ZWJ b is one word), and after an apostrophe between Hebrew letters (WB7 with WB7a).
    /// </summary>
    [Test]
    public async Task WordBoundariesAreLibunibreaksButAfterAJoinerOrAHebrewApostrophe()
    {
        Oracle.Require();
        var breaker = new WordBreaker();
        var random = new Random(4);
        var differences = new Differences("word boundaries, the port against libunibreak");
        int joiners = 0;
        int hebrewApostrophes = 0;
        for (int sample = 0; sample < RandomTexts; sample++)
        {
            string[] parts = RandomParts(random, Alphabet);
            if (!WordsDisagree(breaker, parts))
            {
                differences.Same();
                continue;
            }

            string[] smallest = Shrink.Smallest<string>(parts, text => WordsDisagree(breaker, text));
            if (smallest.Contains("‍"))
            {
                joiners++;
                differences.Same();
            }
            else if (smallest is ["א", "'", _])
            {
                hebrewApostrophes++;
                differences.Same();
            }
            else
            {
                differences.Compare(Describe(smallest), "differs", "");
            }
        }

        differences.AssertNone();
        await Assert.That(joiners).IsGreaterThan(0);
        await Assert.That(hebrewApostrophes).IsGreaterThan(0);
    }

    private static bool IsIndicator(string part)
    {
        return part is "\U0001F1E9" or "\U0001F1EA";
    }

    private const string Paragraph =
        "The quick (brown) fox, aged 3.5, said “don't” — שלום 中文"
        + " \U0001F44D\U0001F3FD é 100% $5/kg.\n";

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task FindingBreaksAllocatesNothingOnceTheBreakersHaveSeenTheLength()
    {
        var lines = new LineBreaker();
        var words = new WordBreaker();
        var breaks = new byte[Paragraph.Length];
        lines.FindBreaks(Paragraph, breaks);
        words.FindBreaks(Paragraph, breaks);

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int boundaries = 0;
        for (int round = 0; round < 1_000; round++)
        {
            lines.FindBreaks(Paragraph, breaks);
            words.FindBreaks(Paragraph, breaks);
            boundaries += breaks[^1];
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(boundaries).IsEqualTo(1_000);
        await Assert.That(allocated).IsEqualTo(0L);
    }

    [Test]
    public async Task AnyTextBreaksWithoutAnErrorOrALongWait()
    {
        var lines = new LineBreaker();
        var words = new WordBreaker();
        byte[] seed = System.Text.Encoding.Unicode.GetBytes(Paragraph + string.Concat(Alphabet));
        byte[] spaces = System.Text.Encoding.Unicode.GetBytes(new string(' ', 4_000) + "“" + new string(' ', 4_000));
        FuzzResult result = Fuzz.Run(
            "breaks",
            input =>
            {
                ReadOnlySpan<char> text = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(input);
                var breaks = new byte[text.Length];
                lines.FindBreaks(text, breaks);
                words.FindBreaks(text, breaks);
            },
            [seed, spaces],
            TimeSpan.FromSeconds(2));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    private static string Describe(string[] parts)
    {
        return string.Join(' ', parts.Select(part => char.ConvertToUtf32(part, 0).ToString("X4")));
    }

    private static bool LinesDisagree(LineBreaker breaker, string[] parts)
    {
        string text = string.Concat(parts);
        Span<byte> port = stackalloc byte[text.Length];
        Span<byte> oracle = stackalloc byte[text.Length];
        breaker.FindBreaks(text, port);
        Oracle.UniBreak.LineBreaks(text, oracle);
        if (oracle[^1] == UniBreakIndeterminate)
        {
            oracle[^1] = LineBreaker.Mandatory;
        }

        return !port.SequenceEqual(oracle);
    }

    private static bool WordsDisagree(WordBreaker breaker, string[] parts)
    {
        string text = string.Concat(parts);
        Span<byte> port = stackalloc byte[text.Length];
        Span<byte> oracle = stackalloc byte[text.Length];
        breaker.FindBreaks(text, port);
        Oracle.UniBreak.WordBreaks(text, oracle);
        for (int index = 0; index < text.Length; index++)
        {
            oracle[index] = (byte)(oracle[index] == 0 ? 1 : 0);
        }

        return !port.SequenceEqual(oracle);
    }
}
