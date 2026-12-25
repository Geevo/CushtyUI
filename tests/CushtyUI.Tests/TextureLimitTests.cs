using CushtyUI.Diagnostics;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

public class TextureLimitTests
{
    private static SceneApp EdgeApp()
    {
        return new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background).Direction(Axis.Row);
            ui.Box().Id(1).Grow();
            ui.Box().Id(2).Size(16, 16).Fill(ui.Theme.Accent).Label("Far edge");
        })
        { Theme = Theme.Light };
    }

    // A device asked for no limits takes 8,192 px a side, so a window across three 4K screens failed validation
    // where the GPU takes 32,768. The device asks for the adapter's own.
    [Test]
    public async Task AWindowWiderThanWebGpusDefaultLimitIsDrawnToItsFarEdge()
    {
        using var host = new HeadlessHost(EdgeApp(), new HeadlessOptions { Width = 9000, Height = 40 });
        host.Settle();
        RectF edge = host.Find("Far edge").Bounds;
        RgbaImage shot = host.Capture();
        byte[] page = shot.Pixel(10, 10).ToArray();
        byte[] accent = shot.Pixel((int)edge.X + 8, (int)edge.Y + 8).ToArray();
        await Assert.That(shot.Width).IsEqualTo(9000);
        await Assert.That(edge.X).IsEqualTo(9000 - 16f);
        await Assert.That(Math.Abs(accent[2] - page[2]) + Math.Abs(accent[0] - page[0])).IsGreaterThan(60);
    }

    // Past the adapter's own limit the window is drawn as far as a texture goes rather than refused.
    [Test]
    public async Task AWindowPastTheAdaptersLimitIsDrawnAsFarAsATextureGoes()
    {
        SkipUndrawn.RequireDrawing();
        using var probe = new HeadlessHost(EdgeApp(), new HeadlessOptions { Width = 64, Height = 40 });
        uint side = probe.Renderer!.MaxTextureSide;
        await Assert.That(side).IsGreaterThanOrEqualTo(8192u);
        using var host = new HeadlessHost(EdgeApp(), new HeadlessOptions { Width = (int)side + 64, Height = 40 });
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(shot.Width).IsEqualTo((int)side);
    }
}
