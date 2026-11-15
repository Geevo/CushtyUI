using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A dialog that grows by a line: centred, so it moves up by half the line as it grows.</summary>
public class DialogMotionTests
{
    private const int W = 480, H = 360;

    private sealed class Grow { public bool Error; }
    private static readonly GpuCs.Imaging.VectorPath Plus = GpuCs.Imaging.VectorPath.Parse("M12 5v14M5 12h14").WithStroke(2);

    private static HeadlessHost Open(Grow g, FontLibrary fonts, float scale, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Dialog().Key(900).OnDismiss(Msg.None).Label("Rename").Begin())
            {
                ui.Text("Rename the document").Key(1);
                ui.Icon(Plus).Key(3).Size(20, 20);
                if (g.Error) ui.Text("The name can't be empty.").Key(2);
            }
        });
        var host = new HeadlessHost(app, new HeadlessOptions { Width = W, Height = H, Fonts = fonts, Render = true, Scale = scale });
        host.Settle();
        return host;
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task TextInADialogThatGrowsMovesWithItAndLandsOnItsRestPixels(float scale)
    {
        // The dialog's own edges move by fractions of a pixel, but its text snapped to whole pixels every frame:
        // it stepped a pixel at a time against the card through the slow end of the move, as a sliding page did.
        using FontLibrary fonts = Headless.BundledFonts();
        var g = new Grow();
        using HeadlessHost host = Open(g, fonts, scale, out SceneApp app);
        int title = TitleVisual(app);
        host.Compositor.TryGetOnScreen(title, host.Now, out RectF start, out _);
        g.Error = true;
        app.Rerender();
        host.Pump();
        RectF rest;
        using (HeadlessHost grown = Open(new Grow { Error = true }, fonts, scale, out SceneApp other))
            grown.Compositor.TryGetOnScreen(TitleVisual(other), grown.Now, out rest, out _);
        await Assert.That(start.Y - rest.Y).IsGreaterThan(4f); // it moves up

        var offsets = new List<float>();
        var shots = new List<RgbaImage>();
        RgbaImage? before = null; // the last frame before it rests
        for (int i = 0; i < 600; i++)
        {
            host.Advance(1.0 / 240, 1.0 / 240);
            host.Compositor.TryGetOnScreen(title, host.Now, out RectF r, out _);
            float d = (r.Y - rest.Y) * scale;
            if (MathF.Abs(d) < 0.001f) break;
            if (MathF.Abs(d) < 0.05f) before = host.Capture();
            if (MathF.Abs(d) > 6 || MathF.Abs(d) < 0.05f || shots.Count == 24) continue;
            offsets.Add(d);
            shots.Add(host.Capture());
        }
        host.Settle();
        RgbaImage settled = host.Capture();
        await Assert.That(shots.Count).IsGreaterThan(8);

        // The centre of the title's ink follows the exact place the title is at, and settled it is where it was going.
        int top = (int)((rest.Y - 8) * scale), bottom = (int)((rest.Bottom + 8) * scale);
        int left = (int)((rest.X + 2) * scale), right = (int)((rest.X + 120) * scale);
        Span<byte> fill = settled.Pixel(left, top);
        int ground = fill[0] + fill[1] + fill[2];
        float at = InkCentre(settled, top, bottom, left, right, ground);
        float worst = 0;
        for (int i = 0; i < shots.Count; i++)
            worst = MathF.Max(worst, MathF.Abs(InkCentre(shots[i], top, bottom, left, right, ground) - at - offsets[i]));
        await Assert.That(worst).IsLessThan(0.05f);

        // And its last step, into place, changes no pixel by more than a level or two, the icon's neither.
        int pop = 0;
        for (int i = 0; i < settled.Pixels.Length; i++)
            pop = Math.Max(pop, Math.Abs(before!.Pixels[i] - settled.Pixels[i]));
        await Assert.That(pop).IsLessThan(8);
    }

    private static int TitleVisual(SceneApp app)
    {
        ElementTree<Msg> t = app.Tree;
        int dialog = t.FindChild(ElementTree<Msg>.RootVisualId, 900);
        return t.FindChild(dialog, 1);
    }

    // The ink-weighted mean row of the box [left, right) × [top, bottom), against the ground's brightness.
    private static float InkCentre(RgbaImage image, int top, int bottom, int left, int right, int ground)
    {
        double sum = 0, weight = 0;
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                Span<byte> p = image.Pixel(x, y);
                double ink = Math.Abs(p[0] + p[1] + p[2] - ground);
                sum += ink * y;
                weight += ink;
            }
        return (float)(sum / weight);
    }
}
