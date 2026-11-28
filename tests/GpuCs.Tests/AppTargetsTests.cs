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
        (string compiler, string runtime, _) = await Evaluate("net10.0");
        await Assert.That(compiler).StartsWith("10.0.");
        await Assert.That(runtime).IsEqualTo(compiler);
    }

    // The patched compiler is the SDK's own pack at another version, not a PackageReference: given one, every
    // NativeAOT publish warned "Delete explicit 'Microsoft.DotNet.ILCompiler' package reference in your project file",
    // which the app couldn't do, as the targets added it.
    [Test]
    public async Task AnAppIsGivenNoExplicitILCompilerReference()
    {
        (_, _, bool explicitReference) = await Evaluate("net10.0");
        await Assert.That(explicitReference).IsFalse();
    }

    // A .NET 11 app keeps its SDK's: given 10.0.15, its NativeAOT publish stopped with "Overriding
    // System.Private.CoreLib.dll with a newer version is not supported".
    [Test]
    public async Task ANet11AppKeepsItsOwnILCompiler()
    {
        (string compiler, string runtime, bool explicitReference) = await Evaluate("net11.0");
        await Assert.That(compiler.StartsWith("10.0.", StringComparison.Ordinal)).IsFalse();
        await Assert.That(runtime).IsEqualTo("");
        await Assert.That(explicitReference).IsFalse();
    }

    // NativeAOT folds methods whose bodies are the same into one: 53 KB off the Gallery, 19,578,952 bytes to
    // 19,525,704, its frames timing the same. Nothing in gpu-cs compares delegates, which folding can make equal.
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

    // A WinExe app, as a Windows app is, was given the system's libraries with no warning:
    // the targets gave gpu-cs's own native build to an Exe only.
    [Test]
    [Arguments("Exe")]
    [Arguments("WinExe")]
    public async Task AnAppOfEitherOutputTypeIsGivenTheNativeBuild(string outputType)
    {
        string? root = Root();
        if (root == null || !File.Exists(Path.Combine(root, "native", "out", "linux-x64", "libgpucs-native.so")))
        {
            Skip.Test("no native build in this checkout");
        }

        string properties = $"<OutputType>{outputType}</OutputType><PublishAot>false</PublishAot>";
        JsonElement result = await EvaluateApp("net10.0", properties, ["-getProperty:GpuCsNativeShared"]);
        await Assert.That(result.GetProperty("Properties").GetProperty("GpuCsNativeShared").GetString())
            .IsEqualTo("true");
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
    private static async Task<JsonElement> EvaluateApp(string framework, string properties, string[] queries)
    {
        string? root = Root();
        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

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
