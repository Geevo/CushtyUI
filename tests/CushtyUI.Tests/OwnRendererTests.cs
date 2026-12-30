using CushtyUI.Diagnostics;
using CushtyUI.Graphics.D3D11;
using CushtyUI.Graphics.Metal;
using CushtyUI.Graphics.Vulkan;
using CushtyUI.Hosting;
using CushtyUI.Rendering;
using CushtyUI.Text.FreeType;
using VulkanGpu = CushtyUI.Graphics.Vulkan.Gpu;

namespace CushtyUI.Tests;

// CushtyUI's own renderers, D3D11's, Vulkan's, OpenGL ES's and Metal's, draw what the SDL_GPU one draws, and go on
// drawing it after their device is replaced.
public class OwnRendererTests
{
    private const int Size = 220;

    internal static void SkipWithout(RendererBackend backend)
    {
        SkipUndrawn.RequireDrawing();
        bool isHere = backend switch
        {
            RendererBackend.D3D11 => OperatingSystem.IsWindows(),
            RendererBackend.Gles => OperatingSystem.IsLinux(),
            RendererBackend.Metal => OperatingSystem.IsMacOS(),
            _ => OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
        };
        if (!isHere)
        {
            Skip.Test($"{backend} isn't on this system");
        }

        if (backend is RendererBackend.Vulkan or TestBackend.SdlGpu)
        {
            DefaultRendererTests.NeedsVulkan();
        }

        if (backend == TestBackend.SdlGpu)
        {
            Ports.Oracle.RequireSdl();
        }
    }

    private static int OffscreenDevices(RendererBackend backend) => backend switch
    {
        RendererBackend.D3D11 => D3D11Renderer.OffscreenDeviceCount,
        RendererBackend.Metal => MetalRenderer.OffscreenDeviceCount,
        _ => VulkanRenderer.OffscreenDeviceCount,
    };

    // Text, a gradient, glass over stripes and a faded group: each kind of pass, shader path and texture.
    private static SceneApp Scene() => new(ui =>
    {
        ui.Root.Fill(new ColorF(0, 0, 0));
        for (int stripe = 0; stripe < Size / 12; stripe++)
        {
            ui.Box().Id(stripe + 1).Absolute(stripe * 12, 0).Size(6, Size).Fill(new ColorF(1, 1, 1));
        }

        ui.Text("Same picture").Id(99).Absolute(8, 8).TextColor(new ColorF(1, 0.5f, 0));
        ui.Box().Id(100).Absolute(60, 50).Size(100, 110).Radius(12).Glass(Theme.Dark.Glass);
        using (ui.Column().Id(101).Absolute(0, 110).Size(50, 50).Fill(new ColorF(1, 0, 0)).Opacity(0.5f))
        {
            ui.Box().Id(102).Size(50, 50).Fill(new ColorF(0, 0, 1));
        }
    })
    { Theme = Theme.Dark };

    private static HeadlessHost Open(SceneApp app, FontLibrary fonts, RendererBackend backend)
    {
        var host = new HeadlessHost(
            app, new HeadlessOptions { Width = Size, Height = Size, Fonts = fonts, Renderer = backend });
        app.Rerender();
        host.Settle();
        return host;
    }

    internal static int LargestDifference(RgbaImage first, RgbaImage second)
    {
        int largest = 0;
        for (int i = 0; i < first.Pixels.Length; i++)
        {
            largest = Math.Max(largest, Math.Abs(first.Pixels[i] - second.Pixels[i]));
        }

        return largest;
    }

    private static string Named(RendererBackend backend) => backend switch
    {
        RendererBackend.D3D11 => "CushtyUI/direct3d11",
        RendererBackend.Gles => "CushtyUI/opengles",
        RendererBackend.Metal => "CushtyUI/metal",
        _ => "CushtyUI/vulkan",
    };

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ItDrawsWhatTheSdlRendererDraws(RendererBackend backend)
    {
        SkipWithout(backend);
        SkipWithout(TestBackend.SdlGpu);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost sdl = Open(Scene(), fonts, TestBackend.SdlGpu);
        using HeadlessHost own = Open(Scene(), fonts, backend);

        await Assert.That(own.RendererDescription).Contains(Named(backend));
        await Assert.That(own.LastBackdropSegments).IsEqualTo(1);
        await Assert.That(own.LastLayers).IsEqualTo(1);
        await Assert.That(LargestDifference(sdl.Capture(), own.Capture())).IsLessThanOrEqualTo(2);
    }

    // OpenGL ES draws into a window as GL does, rows bottom up, turned over by the shaders and by the copy of a frame
    // with glass into it; off screen it draws a pbuffer as it would a window (CUSHTY_TEST_GLES_TARGET=window).
    [Test]
    [NotInParallel("gles")]
    public async Task OpenGlEsDrawsTheSameIntoAWindowAsIntoATexture()
    {
        SkipWithout(RendererBackend.Gles);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost texture = Open(Scene(), fonts, RendererBackend.Gles);
        Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_TARGET", "window");
        try
        {
            using HeadlessHost window = Open(Scene(), fonts, RendererBackend.Gles);
            await Assert.That(window.LastBackdropSegments).IsEqualTo(1);
            // A frame or its glass turned over differs by far more. NVIDIA's driver blurs the glass's copy of the
            // window a level apart from the texture's, in 2 of the picture's 193,600 values.
            await Assert.That(LargestDifference(texture.Capture(), window.Capture())).IsLessThanOrEqualTo(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_TARGET", null);
        }
    }

    // OpenGL ES 3.1 reads the quads' data from storage buffers; 3.0, and WebGL 2, from textures
    // (CUSHTY_TEST_GLES_DATA=textures).
    [Test]
    [NotInParallel("gles")]
    public async Task OpenGlEsDrawsTheSameFromBuffersAsFromTextures()
    {
        SkipWithout(RendererBackend.Gles);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost buffers = Open(Scene(), fonts, RendererBackend.Gles);
        Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_DATA", "textures");
        try
        {
            using HeadlessHost textures = Open(Scene(), fonts, RendererBackend.Gles);
            await Assert.That(textures.LastBackdropSegments).IsEqualTo(1);

            // An AMD GPU rounds a blended pixel by a level between the two shaders.
            int allowed = buffers.RendererDescription.Contains("AMD", StringComparison.Ordinal) ? 1 : 0;
            await Assert.That(LargestDifference(buffers.Capture(), textures.Capture())).IsLessThanOrEqualTo(allowed);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_DATA", null);
        }
    }

    // The device that replaces a lost one can be another driver's, one without the storage buffers the first had.
    [Test]
    [NotInParallel("gles")]
    public async Task OpenGlEsDrawsTheSameAfterADeviceWithBuffersIsReplacedByOneWithout()
    {
        SkipWithout(RendererBackend.Gles);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Scene(), fonts, RendererBackend.Gles);
        RgbaImage before = host.Capture();
        IRenderer renderer = host.Renderer!;
        Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_DATA", "textures");
        try
        {
            renderer.ForceDeviceLoss();
            renderer.RecreateDevice(renderer.IsSoftware ? AdapterUse.Software : AdapterUse.GpuOnly);
            await Assert.That(LargestDifference(before, host.Capture())).IsLessThanOrEqualTo(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CUSHTY_TEST_GLES_DATA", null);
        }
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ItDrawsTheSameAfterItsDeviceIsReplacedInSoftwareAndOnTheGpu(RendererBackend backend)
    {
        SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Scene(), fonts, backend);
        IRenderer renderer = host.Renderer!;
        RgbaImage before = host.Capture();
        bool startedInSoftware = renderer.IsSoftware;

        renderer.ForceDeviceLoss();
        await Assert.That(renderer.BeginFrame()).IsEqualTo(FrameStatus.DeviceLost);
        renderer.RecreateDevice(AdapterUse.Software);
        if (backend == RendererBackend.D3D11)
        {
            await Assert.That(renderer.IsSoftware).IsTrue(); // Windows has WARP; a CPU Vulkan driver is an extra
        }

        await Assert.That(LargestDifference(before, host.Capture())).IsLessThanOrEqualTo(4); // a CPU rounds its own way

        if (startedInSoftware)
        {
            return; // no GPU here to go back to
        }

        renderer.RecreateDevice(AdapterUse.GpuOnly);
        await Assert.That(renderer.IsSoftware).IsFalse();
        await Assert.That(LargestDifference(before, host.Capture())).IsEqualTo(0);
    }

    // What a hidden window gives back is made again, all of it, by the first frame after.
    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    public async Task ItDrawsTheSameAfterLettingGoOfWhatIsAsLargeAsTheWindow(RendererBackend backend)
    {
        SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Scene(), fonts, backend);
        RgbaImage before = host.Capture();
        for (int i = 0; i < 2; i++)
        {
            host.Renderer!.ReleaseWindowSized();
            await Assert.That(LargestDifference(before, host.Capture())).IsEqualTo(0);
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Metal)]
    public async Task AClosedRenderersOffscreenDeviceIsReusedByTheNextOne(RendererBackend backend)
    {
        SkipUndrawn.RequireDrawing();
        SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        int before = OffscreenDevices(backend);
        for (int i = 0; i < 10; i++)
        {
            using HeadlessHost host = Open(Scene(), fonts, backend);
        }

        await Assert.That(OffscreenDevices(backend) - before).IsLessThanOrEqualTo(1);
    }

    [Test]
    [NotInParallel]
    public async Task VulkanWindowsShareADeviceAndMoveTogetherToANewOneWhenItIsLost()
    {
        SkipWithout(RendererBackend.Vulkan);
        VulkanGpu first = VulkanGpu.TakeForWindow(AdapterUse.Display);
        if (first.IsSoftware)
        {
            first.GiveBack(lost: false);
            Skip.Test("No GPU here, and one on the CPU isn't shared");
        }

        VulkanGpu second = VulkanGpu.TakeForWindow(AdapterUse.Display);
        await Assert.That(second).IsSameReferenceAs(first);

        first.GiveBack(lost: true);
        VulkanGpu firstAfter = VulkanGpu.TakeForWindow(AdapterUse.GpuOnly);
        second.GiveBack(lost: true);
        VulkanGpu secondAfter = VulkanGpu.TakeForWindow(AdapterUse.GpuOnly);
        await Assert.That(firstAfter).IsNotSameReferenceAs(first);
        await Assert.That(secondAfter).IsSameReferenceAs(firstAfter);

        firstAfter.GiveBack(lost: false);
        secondAfter.GiveBack(lost: false);
    }
}
