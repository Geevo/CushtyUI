using System.Text.RegularExpressions;

namespace GpuCs.Tests;

/// <summary>
/// A test that counts what is allocated runs with no other beside it. A collection another test sets off skews the
/// thread's count by some bytes, so one that doesn't fails now and then with nothing wrong.
/// </summary>
public partial class AllocationTestsRunAloneTests
{
    [Test]
    public async Task EveryTestThatCountsAllocationsRunsAlone()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        var besideOthers = new List<string>();
        foreach (string file in Directory.EnumerateFiles(
            Path.Combine(root, "tests/GpuCs.Tests"), "*.cs", SearchOption.AllDirectories))
        {
            string source = File.ReadAllText(file);
            foreach (Match test in TestMethod().Matches(source))
            {
                bool counts = Counter().IsMatch(test.Groups["body"].Value);
                if (counts && !RunsAlone().IsMatch(test.Groups["attributes"].Value))
                {
                    besideOthers.Add($"{Path.GetFileName(file)}: {test.Groups["name"].Value} needs [NotInParallel]");
                }
            }
        }

        await Assert.That(besideOthers).IsEmpty().Because(string.Join('\n', besideOthers));
    }

    // From a test's first attribute to the brace that ends it, the first at a member's own depth.
    [GeneratedRegex(
        @"^    \[Test\b(?<attributes>.*?)^    public [^\n]*?(?<name>\w+)\((?<body>.*?)^    \}",
        RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex TestMethod();

    [GeneratedRegex(@"AllocatedBytes|Allocations\.AssertNone")]
    private static partial Regex Counter();

    // NotInParallel with a key, as ("windows"), keeps a test only from those with the same key.
    [GeneratedRegex(@"\bNotInParallel\s*[\],]")]
    private static partial Regex RunsAlone();
}
