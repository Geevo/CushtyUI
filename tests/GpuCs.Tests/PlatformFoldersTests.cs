using System.Text.RegularExpressions;

namespace GpuCs.Tests;

/// <summary>
/// The platform's parts share a project, GpuCs.Platform, and the screen-reader bridges share Hosting's, as projects
/// apart they cost more than they kept apart. What kept them apart stays: no part names another's namespace, so a
/// renderer is taken away or changed without the others knowing, and the bridges know the UI, never the host.
/// </summary>
public partial class PlatformFoldersTests
{
    // Each part, by its folder under src, and the namespace its files are in.
    private static readonly (string Folder, string Namespace)[] Parts =
    [
        ("GpuCs.Platform/Graphics/D3D11", "GpuCs.Graphics.D3D11"),
        ("GpuCs.Platform/Graphics/Vulkan", "GpuCs.Graphics.Vulkan"),
        ("GpuCs.Platform/Graphics/Gles", "GpuCs.Graphics.Gles"),
        ("GpuCs.Platform/Graphics/Metal", "GpuCs.Graphics.Metal"),
        ("GpuCs.Platform/Platform/Wayland", "GpuCs.Platform.Wayland"),
        ("GpuCs.Platform/Platform/X11", "GpuCs.Platform.X11"),
        ("GpuCs.Platform/Platform/Cocoa", "GpuCs.Platform.Cocoa"),
        ("GpuCs.Platform/Graphics/SdlGpu", "GpuCs.Graphics.SdlGpu"),
        ("GpuCs.Platform/Platform/Sdl3", "GpuCs.Platform.Sdl3"),
        ("GpuCs.Platform/Platform/Win32", "GpuCs.Platform.Win32"),
        ("GpuCs.Platform/Platform/Android", "GpuCs.Platform.Android"),
        ("GpuCs.Platform/Text/FreeType", "GpuCs.Text.FreeType"),
        ("GpuCs.Hosting/Platform/Uia", "GpuCs.Platform.Uia"),
        ("GpuCs.Hosting/Platform/AtSpi", "GpuCs.Platform.AtSpi"),
        ("GpuCs.Hosting/Platform/Portal", "GpuCs.Platform.Portal"),
    ];

    [GeneratedRegex(@"//.*$", RegexOptions.Multiline)]
    private static partial Regex Comments();

    [Test]
    public async Task NoPartNamesAnother()
    {
        string src = Src();
        var wrong = new List<string>();
        foreach ((string folder, string own) in Parts)
        {
            var others = Parts.Select(part => part.Namespace).Where(name => name != own).ToList();

            // The bridges are in Hosting's project, and the host is what they mustn't reach for.
            if (folder.StartsWith("GpuCs.Hosting/", StringComparison.Ordinal))
            {
                others.Add("GpuCs.Hosting");
            }

            foreach (string file in Files(src, folder))
            {
                string code = Comments().Replace(File.ReadAllText(file), "");
                foreach (string other in others)
                {
                    if (Regex.IsMatch(code, $@"\b{Regex.Escape(other)}\b"))
                    {
                        wrong.Add($"{Path.GetRelativePath(src, file)} names {other}");
                    }
                }
            }
        }

        await Assert.That(wrong).IsEmpty().Because(string.Join('\n', wrong));
    }

    [Test]
    public async Task EveryFileOfAPartIsInItsNamespace()
    {
        string src = Src();
        var wrong = new List<string>();
        foreach ((string folder, string own) in Parts)
        {
            foreach (string file in Files(src, folder))
            {
                if (!File.ReadAllText(file).Contains($"namespace {own};", StringComparison.Ordinal))
                {
                    wrong.Add(Path.GetRelativePath(src, file));
                }
            }
        }

        await Assert.That(wrong).IsEmpty().Because(string.Join('\n', wrong));
    }

    // An assembly takes one native library resolver and throws at a second, so parts sharing a project share one: two
    // registered would work or not by which part called out first.
    [Test]
    [Arguments("GpuCs.Platform")]
    [Arguments("GpuCs.Hosting")]
    public async Task AProjectRegistersOneNativeLibraryResolverAtMost(string project)
    {
        var registering = Files(Src(), project)
            .Where(file => Comments().Replace(File.ReadAllText(file), "").Contains("SetDllImportResolver("))
            .Select(Path.GetFileName)
            .ToList();

        await Assert.That(registering.Count).IsLessThanOrEqualTo(1).Because(string.Join('\n', registering));
    }

    private static IEnumerable<string> Files(string src, string folder) =>
        Directory.EnumerateFiles(Path.Combine(src, folder), "*.cs", SearchOption.AllDirectories);

    private static string Src()
    {
        string? root = Repository.Root;

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        return Path.Combine(root, "src");
    }
}
