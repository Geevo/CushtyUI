namespace CushtyUI.Tests.Ports;

/// <summary>
/// The pinned test data tests/corpus/fetch.sh fetches: Unicode's data files and conformance tests. It is not in
/// the repository, so a test that needs it is skipped where it hasn't been fetched.
/// </summary>
internal static class Corpus
{
    /// <summary>CUSHTY_CORPUS, or tests/corpus/data beside the test project.</summary>
    public static string Directory { get; } = Environment.GetEnvironmentVariable("CUSHTY_CORPUS")
        ?? Path.GetFullPath(Path.Combine(Headless.ProjectDir, "..", "corpus", "data"));

    /// <summary>A corpus file's path, such as <c>ucd/BidiTest.txt</c>. Skips the running test without it.</summary>
    public static string Require(string relativePath)
    {
        string path = Path.Combine(Directory, relativePath);
        if (!File.Exists(path))
        {
            Skip.Test($"no {relativePath} in {Directory}: run tests/corpus/fetch.sh");
        }

        return path;
    }
}
