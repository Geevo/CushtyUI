using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Scene;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// An element with an opacity of its own fades with everything in it as one picture, as CSS's opacity does: drawn into
// a layer and the layer drawn once, so its fill doesn't show through its child, nor one child through another.
public class LayerTests
{
    private readonly record struct LayerMsg(int Act);

    private static readonly ColorF Red = new(1, 0, 0, 1), Blue = new(0, 0, 1, 1);

    private sealed class LayerApp(int mode) : App<LayerMsg>
    {
        protected override void Render()
        {
            using (Column().Id(1).Size(300, 200).Fill(ColorF.White))
            {
                switch (mode)
                {
                    case 0: // a red box half faded, filled by a blue child
                        using (Column().Id(2).Absolute(10, 10).Size(100, 100).Fill(Red).Opacity(0.5f))
                        {
                            Box().Id(3).Size(100, 100).Fill(Blue);
                        }

                        break;
                    case 1: // the same inside a group of its own, half faded too
                        using (Column().Id(2).Absolute(10, 10).Size(100, 100).Opacity(0.5f))
                        using (Column().Id(3).Size(100, 100).Fill(Red).Opacity(0.5f))
                        {
                            Box().Id(4).Size(100, 100).Fill(Blue);
                        }

                        break;
                    case 2: // a group whose two children don't overlap
                        using (Row().Id(2).Absolute(10, 10).Opacity(0.5f))
                        {
                            Box().Id(3).Size(50, 50).Fill(Red);
                            Box().Id(4).Size(50, 50).Fill(Blue);
                        }

                        break;
                    case 3: // mode 0 scaled up twice about its centre: the layer covers what the scale reaches
                        using (Column().Id(2).Absolute(100, 50).Size(50, 50).Fill(Red).Opacity(0.5f).Scale(2))
                        {
                            Box().Id(3).Size(50, 50).Fill(Blue);
                        }

                        break;
                    case 4: // a shadow past the group's box is in the layer
                        using (Column().Id(2).Absolute(50, 50).Size(100, 100).Fill(Red).Opacity(0.5f))
                        {
                            Box().Id(3).Size(100, 100).Fill(Blue).Shadow(0, 0, 8, ColorF.Black);
                        }

                        break;
                    case 5: // glass reads what is under it, so a group holding it fades part by part
                        using (Column().Id(2).Absolute(10, 10).Size(100, 100).Fill(Red).Opacity(0.5f))
                        {
                            Box().Id(3).Size(100, 100).Glass();
                        }

                        break;
                }
            }
        }

        protected override void Update(UiContext ui, LayerMsg message) { }
    }

    private static HeadlessHost Open(int mode, FontLibrary fonts)
    {
        var host = new HeadlessHost(new LayerApp(mode),
            new HeadlessOptions { Width = 300, Height = 200, Fonts = fonts });
        host.Settle();
        return host;
    }

    private static Vector3 PixelAt(RgbaImage image, int x, int y)
    {
        Span<byte> pixel = image.Pixel(x, y);
        return new Vector3(pixel[0], pixel[1], pixel[2]);
    }

    private static async Task AssertPixel(RgbaImage image, int x, int y, float red, float green, float blue)
    {
        Vector3 pixel = PixelAt(image, x, y);
        await Assert.That(pixel.X).IsEqualTo(red).Within(2f);
        await Assert.That(pixel.Y).IsEqualTo(green).Within(2f);
        await Assert.That(pixel.Z).IsEqualTo(blue).Within(2f);
    }

    [Test]
    public async Task AFadedBoxDoesntShowThroughItsChild()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(0, fonts);
        // Blue at half over white. Faded part by part it was blue at half over red at half over white: 64, 64, 191.
        await AssertPixel(host.Capture(), 60, 60, 127.5f, 127.5f, 255);
        await Assert.That(host.LastLayers).IsEqualTo(1);
        // Outside the group nothing changed.
        await AssertPixel(host.Capture(), 200, 150, 255, 255, 255);
    }

    [Test]
    public async Task GroupsInsideGroupsFadeOnceEach()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(1, fonts);
        // Blue at a quarter over white.
        await AssertPixel(host.Capture(), 60, 60, 191.25f, 191.25f, 255);
        await Assert.That(host.LastLayers).IsEqualTo(1);
    }

    [Test]
    public async Task AGroupWhosePartsDontOverlapTakesNoLayer()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(2, fonts);
        RgbaImage image = host.Capture();
        await AssertPixel(image, 35, 35, 255, 127.5f, 127.5f);
        await AssertPixel(image, 85, 35, 127.5f, 127.5f, 255);
        await Assert.That(host.LastLayers).IsEqualTo(0);
        await Assert.That(host.LastRenderPasses).IsEqualTo(1);
    }

    [Test]
    public async Task AScaledGroupsLayerCoversWhatTheScaleReaches()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(3, fonts);
        RgbaImage image = host.Capture();
        // The 50 px box at (100, 50) doubled about its centre covers (75, 25) to (175, 125).
        await AssertPixel(image, 80, 30, 127.5f, 127.5f, 255);
        await AssertPixel(image, 170, 120, 127.5f, 127.5f, 255);
        await AssertPixel(image, 70, 20, 255, 255, 255);
        await Assert.That(host.LastLayers).IsEqualTo(1);
    }

    [Test]
    public async Task AShadowPastTheGroupsBoxIsDrawnToo()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(4, fonts);
        RgbaImage image = host.Capture();
        await AssertPixel(image, 100, 100, 127.5f, 127.5f, 255);
        // 4 px out the shadow darkens the white; cut to the group's box, it would be white.
        await Assert.That(PixelAt(image, 46, 100).X).IsLessThan(240f);
        await Assert.That(PixelAt(image, 46, 100).X).IsGreaterThan(200f);
        await Assert.That(host.LastLayers).IsEqualTo(1);
    }

    [Test]
    public async Task AGroupHoldingGlassFadesPartByPart()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(5, fonts);
        await Assert.That(host.LastLayers).IsEqualTo(0);
        await Assert.That(host.LastBackdropSegments).IsEqualTo(1);
    }

    [Test]
    public async Task ANestedLayerKeepsItsOwnOpacityWhenTheGroupAroundItFlattens()
    {
        var scene = new CushtyUI.Scene.Scene();
        int outer = scene.BeginLayer();
        Box(scene, 200); // A, apart from the rest
        int inner = scene.BeginLayer();
        Box(scene, 0); // B and C overlap: a layer
        Box(scene, 0);
        await Assert.That(scene.EndLayer(inner, 0.5f)).IsTrue();
        Box(scene, 100); // E, apart
        // A, the inner layer's composite and E don't overlap: each takes the group's opacity, and B and C keep theirs.
        await Assert.That(scene.EndLayer(outer, 0.5f)).IsFalse();
        QuadPrimitive[] quads = scene.Quads.ToArray();
        await Assert.That(quads[0].Opacity).IsEqualTo(0.5f);
        await Assert.That(quads[1].Opacity).IsEqualTo(1f);
        await Assert.That(quads[2].Opacity).IsEqualTo(1f);
        await Assert.That(quads[3].Kind).IsEqualTo(QuadPrimitive.KindLayer);
        await Assert.That(quads[3].Opacity).IsEqualTo(0.25f);
        await Assert.That(quads[4].Opacity).IsEqualTo(0.5f);
        await Assert.That(scene.Layers.Length).IsEqualTo(1);

        static void Box(CushtyUI.Scene.Scene scene, float x)
        {
            ref QuadPrimitive quad = ref scene.AddQuad();
            quad.Bounds = new Vector4(x, 0, 10, 10);
            quad.Clip = new Vector4(-1000, -1000, 3000, 3000);
            quad.Opacity = 1;
            quad.Background = Vector4.One;
        }
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task FramesWithLayersAllocateNothing()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(1, fonts);
        long worst = 0;
        for (int i = 0; i < 40; i++)
        {
            host.Clock.Set(host.Now + 1.0 / 60);
            host.Compositor.Invalidate();
            host.Pump();
            if (i >= 20)
            {
                worst = Math.Max(worst, host.LastFrameAllocatedBytes);
            }
        }

        await Assert.That(host.LastLayers).IsEqualTo(1);
        await Allocations.AssertNone(worst);
    }
    [Test]
    public async Task TheScriptSaysWhatTheGpuTookAndTheLayersItDrew()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(0, fonts);
        var output = new StringWriter();
        int code = HeadlessScript.Execute(host, new StringReader("gpu 5\nstats\n"), output, interactive: false);
        string text = output.ToString();
        await Assert.That(code).IsEqualTo(0);
        // Timestamps where the adapter has them, else it says so; the layers and passes either way.
        await Assert.That(text.Contains("us over 5 redrawn frame(s)") || text.Contains("no GPU times")).IsTrue();
        await Assert.That(text).Contains("layers 1, passes 3");
        await Assert.That(host.GpuTimes).IsNull();
    }
}
