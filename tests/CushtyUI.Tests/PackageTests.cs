using System.Diagnostics;
using System.Xml.Linq;

namespace CushtyUI.Tests;

/// <summary>
/// The NuGet package as an app outside the repository gets it: packed, restored from a folder, built and run.
/// </summary>
public class PackageTests
{
    private const string PrimitivesApp = """
        return DesktopHost.Run(new HelloApp(), new WindowOptions { Title = "Hello", Width = 480, Height = 320 });

        public sealed partial class HelloApp : UiApp
        {
            private int _count;

            protected override void Render()
            {
                using (Column().Grow().Pad(24).Gap(12))
                {
                    Text($"Clicked {_count} times");
                    using (Row(role: Role.Button, label: "Click").Pad(12).Fill(Colors.Accent).OnClick(ClickCommand))
                    {
                        Text("Click").TextColor(Colors.AccentText);
                    }
                }
            }

            [Command]
            private void Click()
            {
                _count++;
            }
        }
        """;

    // The first app is the one in the package's README, so that what it shows builds. [Command] methods need the
    // generator, and the usings come from the package's build file: an app that runs has had both.
    [Test, NotInParallel("package")] // both pack packaging/ into its obj folder
    public async Task AnAppRunsOnThePackageWithTheComponentsAndWithout()
    {
        string? root = Root();
        if (root == null || !OperatingSystem.IsWindows())
        {
            Skip.Test("not run from the repository on Windows");
        }

        string folder = Path.Combine(Path.GetTempPath(), $"cushtyui-packages-{Environment.ProcessId}");
        string packages = Path.Combine(folder, "packages");
        Directory.CreateDirectory(packages);
        try
        {
            string project = Path.Combine(root, "packaging");
            await Run("dotnet", folder, "pack", project, "-c", "Release", $"-p:PackageOutputPath={packages}", "-v:q");
            await File.WriteAllTextAsync(Path.Combine(folder, "nuget.config"), $"""
                <configuration>
                  <packageSources><clear /><add key="local" value="{packages}" /></packageSources>
                </configuration>
                """);
            string readme = await File.ReadAllTextAsync(Path.Combine(root, "packaging", "README.md"));
            // Without PublishAot, whose compiler is a package this restore has no source for.
            string app = Block(readme, "xml").Replace("<PublishAot>true</PublishAot>", "", StringComparison.Ordinal);

            string components = await BuildAndClick(folder, "Full", app, Block(readme, "csharp"));
            await Assert.That(components).Contains("Clicked 1 times");
            await Assert.That(components).Contains("\"£5 – ¤\" gone"); // UTF-8 in a pipe, whatever the code page

            // An editor shows each library's help beside it.
            string[] libraries = ["CushtyUI", "CushtyUI.Core", "CushtyUI.Components", "CushtyUI.Hosting"];
            foreach (string library in libraries)
            {
                string help = Path.Combine("cache", "cushtyui", Version(root), "lib", "net10.0", library + ".xml");
                await Assert.That(File.Exists(Path.Combine(folder, "Full", help))).IsTrue().Because(help);
            }

            string bare = await BuildAndClick(folder, "Bare", app, PrimitivesApp);
            await Assert.That(bare).Contains("Clicked 1 times");
        }
        finally
        {
            await DeleteWhenLetGo(folder);
        }
    }

    // `dotnet new cushtyui` as an agent starting an app runs it: the app it makes builds with warnings as errors and
    // passes check and sweep, and the quick start comes with it. The template is installed in a hive of the test's,
    // not the user's.
    [Test, NotInParallel("package")]
    public async Task TheTemplatesAppBuildsAndChecksClean()
    {
        string? root = Root();
        if (root == null || !OperatingSystem.IsWindows())
        {
            Skip.Test("not run from the repository on Windows");
        }

        string folder = Path.Combine(Path.GetTempPath(), $"cushtyui-template-{Environment.ProcessId}");
        string packages = Path.Combine(folder, "packages");
        string hive = Path.Combine(folder, "hive");
        Directory.CreateDirectory(packages);
        try
        {
            string output = $"-p:PackageOutputPath={packages}";
            await Run("dotnet", folder, "pack", Path.Combine(root, "packaging"), "-c", "Release", output, "-v:q");
            await Run("dotnet", folder, "pack", Path.Combine(root, "templates"), "-c", "Release", output, "-v:q");
            await File.WriteAllTextAsync(Path.Combine(folder, "nuget.config"), $"""
                <configuration>
                  <packageSources><clear /><add key="local" value="{packages}" /></packageSources>
                </configuration>
                """);
            string template = Path.Combine(packages, $"CushtyUI.Templates.{Version(root)}.nupkg");
            await Run("dotnet", folder, "new", "install", template, "--debug:custom-hive", hive);
            await Run("dotnet", folder, "new", "cushtyui", "-n", "Shop", "-o", "Shop", "--debug:custom-hive", hive);

            string app = Path.Combine(folder, "Shop");
            await Assert.That(File.Exists(Path.Combine(app, "cushtyui.md"))).IsTrue();
            string project = Path.Combine(app, "Shop.csproj");
            // Without PublishAot, whose compiler is a package this restore has no source for.
            string text = await File.ReadAllTextAsync(project);
            text = text.Replace("<PublishAot>true</PublishAot>", "", StringComparison.Ordinal);
            await File.WriteAllTextAsync(project, text);
            await Run("dotnet", app, "build", "-warnaserror", "-v:q", "-nologo");

            string printed = await Run(Output(folder, "Shop", "Shop.exe"), app, "--headless", "-c", "check; sweep");
            await Assert.That(printed).DoesNotContain("problem(s)").And.DoesNotContain("error:");
            await Assert.That(printed).Contains("no problems");
        }
        finally
        {
            await DeleteWhenLetGo(folder);
        }
    }

    [Test]
    [Arguments("docs/quick-start.md")]
    [Arguments("packaging/README.md")]
    [Arguments("templates/app/CushtyApp.csproj")]
    public async Task AnAppToCopyAsksForThisVersion(string file)
    {
        string? root = Root();
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string text = await File.ReadAllTextAsync(Path.Combine(root, file));
        await Assert.That(text).Contains($"<PackageReference Include=\"CushtyUI\" Version=\"{Version(root)}\" />");
    }

    private static string Version(string root)
    {
        XDocument build = XDocument.Load(Path.Combine(root, "Directory.Build.props"));
        return build.Descendants("Version").Single().Value;
    }

    // Windows holds an executable for a moment after it ends: "Access to the path 'Bare.exe' is denied".
    private static async Task DeleteWhenLetGo(string folder)
    {
        const int Tries = 20;
        for (int i = 1; Directory.Exists(folder); i++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception held) when (i < Tries && (held is UnauthorizedAccessException or IOException))
            {
                await Task.Delay(250);
            }
        }
    }

    private static async Task<string> BuildAndClick(string folder, string name, string project, string program)
    {
        string app = Path.Combine(folder, name);
        Directory.CreateDirectory(app);
        await File.WriteAllTextAsync(Path.Combine(app, name + ".csproj"), project);
        await File.WriteAllTextAsync(Path.Combine(app, "Program.cs"), program);
        await Run("dotnet", app, "build", "-warnaserror", "-v:q", "-nologo");
        const string Script = "click \"Click\"; tree; expect \"£5 – ¤\" gone";
        return await Run(Output(folder, name, name + ".exe"), app, "--headless", "-c", Script);
    }

    private static string Output(string folder, string name, string file) =>
        Path.Combine(folder, name, "bin", "Debug", "net10.0", file);

    // The first code block of the language in the text.
    private static string Block(string markdown, string language)
    {
        string opening = $"```{language}\n";
        string text = markdown.ReplaceLineEndings("\n");
        int start = text.IndexOf(opening, StringComparison.Ordinal) + opening.Length;
        return text[start..text.IndexOf("```", start, StringComparison.Ordinal)];
    }

    // What the command printed, having ended well. Its packages are unpacked in the folder, not in the user's cache.
    private static async Task<string> Run(string command, string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(command, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = folder,
        };
        if (arguments[0] == "build")
        {
            start.Environment["NUGET_PACKAGES"] = Path.Combine(folder, "cache");
        }

        // A build server left running would hold the folder.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["UseSharedCompilation"] = "false";
        using Process run = Process.Start(start)!;
        Task<string> errors = run.StandardError.ReadToEndAsync();
        string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(180));
        await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(printed + await errors);
        return printed;
    }

    private static string? Root()
    {
        string? root = Repository.Root;

        return root;
    }
}
