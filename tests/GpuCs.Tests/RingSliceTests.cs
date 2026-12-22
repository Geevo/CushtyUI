using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Rendering;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A ring chart's slices meet with square ends and no line between them, on every renderer.</summary>
public class RingSliceTests
{
    private static readonly ColorF Red = new(1, 0, 0);
    private static readonly ColorF Blue = new(0, 0, 1);

    private static byte[] At(RgbaImage shot, float radius, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        int x = (int)Math.Floor(100 + (radius * Math.Sin(radians)));
        int y = (int)Math.Floor(100 - (radius * Math.Cos(radians)));
        return shot.Pixel(x, y).ToArray();
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.SdlGpu)]
    public async Task SlicesMeetWithSquareEnds(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Box(id: 1).Absolute(0, 0).Size(200).RingSlice(Red, 0, 135, 40);
            ui.Box(id: 2).Absolute(0, 0).Size(200).RingSlice(Blue, 135, 200, 40);
        });
        using var host = new HeadlessHost(
            app, new HeadlessOptions { Width = 200, Height = 200, Fonts = fonts, Renderer = backend });
        host.Settle();
        RgbaImage shot = host.Capture();

        await Assert.That(At(shot, 80, 131).AsSpan().SequenceEqual(new byte[] { 255, 0, 0, 255 })).IsTrue();
        await Assert.That(At(shot, 80, 139).AsSpan().SequenceEqual(new byte[] { 0, 0, 255, 255 })).IsTrue();
        await Assert.That((int)At(shot, 80, 340)[2]).IsEqualTo(0); // no round end past 335
        await Assert.That((int)At(shot, 80, 330)[2]).IsEqualTo(255);
        await Assert.That((int)At(shot, 50, 90)[0]).IsEqualTo(0); // the hole
        for (int radius = 64; radius < 96; radius++)
        {
            byte[] seam = At(shot, radius, 135);
            await Assert.That(seam[0] + seam[2]).IsGreaterThan(245).Because($"radius {radius}"); // no dark line
        }
    }

    [Test]
    public async Task AThickSliceIsAPies()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui => ui.Box(id: 1).Absolute(0, 0).Size(200).RingSlice(Red, 270, 360, 100));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 200, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();
        for (int x = 60; x < 140; x++)
        {
            byte red = shot.Pixel(x, 100)[0];
            await Assert.That((int)red).IsEqualTo(255);
        }
    }
}
