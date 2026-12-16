using System.Diagnostics;

namespace GpuCs.Tests;

/// <summary>
/// The two NuGet packages as an app outside the repository gets them: packed, restored from a folder, built and run.
/// </summary>
public class PackageTests
{
    private const string PrimitivesApp = """
        return DesktopHost.Run(new HelloApp(), new DesktopOptions { Title = "Hello", Width = 480, Height = 320 });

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

    // The app is the one in the packages' README, so that what it shows builds. [Command] methods need the generator,
    // the usings and the native libraries come from the package's build file: an app that runs has had all three.
    [Test]
    public async Task AnAppRunsOnEitherPackageAlone()
    {
        string? root = Root();
        if (root == null || !OperatingSystem.IsWindows() || !File.Exists(Native(root, "win-x64", "SDL3.dll")))
        {
            Skip.Test("not run from the repository with its Windows native build");
        }

        string folder = Path.Combine(Path.GetTempPath(), $"gpucs-packages-{Environment.ProcessId}");
        string packages = Path.Combine(folder, "packages");
        Directory.CreateDirectory(packages);
        try
        {
            string project = Path.Combine(root, "packaging", "GpuCs");
            await Run("dotnet", folder, "pack", project, "-c", "Release", $"-p:PackageOutputPath={packages}", "-v:q");
            await File.WriteAllTextAsync(Path.Combine(folder, "nuget.config"), $"""
                <configuration>
                  <packageSources><clear /><add key="local" value="{packages}" /></packageSources>
                </configuration>
                """);
            string readme = await File.ReadAllTextAsync(Path.Combine(root, "packaging", "README.md"));
            // Without PublishAot, whose compiler is a package this restore has no source for.
            string app = Block(readme, "xml").Replace("<PublishAot>true</PublishAot>", "", StringComparison.Ordinal);
            string primitives = app.Replace("\"GpuCs\"", "\"GpuCs.Primitives\"", StringComparison.Ordinal);

            string components = await BuildAndClick(folder, "Full", app, Block(readme, "csharp"));
            await Assert.That(components).Contains("Clicked 1 times");
            await Assert.That(File.Exists(Output(folder, "Full", "GpuCs.Components.dll"))).IsTrue();

            string bare = await BuildAndClick(folder, "Bare", primitives, PrimitivesApp);
            await Assert.That(bare).Contains("Clicked 1 times");
            await Assert.That(File.Exists(Output(folder, "Bare", "GpuCs.Components.dll"))).IsFalse();
        }
        finally
        {
            await DeleteWhenLetGo(folder);
        }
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
        return await Run(Output(folder, name, name + ".exe"), app, "--headless", "-c", "click \"Click\"; tree");
    }

    private static string Output(string folder, string name, string file) =>
        Path.Combine(folder, name, "bin", "Debug", "net10.0", file);

    private static string Native(string root, string system, string file) =>
        Path.Combine(root, "native", "out", system, file);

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
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        return root;
    }
}
