namespace CushtyUI.Tests;

/// <summary>
/// The checkout the tests run in: found up from the test executable, or, for one published elsewhere (the NativeAOT
/// suite), up from the test project's folder the build recorded.
/// </summary>
internal static class Repository
{
    /// <summary>The folder with CushtyUI.slnx, or null outside a checkout.</summary>
    public static string? Root { get; } = Find(AppContext.BaseDirectory) ?? Find(Headless.ProjectDir);

    /// <summary>The checkout's folder; a test run outside one is skipped.</summary>
    public static string RootOrSkip()
    {
        if (Root == null)
        {
            Skip.Test($"not run from the repository: none above {AppContext.BaseDirectory} or {Headless.ProjectDir}");
        }

        return Root;
    }

    private static string? Find(string? folder)
    {
        while (folder != null && !File.Exists(Path.Combine(folder, "CushtyUI.slnx")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder;
    }
}
