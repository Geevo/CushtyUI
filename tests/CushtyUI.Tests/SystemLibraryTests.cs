using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

/// <summary>
/// Every call into one of Windows' own DLLs loads it from System32 only, not from the app's folder, the current
/// directory or PATH, where a planted copy would be taken first. Read from the source, as the suite runs under
/// NativeAOT too, where the imports can't be reflected over.
/// </summary>
public partial class SystemLibraryTests
{
    // CushtyUI's own libraries, which ship beside the app and are found by full path; every other .dll is Windows'.
    private static readonly string[] Shipped =
    [
        "SDL3.dll", "freetype.dll", "harfbuzz.dll",
    ];

    /// <summary>
    /// Fontconfig is Linux's. An app on Windows takes no copy another program left on the PATH: the wrong one crashed
    /// it as it started, and a planted one would have run inside it.
    /// </summary>
    [Test]
    public async Task FontconfigOnThePathIsNotLoadedOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("Windows only");
        }

        string folder = Directory.CreateTempSubdirectory("cushty-path-").FullName;
        string planted = Path.Combine(folder, "fontconfig-1.dll");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), planted);
        string? path = Environment.GetEnvironmentVariable("PATH");
        nint taken;
        try
        {
            Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + path);
            taken = PlatformLibraries.Resolve("fontconfig", typeof(PlatformLibraries).Assembly, null);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }

        if (taken != 0)
        {
            NativeLibrary.Free(taken);
        }

        Directory.Delete(folder, recursive: true);
        await Assert.That(taken).IsEqualTo(0);
    }

    private const string System32Only = "[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]";

    [GeneratedRegex("""(?:LibraryImport|DllImport)\("([^"]+\.dll)"\)""")]
    private static partial Regex StaticImport();

    // A library loaded by name at run time: NativeLibrary.TryLoad(name, out ...) with no search path given.
    [GeneratedRegex("""NativeLibrary\.(?:Try)?Load\(\s*\w+\s*,\s*out\b""")]
    private static partial Regex LoadByNameAnywhere();

    [Test]
    public async Task WindowsOwnLibrariesLoadFromSystem32Only()
    {
        string root = Repository.RootOrSkip();

        var imports = new List<string>();
        var wrong = new List<string>();
        foreach (string project in Directory.GetDirectories(Path.Combine(root, "src")))
        {
            string obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
            string[] files =
            [
                .. Directory.GetFiles(project, "*.cs", SearchOption.AllDirectories).Where(file => !file.Contains(obj)),
            ];
            bool system32 = files.Any(file => File.ReadLines(file).Any(line => line.Trim() == System32Only));
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                foreach (Match match in StaticImport().Matches(text))
                {
                    string library = match.Groups[1].Value;
                    if (Shipped.Contains(library))
                    {
                        continue;
                    }

                    imports.Add(library);
                    if (!system32)
                    {
                        wrong.Add($"{Path.GetRelativePath(root, file)}: {library}, in a project not System32-only");
                    }
                }

                // Windows' ICU is the one loaded by name; the loop over its names has to say System32 too.
                int icu = text.IndexOf("\"icu.dll\"", StringComparison.Ordinal);
                const int LoopLength = 600;
                if (icu >= 0 && LoadByNameAnywhere().IsMatch(text.AsSpan(icu, Math.Min(LoopLength, text.Length - icu))))
                {
                    wrong.Add($"{Path.GetRelativePath(root, file)}: loads icu.dll by name from anywhere");
                }
            }
        }

        // The imports the test is about are there to find: user32, dwmapi and UI Automation among them.
        await Assert.That(imports).Contains("user32.dll")
            .And.Contains("dwmapi.dll")
            .And.Contains("uiautomationcore.dll");
        await Assert.That(wrong).IsEmpty().Because(string.Join("\n", wrong));
    }

    // The libraries the C# ports replaced: no source of CushtyUI's names one to load, and the app build
    // copies or links one only for the tests, under CushtyNativeOracle.
    private static readonly string[] Replaced = ["SDL3_image", "sheenbidi", "unibreak", "libwebp", "sharpyuv"];

    [Test]
    public async Task NoAppLoadsOrLinksALibraryAPortReplaced()
    {
        string root = Repository.RootOrSkip();

        var found = new List<string>();
        string obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        foreach (string file in Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(obj))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            foreach (string library in Replaced)
            {
                if (text.Contains($"\"{library}", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add($"{Path.GetRelativePath(root, file)}: {library}");
                }
            }
        }

        var targets = System.Xml.Linq.XDocument.Load(Path.Combine(root, "build", "CushtyUI.App.targets"));
        foreach (System.Xml.Linq.XElement group in targets.Root!.Elements("ItemGroup"))
        {
            string condition = (string?)group.Attribute("Condition") ?? "";
            if (condition.Contains("CushtyNativeOracle", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (System.Xml.Linq.XElement item in group.Elements())
            {
                string include = (string?)item.Attribute("Include") ?? "";
                foreach (string library in Replaced)
                {
                    if (include.Contains(library, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add($"CushtyUI.App.targets: {item.Name.LocalName} {include}");
                    }
                }
            }
        }

        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
    }
}
