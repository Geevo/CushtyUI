using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Graphics.D3D11;
using GpuCs.Rendering;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The D3D11 renderer draws what the SDL_GPU one draws, and goes on drawing it after its device is replaced.
public class D3D11RendererTests
{
    private const int Size = 220;

    private static void SkipWithoutD3D11()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("D3D11 is Windows only");
        }
    }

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

    private static int LargestDifference(RgbaImage first, RgbaImage second)
    {
        int largest = 0;
        for (int i = 0; i < first.Pixels.Length; i++)
        {
            largest = Math.Max(largest, Math.Abs(first.Pixels[i] - second.Pixels[i]));
        }

        return largest;
    }

    [Test]
    public async Task ItDrawsWhatTheSdlRendererDraws()
    {
        SkipWithoutD3D11();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost sdl = Open(Scene(), fonts, RendererBackend.SdlGpu);
        using HeadlessHost d3d11 = Open(Scene(), fonts, RendererBackend.D3D11);

        await Assert.That(d3d11.RendererDescription).Contains("direct3d11");
        await Assert.That(d3d11.LastBackdropSegments).IsEqualTo(1);
        await Assert.That(d3d11.LastLayers).IsEqualTo(1);
        await Assert.That(LargestDifference(sdl.Capture(), d3d11.Capture())).IsLessThanOrEqualTo(2);
    }

    [Test]
    public async Task ItDrawsTheSameAfterItsDeviceIsReplacedInSoftwareAndOnTheGpu()
    {
        SkipWithoutD3D11();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Scene(), fonts, RendererBackend.D3D11);
        IRenderer renderer = host.Renderer!;
        RgbaImage before = host.Capture();
        bool startedInSoftware = renderer.IsSoftware;

        renderer.ForceDeviceLoss();
        await Assert.That(renderer.BeginFrame()).IsEqualTo(FrameStatus.DeviceLost);
        renderer.RecreateDevice(AdapterUse.Software);
        await Assert.That(renderer.IsSoftware).IsTrue();
        await Assert.That(LargestDifference(before, host.Capture())).IsLessThanOrEqualTo(4); // WARP rounds its own way

        if (startedInSoftware)
        {
            return; // no GPU here to go back to
        }

        renderer.RecreateDevice(AdapterUse.GpuOnly);
        await Assert.That(renderer.IsSoftware).IsFalse();
        await Assert.That(LargestDifference(before, host.Capture())).IsEqualTo(0);
    }

    [Test]
    [NotInParallel]
    public async Task AClosedRenderersOffscreenDeviceIsReusedByTheNextOne()
    {
        SkipWithoutD3D11();
        using FontLibrary fonts = Headless.BundledFonts();
        int before = D3D11Renderer.OffscreenDeviceCount;
        for (int i = 0; i < 10; i++)
        {
            using HeadlessHost host = Open(Scene(), fonts, RendererBackend.D3D11);
        }

        await Assert.That(D3D11Renderer.OffscreenDeviceCount - before).IsLessThanOrEqualTo(1);
    }
}
