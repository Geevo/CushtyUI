namespace CushtyUI.Tests.Ports;

/// <summary>
/// The image decoders and the font reader read files from anywhere, so every read and write in them stays bounds
/// checked: a bad file can make one throw, never reach outside a buffer. Their projects allow no pointers; this
/// keeps out the calls that skip the checks without them. Spans, their slices, <c>MemoryMarshal.Cast</c>,
/// <c>Read</c> and <c>Write</c>, and <c>Vector128.Create(span)</c> and <c>CopyTo(span)</c> are all checked and stay
/// allowed.
/// </summary>
public class CheckedReadersTests
{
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
    [Arguments("src/CushtyUI.Imaging.Codecs")]
    [Arguments("src/CushtyUI.Text.Fonts")]
    public async Task ReadersUseOnlyBoundsCheckedAccess(string project)
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "CushtyUI.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string folder = Path.Combine(root, project);
        var found = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            string[] parts = Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar);
            if (parts[0] is "bin" or "obj")
            {
                continue;
            }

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
