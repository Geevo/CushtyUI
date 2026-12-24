using System.Buffers.Binary;
using System.Globalization;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The harness the ports are tested with (docs/architecture.md): a comparison with a native library as
/// the oracle, and a fuzzer that finds a reader's mistakes.
/// </summary>
public partial class PortHarnessTests
{
    // hb_unicode_general_category_t's order, as .NET names each.
    private static readonly UnicodeCategory[] HarfBuzzCategories =
    [
        UnicodeCategory.Control, UnicodeCategory.Format, UnicodeCategory.OtherNotAssigned,
        UnicodeCategory.PrivateUse, UnicodeCategory.Surrogate, UnicodeCategory.LowercaseLetter,
        UnicodeCategory.ModifierLetter, UnicodeCategory.OtherLetter, UnicodeCategory.TitlecaseLetter,
        UnicodeCategory.UppercaseLetter, UnicodeCategory.SpacingCombiningMark, UnicodeCategory.EnclosingMark,
        UnicodeCategory.NonSpacingMark, UnicodeCategory.DecimalDigitNumber, UnicodeCategory.LetterNumber,
        UnicodeCategory.OtherNumber, UnicodeCategory.ConnectorPunctuation, UnicodeCategory.DashPunctuation,
        UnicodeCategory.ClosePunctuation, UnicodeCategory.FinalQuotePunctuation,
        UnicodeCategory.InitialQuotePunctuation, UnicodeCategory.OtherPunctuation, UnicodeCategory.OpenPunctuation,
        UnicodeCategory.CurrencySymbol, UnicodeCategory.ModifierSymbol, UnicodeCategory.MathSymbol,
        UnicodeCategory.OtherSymbol, UnicodeCategory.LineSeparator, UnicodeCategory.ParagraphSeparator,
        UnicodeCategory.SpaceSeparator,
    ];

    private const uint LastCodePoint = 0x10FFFF;

    // LATIN LETTER PHARYNGEAL VOICED FRICATIVE: a lowercase letter in .NET 10's data, an other letter in HarfBuzz's,
    // the one assigned character the comparison found the two Unicode versions to class differently.
    private const uint PharyngealVoicedFricative = 0x0295;

    /// <summary>
    /// The first comparison: .NET's general category of every code point against HarfBuzz's. HarfBuzz's data is a
    /// Unicode version ahead of .NET 10's, so a code point .NET has no character at yet is counted, not compared.
    /// </summary>
    [Test]
    public async Task DotNetAndHarfBuzzAgreeOnEveryAssignedCodePointsCategory()
    {
        Oracle.Require();

        var differences = new Differences("general category, .NET against HarfBuzz");
        int assignedOnlyInTheOracle = 0;
        for (uint codePoint = 0; codePoint <= LastCodePoint; codePoint++)
        {
            UnicodeCategory dotNet = CharUnicodeInfo.GetUnicodeCategory((int)codePoint);
            UnicodeCategory harfBuzz = HarfBuzzCategories[Oracle.HarfBuzz.GeneralCategory(codePoint)];
            if (dotNet == UnicodeCategory.OtherNotAssigned && harfBuzz != UnicodeCategory.OtherNotAssigned)
            {
                assignedOnlyInTheOracle++;
                continue;
            }

            if (codePoint == PharyngealVoicedFricative)
            {
                await Assert.That(dotNet).IsEqualTo(UnicodeCategory.LowercaseLetter);
                await Assert.That(harfBuzz).IsEqualTo(UnicodeCategory.OtherLetter);
                continue;
            }

            differences.Compare(new CodePoint(codePoint), (int)dotNet, (int)harfBuzz);
        }

        differences.AssertNone();

        // Unicode 17.0 added 4,803 characters to 16.0's. Far more would mean the two no longer line up at all.
        await Assert.That(assignedOnlyInTheOracle).IsEqualTo(4_803);
    }

    [Test]
    public async Task DifferencesAreCountedAndTheFirstFewDescribed()
    {
        var differences = new Differences("squares", shown: 2);
        for (uint value = 0; value < 10; value++)
        {
            uint wrongAboveSix = value > 6 ? 0 : value * value;
            differences.Compare(new CodePoint(value), wrongAboveSix, value * value);
        }

        differences.Compare("a run", [1, 2, 3], [1, 2, 4]);
        differences.Compare("a short run", [1, 2], [1, 2, 4]);
        differences.Compare("the same run", [1, 2, 4], [1, 2, 4]);

        await Assert.That(differences.Compared).IsEqualTo(13);
        await Assert.That(differences.Count).IsEqualTo(5);
        await Assert.That(differences.Report()).IsEqualTo(
            "squares: 5 of 13 differ\n"
            + "  U+0007: the port gave 0, the oracle 49\n"
            + "  U+0008: the port gave 0, the oracle 64\n"
            + "  and 3 more");

        var runs = new Differences("runs");
        runs.Compare("a run", [1, 2, 3], [1, 2, 4]);
        runs.Compare("a short run", [1, 2], [1, 2, 4]);
        await Assert.That(runs.Report()).IsEqualTo(
            "runs: 2 of 2 differ\n"
            + "  a run: at 2 of 3 the port gave 3, the oracle 4\n"
            + "  a short run: the port gave 2 values, the oracle 3");

        await Assert.That(new Differences("nothing").Report()).IsEqualTo("");
    }

    // A reader as a port would have one: a count, then that many 16-bit values. The careless one trusts the count.
    private static int SumCarelessly(ReadOnlySpan<byte> input)
    {
        if (input.Length < 2)
        {
            throw new InvalidDataException("no count");
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(input);
        int sum = 0;
        for (int index = 0; index < count; index++)
        {
            sum += BinaryPrimitives.ReadUInt16BigEndian(input[(2 + index * 2)..]);
        }

        return sum;
    }

    private static int SumCarefully(ReadOnlySpan<byte> input)
    {
        if (input.Length < 2)
        {
            throw new InvalidDataException("no count");
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(input);
        if (input.Length < 2 + count * 2)
        {
            throw new InvalidDataException("fewer values than the count");
        }

        return SumCarelessly(input);
    }

    private static readonly byte[][] Seeds = [[0, 2, 0, 5, 0, 7], [0, 0], [0, 1, 0xFF, 0xFF]];

    [Test]
    public async Task TheFuzzerFindsAReaderThatTrustsItsCountAndSavesTheInput()
    {
        FuzzResult result = Fuzz.Run(
            "careless-sum", input => SumCarelessly(input), Seeds, TimeSpan.FromSeconds(5));

        await Assert.That(result.Passed).IsFalse();
        await Assert.That(result.Problem!).StartsWith("ArgumentOutOfRangeException");

        byte[] saved = await File.ReadAllBytesAsync(result.SavedTo!);
        await Assert.That(saved.AsSpan().SequenceEqual(result.Input)).IsTrue();
        await Assert.That(() => SumCarelessly(saved)).Throws<ArgumentOutOfRangeException>();
        File.Delete(result.SavedTo!);
    }

    [Test]
    public async Task TheFuzzerPassesAReaderThatRefusesWhatItCannotRead()
    {
        FuzzResult result = Fuzz.Run(
            "careful-sum", input => SumCarefully(input), Seeds, TimeSpan.FromSeconds(0.5));

        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(1_000);
    }

    [Test]
    public async Task TheFuzzerIsTheSameRunFromTheSameSeed()
    {
        // No time at all: only the seeds are tried, so the two runs are the same length whatever the machine.
        FuzzResult first = Fuzz.Run("careless-sum-a", input => SumCarelessly(input), Seeds, TimeSpan.Zero);
        await Assert.That(first.Passed).IsTrue();
        await Assert.That(first.Inputs).IsEqualTo(Seeds.Length);

        FuzzResult second = Fuzz.Run("careless-sum-b", input => SumCarelessly(input), Seeds, TimeSpan.FromSeconds(5));
        FuzzResult third = Fuzz.Run("careless-sum-c", input => SumCarelessly(input), Seeds, TimeSpan.FromSeconds(5));
        await Assert.That(third.Inputs).IsEqualTo(second.Inputs);
        await Assert.That(third.Input.AsSpan().SequenceEqual(second.Input)).IsTrue();
        File.Delete(second.SavedTo!);
        File.Delete(third.SavedTo!);
    }

    [Test]
    [NotInParallel]
    public async Task TheFuzzerFailsAnInputThatAllocatesTooMuch()
    {
        var limits = new Fuzz.Limits(TimeSpan.FromSeconds(2), AllocatedBytes: 1 << 20);
        FuzzResult result = Fuzz.Run(
            "bomb",
            input =>
            {
                // A reader that sizes a buffer from the file's own word for it.
                int claimed = input.Length >= 4 ? BinaryPrimitives.ReadInt32BigEndian(input) & 0x0FFFFFFF : 0;
                GC.KeepAlive(new byte[claimed]);
            },
            [[0, 0, 0, 16, 1, 2, 3, 4]],
            TimeSpan.FromSeconds(5),
            limits: limits);

        await Assert.That(result.Passed).IsFalse();
        await Assert.That(result.Problem!).Contains("allocated");
        File.Delete(result.SavedTo!);
    }
}
