using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

/// <summary>
/// The platform's parts share a project, CushtyUI.Platform, and the screen-reader bridges share Hosting's, as projects
/// apart they cost more than they kept apart. What kept them apart stays: no part names another's namespace, so a
/// renderer is taken away or changed without the others knowing, and the bridges know the UI, never the host.
/// </summary>
public partial class PlatformFoldersTests
{
    // Each part, by its folder under src, and the namespace its files are in.
    private static readonly (string Folder, string Namespace)[] Parts =
    [
        ("CushtyUI.Platform/Graphics/D3D11", "CushtyUI.Graphics.D3D11"),
        ("CushtyUI.Platform/Graphics/Vulkan", "CushtyUI.Graphics.Vulkan"),
        ("CushtyUI.Platform/Graphics/Gles", "CushtyUI.Graphics.Gles"),
        ("CushtyUI.Platform/Graphics/Metal", "CushtyUI.Graphics.Metal"),
        ("CushtyUI.Platform/Platform/Wayland", "CushtyUI.Platform.Wayland"),
        ("CushtyUI.Platform/Platform/X11", "CushtyUI.Platform.X11"),
        ("CushtyUI.Platform/Platform/Cocoa", "CushtyUI.Platform.Cocoa"),
        ("CushtyUI.Platform/Platform/Pacing", "CushtyUI.Platform.Pacing"),
        ("CushtyUI.Platform/Graphics/SdlGpu", "CushtyUI.Graphics.SdlGpu"),
        ("CushtyUI.Platform/Platform/Sdl3", "CushtyUI.Platform.Sdl3"),
        ("CushtyUI.Platform/Platform/Win32", "CushtyUI.Platform.Win32"),
        ("CushtyUI.Platform/Platform/Android", "CushtyUI.Platform.Android"),
        ("CushtyUI.Platform/Text/FreeType", "CushtyUI.Text.FreeType"),
        ("CushtyUI.Hosting/Platform/Uia", "CushtyUI.Platform.Uia"),
        ("CushtyUI.Hosting/Platform/AtSpi", "CushtyUI.Platform.AtSpi"),
        ("CushtyUI.Hosting/Platform/Portal", "CushtyUI.Platform.Portal"),
    ];

    // Linux's folder isn't a part: its web view is put together from Wayland's and Vulkan's. Its kinds of window share
    // it, and no other system's part names it.
    private const string Linux = "CushtyUI.Platform.Linux";

    private static readonly string[] OnLinux =
        ["CushtyUI.Platform.Wayland", "CushtyUI.Platform.X11", "CushtyUI.Platform.Sdl3"];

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
            if (!OnLinux.Contains(own))
            {
                others.Add(Linux);
            }

            // The bridges are in Hosting's project, and the host is what they mustn't reach for.
            if (folder.StartsWith("CushtyUI.Hosting/", StringComparison.Ordinal))
            {
                others.Add("CushtyUI.Hosting");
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
    [Arguments("CushtyUI.Platform")]
    [Arguments("CushtyUI.Hosting")]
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
