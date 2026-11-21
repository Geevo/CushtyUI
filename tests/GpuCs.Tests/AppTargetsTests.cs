using System.Diagnostics;
using System.Text.Json;

namespace GpuCs.Tests;

/// <summary>
/// What build/GpuCs.App.targets gives an app, read from MSBuild's evaluation of a throwaway project importing it.
/// </summary>
public class AppTargetsTests
{
    // A .NET 10 app is moved off the SDK's ILCompiler 10.0.13 to the patched 10.0.15.
    [Test]
    public async Task ANet10AppIsGivenThePatchedILCompiler()
    {
        (string? compiler, string runtime) = await Evaluate("net10.0");
        await Assert.That(compiler).IsEqualTo("10.0.15");
        await Assert.That(runtime).IsEqualTo("10.0.15");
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

    // The ILCompiler version the targets reference for a NativeAOT app on the framework, and its runtime pack's.
    private static async Task<(string? Compiler, string Runtime)> Evaluate(string framework)
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
            root = Path.GetDirectoryName(root);
        if (root == null)
            Skip.Test("not run from the repository");
        string folder = Path.Combine(Path.GetTempPath(), $"gpucs-targets-{Environment.ProcessId}-{framework}");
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
                  </PropertyGroup>
                  <Import Project="{targets}" />
                </Project>
                """);
            var start = new ProcessStartInfo("dotnet",
                ["msbuild", project, "-getItem:PackageReference", "-getProperty:RuntimeFrameworkVersion"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = root!,
            };
            using Process run = Process.Start(start)!;
            string printed = await run.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(120));
            await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using JsonDocument answer = JsonDocument.Parse(printed);
            JsonElement result = answer.RootElement;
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
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
