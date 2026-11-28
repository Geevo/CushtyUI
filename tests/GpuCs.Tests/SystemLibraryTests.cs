using System.Text.RegularExpressions;

namespace GpuCs.Tests;

/// <summary>
/// Every call into one of Windows' own DLLs loads it from System32 only, not from the app's folder, the current
/// directory or PATH, where a planted copy would be taken first. Read from the source, as the suite runs under
/// NativeAOT too, where the imports can't be reflected over.
/// </summary>
public partial class SystemLibraryTests
{
    // gpu-cs's own libraries, which ship beside the app and are found by full path; every other .dll is Windows'.
    private static readonly string[] Shipped =
    [
        "SDL3.dll", "SDL3_image.dll", "freetype.dll", "harfbuzz.dll", "SheenBidi.dll", "sheenbidi.dll",
        "unibreak.dll", "libunibreak-6.dll", "fontconfig-1.dll", "fontconfig.dll",
    ];

    private const string System32Only = "[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]";

    [GeneratedRegex("""(?:LibraryImport|DllImport)\("([^"]+\.dll)"\)""")]
    private static partial Regex StaticImport();

    // A library loaded by name at run time: NativeLibrary.TryLoad(name, out ...) with no search path given.
    [GeneratedRegex("""NativeLibrary\.(?:Try)?Load\(\s*\w+\s*,\s*out\b""")]
    private static partial Regex LoadByNameAnywhere();

    [Test]
    public async Task WindowsOwnLibrariesLoadFromSystem32Only()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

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
}
