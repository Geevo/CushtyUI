using System.Diagnostics;
using System.Text.Json;

namespace GpuCs.Tests;

/// <summary>
/// What build/GpuCs.App.targets gives an app, read from MSBuild's evaluation of a throwaway project importing it.
/// </summary>
public class AppTargetsTests
{
    // A .NET 10 app is moved off the SDK's ILCompiler to the patched one the targets name, and its NativeAOT runtime
    // pack with it: a compiler and runtime of different versions don't link. Which 10.0 patch it is changes with
    // each SDK, so the test doesn't say.
    [Test]
    public async Task ANet10AppIsGivenThePatchedILCompiler()
    {
        (string? compiler, string runtime) = await Evaluate("net10.0");
        await Assert.That(compiler).IsNotNull();
        await Assert.That(compiler!).StartsWith("10.0.");
        await Assert.That(runtime).IsEqualTo(compiler);
    }

    // A .NET 11 app keeps its SDK's: given 10.0.15, its NativeAOT publish stopped with "Overriding
    // System.Private.CoreLib.dll with a newer version is not supported".
    [Test]
    public async Task ANet11AppKeepsItsOwnILCompiler()
    {
        (string? compiler, string runtime) = await Evaluate("net11.0");
        await Assert.That(compiler).IsNull();
        await Assert.That(runtime).IsEqualTo("");
    }

    // NativeAOT folds methods whose bodies are the same into one: 53 KB off the Gallery, 19,578,952 bytes to
    // 19,525,704, its frames timing the same. Nothing in gpu-cs compares delegates, which folding can make equal.
    [Test]
    public async Task AnAppFoldsIdenticalMethodBodies()
    {
        JsonElement result = await EvaluateApp("net10.0", "", ["-getProperty:IlcFoldIdenticalMethodBodies"]);
        await Assert.That(result.GetProperty("Properties").GetProperty("IlcFoldIdenticalMethodBodies").GetString())
            .IsEqualTo("true");
    }

    // An app can still say no.
    [Test]
    public async Task AnAppCanKeepIdenticalMethodBodiesApart()
    {
        const string KeepApart = "<IlcFoldIdenticalMethodBodies>false</IlcFoldIdenticalMethodBodies>";
        JsonElement result = await EvaluateApp("net10.0", KeepApart, ["-getProperty:IlcFoldIdenticalMethodBodies"]);
        await Assert.That(result.GetProperty("Properties").GetProperty("IlcFoldIdenticalMethodBodies").GetString())
            .IsEqualTo("false");
    }

    // The ILCompiler version the targets reference for a NativeAOT app on the framework, and its runtime pack's.
    private static async Task<(string? Compiler, string Runtime)> Evaluate(string framework)
    {
        JsonElement result = await EvaluateApp(framework, "",
            ["-getItem:PackageReference", "-getProperty:RuntimeFrameworkVersion"]);
        string? compiler = null;
        foreach (JsonElement package in result.GetProperty("Items").GetProperty("PackageReference").EnumerateArray())
        {
            if (package.GetProperty("Identity").GetString() != "Microsoft.DotNet.ILCompiler")
                continue;
            compiler = package.GetProperty("Version").GetString();
            if (string.IsNullOrEmpty(compiler))
                compiler = package.GetProperty("VersionOverride").GetString();
        }
        string runtime = result.GetProperty("Properties").GetProperty("RuntimeFrameworkVersion").GetString()!;
        return (compiler, runtime);
    }

    // MSBuild's answer to the queries for a NativeAOT app on the framework, with the properties added to its own.
    private static async Task<JsonElement> EvaluateApp(string framework, string properties, string[] queries)
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
            root = Path.GetDirectoryName(root);
        if (root == null)
            Skip.Test("not run from the repository");
        string folder = Path.Combine(Path.GetTempPath(), $"gpucs-targets-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string targets = Path.Combine(root!, "build", "GpuCs.App.targets");
            string project = Path.Combine(folder, "App.csproj");
            await File.WriteAllTextAsync(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>{framework}</TargetFramework>
                    <RuntimeIdentifier>linux-x64</RuntimeIdentifier>
                    <PublishAot>true</PublishAot>
                    <GpuCsAnalyzers>false</GpuCsAnalyzers>
                    {properties}
                  </PropertyGroup>
                  <Import Project="{targets}" />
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
