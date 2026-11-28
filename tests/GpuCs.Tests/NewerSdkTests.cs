using System.Diagnostics;

namespace GpuCs.Tests;

// An app outside the repository builds with whatever SDK its folder picks, often a newer one than the repository's
// global.json pins. LangVersion "latest" made that a newer C#, whose style rules asked for its own syntax, and with
// warnings as errors gpu-cs's own libraries failed to build under the app: 25 errors under SDK 11 in GpuCs alone.
public class NewerSdkTests
{
    // The libraries an app references build clean under the newest SDK installed, when it's newer than the pinned
    // one. Built from an empty folder, so no global.json applies, into one of its own, so the repository's bin and
    // obj are left alone.
    [Test]
    public async Task TheLibrariesBuildUnderTheNewestSdkInstalled()
    {
        string? root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "GpuCs.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        if (root == null)
        {
            Skip.Test("not run from the repository");
        }

        string outside = Directory.CreateTempSubdirectory("gpucs-sdk-").FullName;
        try
        {
            (int listed, string sdks) = Run(outside, "--version");
            (int pinned, string repositorySdk) = Run(root, "--version");
            if (listed != 0 || pinned != 0)
            {
                Skip.Test("no dotnet");
            }

            if (Major(sdks) <= Major(repositorySdk))
            {
                Skip.Test($"no SDK newer than {repositorySdk.Trim()} installed");
            }

            string project = Path.Combine(root, "src", "GpuCs.Desktop", "GpuCs.Desktop.csproj");
            string artifacts = Path.Combine(outside, "artifacts");
            (int code, string output) = Run(
                outside,
                $"build \"{project}\" -c Release -v:q -nologo --artifacts-path \"{artifacts}\"");
            string[] problems =
            [
                .. output.Split('\n')
                    .Where(line => line.Contains(": error ", StringComparison.Ordinal)
                        || line.Contains(": warning ", StringComparison.Ordinal))
                    .Distinct(),
            ];
            await Assert.That(problems).IsEmpty().Because(string.Join('\n', problems.Take(20)));
            await Assert.That(code).IsEqualTo(0).Because(output);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    private static int Major(string version) => int.Parse(version.Trim().Split('.')[0]);

    private static (int Code, string Output) Run(string folder, string arguments)
    {
        var start = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            process.Kill(entireProcessTree: true);
        }

        return (process.ExitCode, output + error.Result);
    }
}
