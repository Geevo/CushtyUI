namespace GpuCs.Tests.Ports;

/// <summary>
/// The image decoders read files from anywhere, so every read and write in them stays bounds checked: a bad file
/// can make one throw, never reach outside a buffer. The project allows no pointers; this keeps out the calls
/// that skip the checks without them. Spans, their slices, <c>MemoryMarshal.Cast</c> and <c>Read</c>, and
/// <c>Vector128.Create(span)</c> and <c>CopyTo(span)</c> are all checked and stay allowed.
/// </summary>
public class CheckedCodecsTests
{
    private const string Codecs = "src/GpuCs.Imaging.Codecs";

    private static readonly string[] Unchecked =
    [
        "Unsafe.",
        "LoadUnsafe",
        "StoreUnsafe",
        "MemoryMarshal.GetReference",
        "MemoryMarshal.GetArrayDataReference",
        "MemoryMarshal.CreateSpan",
        "MemoryMarshal.CreateReadOnlySpan",
        "MemoryMarshal.AsRef",
    ];

    [Test]
    public async Task ImageDecodersUseOnlyBoundsCheckedAccess()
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

        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, Codecs), "*.cs"))
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (string call in Unchecked)
                {
                    if (lines[i].Contains(call, StringComparison.Ordinal))
                    {
                        found.Add($"{Path.GetRelativePath(root, file)}:{i + 1} uses {call}");
                    }
                }
            }
        }

        await Assert.That(found).IsEmpty().Because(string.Join('\n', found.Take(40)));
    }
}
