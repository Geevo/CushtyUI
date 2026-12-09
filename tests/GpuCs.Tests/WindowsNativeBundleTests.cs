namespace GpuCs.Tests;

// Verifies the Windows managed build-to-run path (native DLLs copied next to the executable) and XML documentation
// emission for GpuCs.Components builders.
public class WindowsNativeBundleTests
{
    private static readonly string[] WindowsNativeDlls =
    [
        "SDL3.dll",
        "SDL3_image.dll",
        "freetype.dll",
        "harfbuzz.dll",
        "SheenBidi.dll",
        "unibreak.dll",
    ];

    [Test]
    public async Task ManagedWindowsOutputIncludesNativeDlls()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows-only native DLL bundle check");
        }

        if (AppContext.TryGetSwitch("GpuCs.NativeLinked", out bool linked) && linked)
        {
            Skip.Test("Statically linked NativeAOT build does not ship shared native DLLs");
        }

        string? root = FindRepoRoot();
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string nativeDir = Path.Combine(root, "native", "out", "win-x64");
        if (!Directory.Exists(nativeDir))
        {
            Skip.Test("native/out/win-x64 is not present");
        }

        var missing = new List<string>();
        foreach (string dll in WindowsNativeDlls)
        {
            if (File.Exists(Path.Combine(nativeDir, dll))
                && !File.Exists(Path.Combine(AppContext.BaseDirectory, dll)))
            {
                missing.Add(dll);
            }
        }

        await Assert.That(missing).IsEmpty().Because("Expected Windows native DLLs next to the executable");
    }

    [Test]
    public async Task ComponentXmlDocumentationContainsScopeContracts()
    {
        string xmlPath = Path.Combine(AppContext.BaseDirectory, "GpuCs.Components.xml");
        if (!File.Exists(xmlPath))
        {
            Skip.Test("GpuCs.Components.xml not present (NativeAOT publish)");
        }

        string xml = await File.ReadAllTextAsync(xmlPath);
        await Assert.That(xml).Contains("M:GpuCs.UI.UiComponents.Menu``1(");
        await Assert.That(xml).Contains("M:GpuCs.UI.UiComponents.Expander``1(");
        await Assert.That(xml).Contains("M:GpuCs.UI.UiComponents.Table``1(");
        await Assert.That(xml).Contains("using");
    }

    private static string? FindRepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null && !File.Exists(Path.Combine(directory, "GpuCs.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory;
    }
}
