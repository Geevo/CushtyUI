using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Skeleton screens: blocks standing in for content while it loads, with one light sweeping across them, run by the
// compositor so the app doesn't render while it waits.
public class SkeletonTests
{
    private const int WindowWidth = 600;

    private sealed class AvatarApp : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Column(key: 1, label: "Profile", busy: true, padding: (100, 60)))
            {
                ui.Skeleton(key: 1, size: 60, radius: 30);
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    // Moves the clock on to `at` seconds into the sweep's cycle in a window WindowWidth wide.
    private static void SweepTo(HeadlessHost host, double at)
    {
        double cycle = (WindowWidth + 280.0) / Compositor.SweepSpeed + Ui<SubMsg>.SkeletonRest;
        double now = host.Now - Math.Floor(host.Now / cycle) * cycle;
        double wait = at - now;
        if (wait < 0.02)
        {
            wait += cycle;
        }

        host.Advance(wait);
    }

    private static int Brightness(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return pixel[0] + pixel[1] + pixel[2];
    }

    [Test]
    public async Task TheLightSweepsWithoutRenderingAndKeepsToARoundBlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AvatarApp();
        var options = new HeadlessOptions { Width = WindowWidth, Height = 200, Fonts = fonts };
        using var host = new HeadlessHost(app, options);
        host.Settle();
        int renders = app.RenderStats.RenderCount;

        // Off the window's right, resting: the block is its own colour.
        SweepTo(host, 1.0);
        RgbaImage resting = host.Capture();

        // 0.3 s in, the 280 px light is from x -10 to 270, over all of the block at x 100 to 160.
        SweepTo(host, 0.3);
        RgbaImage lit = host.Capture();
        await Assert.That(Brightness(lit, 130, 90)).IsGreaterThan(Brightness(resting, 130, 90) + 6);

        // The block's corner, outside its circle, is the window's background, lit or not.
        await Assert.That(Math.Abs(Brightness(lit, 102, 62) - Brightness(lit, 50, 30))).IsLessThan(4);
        await Assert.That(app.RenderStats.RenderCount).IsEqualTo(renders);

        // What holds it says it's loading; the block itself is a decoration.
        SemanticNode profile = host.Semantics().First(node => node.Name == "Profile");
        await Assert.That(profile.State.HasFlag(SemanticState.Busy)).IsTrue();
    }

    // The light rests off its block between crossings, where it isn't drawn; the compositor must still ask for
    // frames then, or the sweep stops until something else draws. Capture draws regardless, so step frames.
    [Test]
    public async Task TheSweepKeepsAskingForFramesWhileItsLightIsOffTheBlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = WindowWidth, Height = 200, Fonts = fonts };
        using var host = new HeadlessHost(new AvatarApp(), options);
        host.Settle();
        double cycle = (WindowWidth + 280.0) / Compositor.SweepSpeed + Ui<SubMsg>.SkeletonRest;
        int frames = (int)Math.Ceiling(2 * cycle * 60);
        int stopped = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            host.Advance(1.0 / 60);
            if (!host.Compositor.IsLooping)
            {
                stopped++;
            }
        }

        await Assert.That(stopped).IsEqualTo(0);
    }

    private sealed class FarDownApp : UiApp<SubMsg>
    {
        protected override void Render(Ui<SubMsg> ui)
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Column(
                key: 1,
                fillWidth: true,
                fillHeight: true,
                scroll: ScrollMode.Vertical,
                padding: 20,
                gap: 900))
            {
                ui.Text("Top", key: 1);
                using (ui.Column(key: 2, label: "Far down", busy: true))
                {
                    ui.Skeleton(key: 1, width: 200);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    // film on an element below the window scrolls to it as shot does; it threw on a negative height.
    [Test]
    public async Task FilmScrollsToAnElementBelowTheWindow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts };
        using var host = new HeadlessHost(new FarDownApp(), options);
        host.Settle();
        string path = Path.Combine(Path.GetTempPath(), $"gpucs-film-{Environment.ProcessId}.png");
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader($"film {path} 0.1 \"Far down\" pad=0\n"), output,
            interactive: false);
        File.Delete(path);
        await Assert.That(code).IsEqualTo(0);
        await Assert.That(output.ToString()).Contains("frames of 360x14");
    }
}
