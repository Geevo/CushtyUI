using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CushtyUI.Tests;

/// <summary>
/// What build/CushtyUI.App.targets gives an app, read from MSBuild's evaluation of a throwaway project importing it.
/// </summary>
public partial class AppTargetsTests
{
    // An app keeps the ILCompiler its SDK brings, with no explicit reference and no runtime version: the targets
    // raised a .NET 10 app's to 10.0.15, a fixed patch to keep up with by hand, and given a PackageReference every
    // NativeAOT publish warned "Delete explicit 'Microsoft.DotNet.ILCompiler' package reference in your project
    // file", which the app couldn't do.
    [Test]
    [Arguments("net10.0")]
    [Arguments("net11.0")]
    public async Task AnAppKeepsItsSdksILCompiler(string framework)
    {
        string major = framework[3..framework.IndexOf('.', StringComparison.Ordinal)];
        JsonElement sdk = await EvaluateApp(framework, "", ["-getProperty:NETCoreAppMaximumVersion"]);
        string newest = sdk.GetProperty("Properties").GetProperty("NETCoreAppMaximumVersion").GetString()!;
        if (Version.Parse(newest).Major < int.Parse(major, CultureInfo.InvariantCulture))
        {
            Skip.Test($"needs a .NET {major} SDK; this one builds up to .NET {newest}");
        }

        (string compiler, string runtime, bool explicitReference) = await Evaluate(framework);
        await Assert.That(compiler).StartsWith($"{major}.");
        await Assert.That(runtime).IsEqualTo("");
        await Assert.That(explicitReference).IsFalse();
    }

    // NativeAOT folds methods whose bodies are the same into one: 53 KB off the Gallery, 19,578,952 bytes to
    // 19,525,704, its frames timing the same. Nothing in CushtyUI compares delegates, which folding can make equal.
    // An app can still say no.
    [Test]
    [Arguments("", "true")]
    [Arguments("<IlcFoldIdenticalMethodBodies>false</IlcFoldIdenticalMethodBodies>", "false")]
    public async Task AnAppFoldsIdenticalMethodBodiesUnlessItSaysNo(string appProperties, string folds)
    {
        JsonElement result = await EvaluateApp("net10.0", appProperties, ["-getProperty:IlcFoldIdenticalMethodBodies"]);
        await Assert.That(result.GetProperty("Properties").GetProperty("IlcFoldIdenticalMethodBodies").GetString())
            .IsEqualTo(folds);
    }

    // A published app carried the headless script, the checks and the inspector, asleep until asked for: bigger for
    // everyone, and anyone could drive it from a script. Now only one that asks for them has them.
    [Test]
    [Arguments("", false, "")]
    [Arguments("", true, "false")]
    [Arguments("<CushtyDevTools>true</CushtyDevTools>", true, "")]
    [Arguments("<CushtyDevTools>false</CushtyDevTools>", false, "false")]
    public async Task PublishingLeavesTheDeveloperToolsOut(string appProperties, bool publishing, string expected)
    {
        string publish = publishing ? "-p:_IsPublishing=true" : "-p:_IsPublishing=";
        JsonElement result = await EvaluateApp(
            "net10.0", appProperties, ["-getItem:RuntimeHostConfigurationOption", publish]);
        string set = "";
        foreach (JsonElement option in result.GetProperty("Items").GetProperty("RuntimeHostConfigurationOption")
            .EnumerateArray())
        {
            if (option.GetProperty("Identity").GetString() == "CushtyUI.DevTools")
            {
                set = option.GetProperty("Value").GetString()!;
            }
        }

        await Assert.That(set).IsEqualTo(expected);
    }

    // CushtyAnalyzers=false silences every check of a page's code by a list of their ids, so a check added later
    // without being put in the list went on being reported. The checks of [Command] methods and of Strings files
    // aren't in it.
    [Test]
    public async Task TurningTheAnalyzersOffSilencesEachOne()
    {
        string analyzer = Path.Combine(Repository.RootOrSkip(), "src", "CushtyUI.Analyzers", "UiAnalyzer.cs");
        string source = await File.ReadAllTextAsync(analyzer);
        string[] rules = [.. RuleId().Matches(source).Select(rule => rule.Value).Distinct().Order()];

        JsonElement result = await EvaluateApp("net10.0", "", ["-getProperty:NoWarn"]);
        string silenced = result.GetProperty("Properties").GetProperty("NoWarn").GetString()!;
        string[] ours = [.. RuleId().Matches(silenced).Select(rule => rule.Value).Order()];

        await Assert.That(rules.Length).IsGreaterThan(0);
        await Assert.That(string.Join(' ', ours)).IsEqualTo(string.Join(' ', rules));
    }

    [GeneratedRegex(@"\bCUSHTY\d{3}\b")]
    private static partial Regex RuleId();

    // SDL was the fallback on Linux, and its library beside every app. It's for CushtyUI's own tests alone.
    [Test]
    [Arguments("Exe")]
    [Arguments("WinExe")]
    public async Task NoAppIsGivenANativeLibrary(string outputType)
    {
        string properties = $"<OutputType>{outputType}</OutputType><PublishAot>false</PublishAot>";
        JsonElement result = await EvaluateApp("net10.0", properties,
            ["-getProperty:CushtyNativeShared", "-getProperty:CushtyNativeSharedWin", "-getProperty:CushtyPlatform"]);
        JsonElement given = result.GetProperty("Properties");
        await Assert.That(given.GetProperty("CushtyNativeShared").GetString()).IsNotEqualTo("true");
        await Assert.That(given.GetProperty("CushtyNativeSharedWin").GetString()).IsNotEqualTo("true");
        await Assert.That(given.GetProperty("CushtyPlatform").GetString()).IsNotEqualTo("");
    }

    // What starts an app's live session again is watched only while there is a session: dotnet watch ends with an
    // error for a file in a folder that isn't there, in the app or in any project it's built from.
    [Test]
    public async Task ASessionsFileIsWatchedOnlyWhileThereIsASession()
    {
        await Assert.That(await WatchesSession(started: false)).IsFalse();
        await Assert.That(await WatchesSession(started: true)).IsTrue();
    }

    private static async Task<bool> WatchesSession(bool started)
    {
        JsonElement result = await EvaluateApp("net10.0", "", ["-getItem:Watch"], session: started);
        return result.GetProperty("Items").TryGetProperty("Watch", out JsonElement watched)
            && watched.EnumerateArray().Any(file =>
                file.GetProperty("Identity").GetString()!.EndsWith("restart.txt", StringComparison.Ordinal));
    }

    private static string? Root()
    {
        string? root = Repository.Root;

        return root;
    }

    // The ILCompiler pack's version the SDK will bring for a NativeAOT app on the framework, its runtime pack's, and
    // whether the app references the ILCompiler package itself.
    private static async Task<(string Compiler, string Runtime, bool ExplicitReference)> Evaluate(string framework)
    {
        JsonElement result = await EvaluateApp(framework, "",
            ["-getItem:KnownILCompilerPack", "-getItem:PackageReference", "-getProperty:RuntimeFrameworkVersion"]);
        string compiler = "";
        foreach (JsonElement pack in result.GetProperty("Items").GetProperty("KnownILCompilerPack").EnumerateArray())
        {
            if (pack.GetProperty("TargetFramework").GetString() == framework)
            {
                compiler = pack.GetProperty("ILCompilerPackVersion").GetString()!;
            }
        }

        bool explicitReference = false;
        if (result.GetProperty("Items").TryGetProperty("PackageReference", out JsonElement packages))
        {
            foreach (JsonElement package in packages.EnumerateArray())
            {
                explicitReference |= package.GetProperty("Identity").GetString() == "Microsoft.DotNet.ILCompiler"
                    && package.GetProperty("IsImplicitlyDefined").GetString() != "true";
            }
        }

        string runtime = result.GetProperty("Properties").GetProperty("RuntimeFrameworkVersion").GetString()!;
        return (compiler, runtime, explicitReference);
    }

    // MSBuild's answer to the queries for a NativeAOT app on the framework, with the properties added to its own.
    // A Windows app imported the targets in its project, as docs/quick-start.md has it, before the SDK filled in its
    // runtime identifier: the targets read it as no Windows identifier, and its NativeAOT publish left out Direct3D
    // 11's shaders. Every such app drew with Vulkan instead: its first frame 580 ms after it started, not 210, with a
    // white window meanwhile, and 100 MB more memory. Each OS keeps its own shaders, and only its own.
    [Test]
    [Arguments("win-x64", "CushtyUI.Shaders.Dxbc")]
    [Arguments("linux-x64", "CushtyUI.Shaders.Glsl")]
    [Arguments("osx-arm64", "CushtyUI.Shaders.Msl")]
    public async Task AnAppKeepsItsOwnShadersWhateverSetsItsRuntimeLater(string runtime, string kept)
    {
        JsonElement result = await EvaluateApp(
            "net10.0", "", ["-getItem:RuntimeHostConfigurationOption"], runtimeAfterImport: runtime);
        var leftOut = new List<string>();
        foreach (JsonElement option in result.GetProperty("Items").GetProperty("RuntimeHostConfigurationOption")
            .EnumerateArray())
        {
            string name = option.GetProperty("Identity").GetString()!;
            if (name.StartsWith("CushtyUI.Shaders.", StringComparison.Ordinal)
                && option.GetProperty("Value").GetString() == "false")
            {
                leftOut.Add(name);
            }
        }

        await Assert.That(leftOut).DoesNotContain(kept);
        await Assert.That(leftOut.Count).IsGreaterThanOrEqualTo(2);
    }

    // The runtime identifier is set before the targets are imported, or with runtimeAfterImport after, as the SDK sets
    // it for an app that names none.
    private static async Task<JsonElement> EvaluateApp(
        string framework, string properties, string[] queries, string? runtimeAfterImport = null, bool session = false)
    {
        string? root = Root();
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string name = $"cushtyui-targets-{Environment.ProcessId}-{Guid.NewGuid():N}";
        string folder = Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(folder);
        if (session)
        {
            string live = Path.Combine(folder, "obj", "live", "session");
            Directory.CreateDirectory(live);
            await File.WriteAllTextAsync(Path.Combine(live, "restart.txt"), "");
        }

        try
        {
            string targets = Path.Combine(root!, "build", "CushtyUI.App.targets");
            string project = Path.Combine(folder, "App.csproj");
            await File.WriteAllTextAsync(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>{framework}</TargetFramework>
                    {(runtimeAfterImport == null ? "<RuntimeIdentifier>linux-x64</RuntimeIdentifier>" : "")}
                    <PublishAot>true</PublishAot>
                    <CushtyAnalyzers>false</CushtyAnalyzers>
                    {properties}
                  </PropertyGroup>
                  <Import Project="{targets}" />
                  <PropertyGroup Condition="'{runtimeAfterImport}' != ''">
                    <RuntimeIdentifier>{runtimeAfterImport}</RuntimeIdentifier>
                  </PropertyGroup>
                </Project>
                """);
            // TargetFramework as well: with one property asked for, MSBuild prints it bare rather than as JSON.
            string[] arguments = ["msbuild", project, "-getProperty:TargetFramework", .. queries];
            var start = new ProcessStartInfo("dotnet", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = root!,
            };
            using Process run = Process.Start(start)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(120));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using JsonDocument answer = JsonDocument.Parse(printed);
            return answer.RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
