using GpuCs.Diagnostics;
using GpuCs.Hosting;
using GpuCs.Rendering;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A grid of dots, lines and arrows: a diagram's parts.</summary>
// The language is the process's, so each test runs alone.
[NotInParallel]
public class DrawingTests
{
    private static readonly ColorF Red = new(1, 0, 0);
    private static readonly ColorF Blue = new(0, 0, 1);

    private static HeadlessHost Open(SceneApp app, FontLibrary fonts, RendererBackend backend = default) =>
        new(app, new HeadlessOptions
        {
            Width = 200,
            Height = 200,
            Fonts = fonts,
            Renderer = backend,
        });

    private static int RedAt(RgbaImage shot, int x, int y) => shot.Pixel(x, y)[0];

    [Test]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Gles)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.SdlGpu)]
    public async Task DotsSitInTheMiddleOfEachSquare(RendererBackend backend)
    {
        OwnRendererTests.SkipWithout(backend);
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Box(id: 1).Absolute(0, 0).Size(200, 100).Dots(Red, 20, 6);
            ui.Box(id: 2).Absolute(0, 100).Size(200, 100).Dots(Red, 20, 6, Blue);
        });
        using HeadlessHost host = Open(app, fonts, backend);
        host.Settle();
        RgbaImage shot = host.Capture();

        for (int x = 10; x < 200; x += 20)
        {
            await Assert.That(RedAt(shot, x, 10)).IsEqualTo(255);
            await Assert.That(RedAt(shot, x, 90)).IsEqualTo(255);
            await Assert.That(RedAt(shot, x + 5, 10)).IsEqualTo(0); // past its edge
            await Assert.That(RedAt(shot, x, 20)).IsEqualTo(0); // between two rows
        }

        await Assert.That(shot.Pixel(20, 120).SequenceEqual(new byte[] { 0, 0, 255, 255 })).IsTrue();
        await Assert.That(shot.Pixel(10, 110).SequenceEqual(new byte[] { 255, 0, 0, 255 })).IsTrue();
    }

    [Test]
    public async Task ACheckerMadeByHandIsNotDots()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var fill = new GradientFill(GradientKind.Checker, Red, Blue, Width: 20);
        using HeadlessHost host = Open(new SceneApp(ui => ui.Root.Gradient(fill)), fonts);
        host.Settle();
        RgbaImage shot = host.Capture();
        await Assert.That(RedAt(shot, 2, 2)).IsEqualTo(255);
        await Assert.That(RedAt(shot, 22, 2)).IsEqualTo(0);
    }

    [Test]
    [Arguments("en", false)]
    [Arguments("ar", false)]
    [Arguments("ar", true)]
    public async Task ALineAndAnArrowRunFromPointToPoint(string language, bool keepsLeftToRight)
    {
        string before = AppLanguage.Shown;
        AppLanguage.Set(language);
        try
        {
            using FontLibrary fonts = Headless.BundledFonts();
            var app = new SceneApp(ui =>
            {
                ui.Root.Fill(new ColorF(0, 0, 0)).Mirror(!keepsLeftToRight);
                ui.Line(20, 20, 100, 80, Red, 4);
                ui.Arrow(20, 120, 100, 180, Red, 4);
            });
            using HeadlessHost host = Open(app, fonts);
            host.Settle();
            RgbaImage shot = host.Capture();
            bool mirrored = language == "ar" && !keepsLeftToRight;
            int At(int x, int y) => RedAt(shot, mirrored ? 199 - x : x, y);

            await Assert.That(At(21, 21)).IsGreaterThan(200); // both ends and the middle
            await Assert.That(At(60, 50)).IsEqualTo(255);
            await Assert.That(At(99, 79)).IsGreaterThan(200);
            await Assert.That(At(20, 80)).IsEqualTo(0); // and not the other way
            await Assert.That(At(106, 85)).IsEqualTo(0); // nor past its end

            await Assert.That(At(60, 150)).IsEqualTo(255);
            await Assert.That(At(97, 178)).IsGreaterThan(200); // the tip
            await Assert.That(At(103, 183)).IsEqualTo(0);
            await Assert.That(At(86, 175)).IsGreaterThan(200); // the head is wider than the shaft
            await Assert.That(At(24, 129)).IsEqualTo(0);
            await Assert.That(host.Check()).IsEmpty();
        }
        finally
        {
            AppLanguage.Set(before);
        }
    }

    [Test]
    public async Task AnArrowHasNoGapBeforeItsHead()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Arrow(10, 100, 180, 100, Red, 4);
            ui.Arrow(50, 50, 50, 50, Red); // no length: nothing drawn, nothing thrown
        });
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        RgbaImage shot = host.Capture();
        for (int x = 11; x < 174; x++)
        {
            await Assert.That(RedAt(shot, x, 100)).IsEqualTo(255).Because($"x {x}");
        }
    }

    // The middle of what a column of pixels shows of a line, from top down.
    private static float MiddleAt(RgbaImage shot, int x, int top, int height)
    {
        float sum = 0, weighted = 0;
        for (int y = top; y < top + height; y++)
        {
            int red = RedAt(shot, x, y);
            sum += red;
            weighted += red * (y - top);
        }

        return weighted / sum;
    }

    // Each piece's box went to whole pixels, so a curve drawn as short lines had a step where two of them met.
    [Test]
    [Arguments("en")]
    [Arguments("ar")]
    public async Task ALineInPiecesLiesWhereItDoesInOne(string language)
    {
        const int Pieces = 9;
        string before = AppLanguage.Shown;
        AppLanguage.Set(language);
        try
        {
            using FontLibrary fonts = Headless.BundledFonts();
            var app = new SceneApp(ui =>
            {
                ui.Root.Fill(new ColorF(0, 0, 0));
                for (int i = 0; i < Pieces; i++)
                {
                    ui.Line(10 + (i * 20), 40 + (i * 1.3f), 30 + (i * 20), 41.3f + (i * 1.3f), Red, 3, id: i);
                }

                ui.Line(10, 140, 190, 140 + (Pieces * 1.3f), Red, 3);
            });
            using HeadlessHost host = Open(app, fonts);
            host.Settle();
            RgbaImage shot = host.Capture();
            for (int x = 14; x < 186; x++)
            {
                float apart = MathF.Abs(MiddleAt(shot, x, 20, 60) - MiddleAt(shot, x, 120, 60));
                await Assert.That(apart).IsLessThan(0.15f).Because($"x {x}");
            }
        }
        finally
        {
            AppLanguage.Set(before);
        }
    }

    [Test]
    public async Task AClickGoesThroughALine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int clicks = 0;
        var app = new SceneApp(
            ui =>
            {
                ui.Button("Under", new Msg()).Absolute(50, 80).Size(100, 40);
                ui.Line(0, 100, 200, 100);
                ui.Arrow(0, 100, 200, 100);
            },
            _ => clicks++);
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Click(100, 100);
        await Assert.That(clicks).IsEqualTo(1);
    }
}
