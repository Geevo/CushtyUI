namespace GpuCs.Tests;

// The style .editorconfig asks for that no compiler rule checks: lines of at most 120 columns, in the parts of the
// repository rewritten to it. The user, reading the Gallery's code: "loads of compressed non-human readable code
// all over". The build checks the rest (EnforceCodeStyleInBuild); a folder joins Rewritten when it has been.
public class CodeStyleTests
{
    private const int MaxColumns = 120;

    private static readonly string[] Rewritten = ["samples/Gallery", "src"];

    [Test]
    public async Task RewrittenCodeKeepsItsLinesTo120Columns()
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

        var tooLong = new List<string>();
        foreach (string folder in Rewritten)
        {
            foreach (string file in SourceFiles(Path.Combine(root!, folder)))
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Length > MaxColumns)
                    {
                        string where = Path.GetRelativePath(root!, file);
                        tooLong.Add($"{where}:{i + 1} is {lines[i].Length} columns");
                    }
                }
            }
        }

        await Assert.That(tooLong).IsEmpty().Because(string.Join('\n', tooLong.Take(40)));
    }

    private static IEnumerable<string> SourceFiles(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            // A build's output at any depth: src holds a project a folder, each with its own obj and bin.
            string[] parts = Path.GetRelativePath(folder, file).Replace('\\', '/').Split('/');
            bool generated = parts.Contains("obj") || parts.Contains("bin");
            if (!generated)
            {
                yield return file;
            }
        }
    }
}
