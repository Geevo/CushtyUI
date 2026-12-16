using System.Diagnostics;

namespace GpuCs.Tests;

// D3D11 is what a Windows app draws with, and one it can't start on gets SDL_GPU instead of no window. The Gallery runs
// in a process of its own, as the choice is kept for the life of one. GPUCS_TEST_D3D11_FAILS has D3D11 fail making its
// device, or once its swapchain is on the window, which SDL_GPU can't draw to until that is let go of.
[NotInParallel("windows")]
public class DefaultRendererTests
{
    private const string GaveWay = "drawing with SDL_GPU instead";

    private static async Task<(int ExitCode, string Printed)> RunGallery(string renderer, string fails, bool headless)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("D3D11 is Windows only");
        }

        if (WindowsUiaTests.GalleryExe() is not { } gallery)
        {
            Skip.Test("the Gallery is not built");
            return default;
        }

        var start = new ProcessStartInfo(gallery)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string[] arguments = headless
            ? ["--headless", "-c", "key Tab"]
            : ["--live", "wait 0.3; quit"];
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GPUCS_RENDERER"] = renderer;
        start.Environment["GPUCS_TEST_D3D11_FAILS"] = fails;
        using Process app = Process.Start(start)!;
        Task<string> output = app.StandardOutput.ReadToEndAsync();
        Task<string> errors = app.StandardError.ReadToEndAsync();
        if (!app.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            app.Kill(true);
        }

        string printed = await output + await errors;
        app.WaitForExit();
        return (app.ExitCode, printed);
    }

    [Test]
    [Arguments(false), Arguments(true)]
    public async Task AnAppDrawsWithD3D11UnlessItNamesAnother(bool headless)
    {
        (int exitCode, string printed) = await RunGallery(renderer: "", fails: "", headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("gpu-cs/direct3d11");
        await Assert.That(printed).DoesNotContain(GaveWay);

        (exitCode, printed) = await RunGallery(renderer: "sdl", fails: "", headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via SDL_GPU/");
    }

    [Test]
    [Arguments("device", false), Arguments("window", false), Arguments("device", true)]
    public async Task WhereD3D11CannotStartTheWindowIsDrawnWithSdlGpu(string fails, bool headless)
    {
        (int exitCode, string printed) = await RunGallery(renderer: "", fails, headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains(GaveWay);
        await Assert.That(printed).Contains("via SDL_GPU/");
    }

    [Test]
    public async Task D3D11AskedForByNameIsAnErrorWhereItCannotStart()
    {
        (int exitCode, string printed) = await RunGallery(renderer: "d3d11", fails: "device", headless: false);
        await Assert.That(exitCode).IsNotEqualTo(0);
        await Assert.That(printed).DoesNotContain(GaveWay);
    }
}
