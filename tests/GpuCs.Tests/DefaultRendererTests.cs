using System.Diagnostics;
using GpuCs.Rendering;

namespace GpuCs.Tests;

// An app draws with its OS's own API, D3D11 on Windows and Vulkan on Linux, and one that can't start gets the
// fallback instead of no window: SDL_GPU in SDL's windows, Vulkan in gpu-cs's own (the Gallery's on Windows, built
// with them as an app is, and Linux's by default, so a Linux test of SDL_GPU asks for SDL's windows). A Mac app draws
// with Metal, which alone draws into its windows.
// The Gallery runs in a process of its own, as the choice is kept for the life of one. GPUCS_TEST_D3D11_FAILS has
// D3D11 fail making its device, or once its swapchain is on the window, which SDL_GPU can't draw to until that is let
// go of; GPUCS_TEST_VULKAN_FAILS=device has Vulkan fail making its device, and GPUCS_TEST_GLES_FAILS=device OpenGL ES
// its context. On Linux OpenGL ES stands in for Vulkan, in gpu-cs's own windows and headless.
[NotInParallel("windows")]
public class DefaultRendererTests
{
    // What a Windows app falls back to in its own windows, as the start line names it.
    private const string FallbackDrawn = "via gpu-cs/vulkan";

    private const string GaveWay = "drawing with Vulkan instead";

    private const string MetalFails = "GPUCS_TEST_METAL_FAILS";

    private static async Task<(int ExitCode, string Printed)> RunGallery(
        string renderer, string fails, bool headless, string failsVariable = "GPUCS_TEST_D3D11_FAILS",
        string? platform = null, bool noDisplay = false, bool glesFails = false)
    {
        if (GalleryExe() is not { } gallery)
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
        start.Environment[failsVariable] = fails;
        if (glesFails)
        {
            start.Environment["GPUCS_TEST_GLES_FAILS"] = "device";
        }

        if (platform != null)
        {
            start.Environment["GPUCS_PLATFORM"] = platform;
        }

        if (noDisplay)
        {
            start.Environment.Remove("WAYLAND_DISPLAY");
            start.Environment.Remove("DISPLAY");
        }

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

    private static string? GalleryExe()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsUiaTests.GalleryExe();
        }

        string dir = AppContext.BaseDirectory;
        for (int up = 0; up < 10 && dir != null; up++, dir = Path.GetDirectoryName(dir)!)
        {
            string candidate = Path.Combine(dir, "samples", "Gallery", "bin", "Release", "net10.0", "Gallery");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void WindowsOnly()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("D3D11 is Windows only");
        }
    }

    private static void MacOnly()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Skip.Test("Metal is the default on macOS only");
        }
    }

    private static void LinuxOnly()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Vulkan is the default on Linux only");
        }
    }

    [Test]
    [Arguments(false), Arguments(true)]
    public async Task AnAppDrawsWithD3D11UnlessItNamesAnother(bool headless)
    {
        WindowsOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "", fails: "", headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("gpu-cs/direct3d11");
        await Assert.That(printed).DoesNotContain(GaveWay);

        (exitCode, printed) = await RunGallery(renderer: "sdl", fails: "", headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains(FallbackDrawn);
    }

    [Test]
    [Arguments("device", false), Arguments("window", false), Arguments("device", true)]
    public async Task WhereD3D11CannotStartTheWindowIsDrawnWithTheFallback(string fails, bool headless)
    {
        WindowsOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "", fails, headless);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains(GaveWay);
        await Assert.That(printed).Contains(FallbackDrawn);
    }

    [Test]
    public async Task D3D11AskedForByNameIsAnErrorWhereItCannotStart()
    {
        WindowsOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "d3d11", fails: "device", headless: false);
        await Assert.That(exitCode).IsNotEqualTo(0);
        await Assert.That(printed).DoesNotContain(GaveWay);
    }

    // A Mac app in gpu-cs's own windows, as one is built, draws with Metal whatever it names: nothing else draws there.
    [Test]
    [Arguments(false), Arguments(true)]
    public async Task AMacAppDrawsWithMetal(bool headless)
    {
        MacOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "", fails: "", headless, MetalFails);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via gpu-cs/metal");

        (exitCode, printed) = await RunGallery(renderer: "sdl", fails: "", headless, MetalFails);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via gpu-cs/metal");
    }

    [Test]
    [Arguments(false), Arguments(true)]
    public async Task WhereMetalCannotStartAMacAppSaysWhy(bool headless)
    {
        MacOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "", fails: "device", headless, MetalFails);
        await Assert.That(exitCode).IsNotEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("GPUCS_TEST_METAL_FAILS=device");
        await Assert.That(printed).DoesNotContain("SDL_GPU/");
        if (!headless)
        {
            await Assert.That(printed).Contains("couldn't start Metal to draw its window");
        }
    }

    [Test]
    public async Task ALinuxAppDrawsWithVulkanUnlessItNamesAnother()
    {
        LinuxOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "", fails: "", headless: true);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via gpu-cs/vulkan");

        (exitCode, printed) = await RunGallery(renderer: "sdl", fails: "", headless: true, platform: "sdl");
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via SDL_GPU/");
    }

    [Test]
    public async Task WhereVulkanCannotStartOnLinuxSdlGpuDraws()
    {
        LinuxOnly();
        (int exitCode, string printed) = await RunGallery(
            renderer: "", fails: "device", headless: true, failsVariable: "GPUCS_TEST_VULKAN_FAILS", platform: "sdl");
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("Vulkan can't start");
        await Assert.That(printed).Contains("via SDL_GPU/");
    }

    [Test]
    [Arguments(true), Arguments(false)]
    public async Task WhereVulkanCannotStartOnLinuxOpenGlEsDraws(bool headless)
    {
        LinuxOnly();
        if (!headless && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is null or "")
        {
            Skip.Test("no Wayland compositor (WAYLAND_DISPLAY)");
        }

        (int exitCode, string printed) = await RunGallery(
            renderer: "", fails: "device", headless, failsVariable: "GPUCS_TEST_VULKAN_FAILS",
            platform: headless ? null : "wayland");
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed)
            .Contains("Vulkan can't start (GPUCS_TEST_VULKAN_FAILS=device); drawing with OpenGL ES");
        await Assert.That(printed).Contains("via gpu-cs/opengles");
    }

    [Test]
    public async Task OpenGlEsAskedForByNameDrawsOnLinux()
    {
        LinuxOnly();
        (int exitCode, string printed) = await RunGallery(renderer: "gles", fails: "", headless: true);
        await Assert.That(exitCode).IsEqualTo(0).Because(printed);
        await Assert.That(printed).Contains("via gpu-cs/opengles");
        await Assert.That(printed).DoesNotContain("can't start");
    }

    // Nothing else draws into gpu-cs's own Wayland window: where neither Vulkan nor OpenGL ES can start the app says
    // so, and what to install, and exits, rather than crash.
    [Test]
    public async Task WhereNoRendererCanStartInGpuCsWaylandWindowTheAppSaysWhatToInstall()
    {
        LinuxOnly();
        if (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is null or "")
        {
            Skip.Test("no Wayland compositor (WAYLAND_DISPLAY)");
        }

        (int exitCode, string printed) = await RunGallery(
            renderer: "", fails: "device", headless: false, failsVariable: "GPUCS_TEST_VULKAN_FAILS",
            platform: "wayland", glesFails: true);
        await Assert.That(exitCode).IsEqualTo(1).Because(printed);
        await Assert.That(printed)
            .Contains("couldn't start Vulkan or OpenGL ES to draw its window (GPUCS_TEST_GLES_FAILS=device)");
        await Assert.That(printed).Contains("mesa-vulkan-drivers");
        await Assert.That(printed).DoesNotContain("Unhandled exception");
    }

    // With no display server to open a window on, the app says how to run it and exits, rather than crash: our own
    // windows by default, and SDL's when asked for.
    [Test]
    [Arguments(null)]
    [Arguments("sdl")]
    public async Task WithNoDisplayALinuxAppSaysHowToRunIt(string? platform)
    {
        LinuxOnly();
        (int exitCode, string printed) = await RunGallery(
            renderer: "", fails: "", headless: false, platform: platform, noDisplay: true);
        await Assert.That(exitCode).IsEqualTo(1).Because(printed);
        await Assert.That(printed).Contains("[gpu-cs] " + GpuCs.Hosting.DesktopPlatform.NoDisplayMessage);
        await Assert.That(printed).DoesNotContain("Unhandled exception");
    }

    // On Linux a GPU comes before the CPU whichever API reaches it, and Vulkan before OpenGL ES on the same.
    [Test]
    [Arguments(AdapterKind.Hardware, AdapterKind.Hardware, RendererBackend.Vulkan)]
    [Arguments(AdapterKind.Hardware, AdapterKind.Software, RendererBackend.Vulkan)]
    [Arguments(AdapterKind.Hardware, AdapterKind.None, RendererBackend.Vulkan)]
    [Arguments(AdapterKind.Software, AdapterKind.Hardware, RendererBackend.Gles)]
    [Arguments(AdapterKind.None, AdapterKind.Hardware, RendererBackend.Gles)]
    [Arguments(AdapterKind.Software, AdapterKind.Software, RendererBackend.Vulkan)]
    [Arguments(AdapterKind.Software, AdapterKind.None, RendererBackend.Vulkan)]
    [Arguments(AdapterKind.None, AdapterKind.Software, RendererBackend.Gles)]
    [Arguments(AdapterKind.None, AdapterKind.None, RendererBackend.Vulkan)]
    public async Task OnLinuxAGpuComesBeforeTheCpuWhicheverApiReachesIt(
        AdapterKind vulkan, AdapterKind gles, RendererBackend picked)
    {
        await Assert.That(GpuCs.Hosting.RendererFactory.LinuxOrder(vulkan, () => gles)).IsEqualTo(picked);
    }

    [Test]
    public async Task OpenGlEsIsNotAskedWhereVulkanHasAGpu()
    {
        bool asked = false;
        RendererBackend picked = GpuCs.Hosting.RendererFactory.LinuxOrder(AdapterKind.Hardware, () =>
        {
            asked = true;
            return AdapterKind.Hardware;
        });
        await Assert.That(picked).IsEqualTo(RendererBackend.Vulkan);
        await Assert.That(asked).IsFalse();
    }

    [Test]
    public async Task TheMessageForNoRendererNamesWhatToInstall()
    {
        string linux = GpuCs.Hosting.RendererFactory.CannotDraw("no device", linux: true, sdlLinked: true);
        await Assert.That(linux).StartsWith("gpu-cs couldn't start Vulkan to draw its window (no device).");
        await Assert.That(linux).Contains("lavapipe");
        await Assert.That(linux).EndsWith("GPUCS_PLATFORM=sdl to draw with SDL_GPU in SDL's window.");
        string waylandOnly = GpuCs.Hosting.RendererFactory.CannotDraw("no device", linux: true, sdlLinked: false);
        await Assert.That(waylandOnly).DoesNotContain("GPUCS_PLATFORM");
        string notLinux = GpuCs.Hosting.RendererFactory.CannotDraw("no device", linux: false, sdlLinked: false);
        string expected = OperatingSystem.IsMacOS() ? "couldn't start Metal" : "graphics driver";
        await Assert.That(notLinux).Contains(expected);
        string both = GpuCs.Hosting.RendererFactory.CannotDraw(
            "no context", linux: true, sdlLinked: false, glesTried: true);
        await Assert.That(both)
            .StartsWith("gpu-cs couldn't start Vulkan or OpenGL ES to draw its window (no context).");
        string mac = GpuCs.Hosting.RendererFactory.CannotDrawOnAMac("no device");
        await Assert.That(mac).StartsWith("gpu-cs couldn't start Metal to draw its window (no device).");
    }
}
