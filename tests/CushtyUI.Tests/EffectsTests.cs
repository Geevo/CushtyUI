using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Rendering;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

public class EffectsTests
{
    private static HeadlessHost Host(Action<Ui<Msg>> render, int width = 400, int height = 300, float scale = 1) =>
        new(new SceneApp(render), new HeadlessOptions { Width = width, Height = height, Scale = scale });

    [Test]
    [Arguments(1f)]
    [Arguments(2f)]
    public async Task IconsMatchTheirGolden(float scale)
    {
        using var host = Host(Icons.Scene, 620, 220, scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, Headless.GoldenAt("icons", scale));
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task IconsAreImagesNamedByTheirLabel()
    {
        using var host = Host(Icons.Scene, 520, 220, 1);
        host.Settle();
        SemanticNode heart = host.Find("Favourite", Role.Image);
        await Assert.That(heart.Bounds.Width).IsEqualTo(32f);
        await Assert.That(host.Dump()).DoesNotContain("unnamed");
        await Assert.That(host.Compositor.Glyphs!.PathCount).IsGreaterThan(Icons.All.Length * 3 - 1);
    }

    /// <summary>
    /// A straight shadow edge, far from the corners, against the analytic Gaussian: alpha(d) = a·½·erfc(d / (σ√2))
    /// with σ = blur / 2, d the distance from the casting edge.
    /// </summary>
    [Test]
    [Arguments(8f, 1f)]
    [Arguments(20f, 1f)]
    [Arguments(12f, 2f)]
    public async Task AShadowEdgeIsTheGaussianIntegral(float blur, float scale)
    {
        const float Alpha = 0.6f, BoxX = 60, BoxWidth = 200;
        using var host = Host(ui =>
        {
            ui.Root.Fill(ColorF.White);
            ui.Box().Absolute(BoxX, 40).Size(BoxWidth, 200).Shadow(0, 0, blur, new ColorF(0, 0, 0, Alpha));
        }, 400, 280, scale);
        host.Settle();
        RgbaImage img = host.Capture();
        double sigma = blur / 2.0, worst = 0;
        int y = (int)(140 * scale); // the middle of the box's height
        for (int px = (int)((BoxX + BoxWidth) * scale); px < (int)((BoxX + BoxWidth + 3 * blur) * scale); px++)
        {
            double distance = (px + 0.5) / scale - (BoxX + BoxWidth);
            double alpha = Alpha * 0.5 * Erfc(distance / (sigma * Math.Sqrt(2)));
            double expected = 255 * (1 - alpha);
            worst = Math.Max(worst, Math.Abs(img.Pixel(px, y)[0] - expected));
        }

        await Assert.That(worst).IsLessThanOrEqualTo(3.0);
        // Under the box itself: cut out, the white shows through.
        await Assert.That(img.Pixel((int)((BoxX + 20) * scale), y)[0]).IsEqualTo((byte)255);
    }

    [Test]
    public async Task ARadialGradientToTheEdgesFadesOutAtTheRim()
    {
        // White to clear on black, in a 200 px circle: to the corners, the rim is still about 30% white; to the edges,
        // it has faded out. Both start white at the centre.
        var white = new ColorF(1, 1, 1);
        using var host = Host(ui =>
        {
            ui.Root.Fill(new ColorF(0, 0, 0));
            ui.Box().Absolute(20, 20).Size(200, 200).Radius(100).RadialGradient(white, white.WithAlpha(0));
            ui.Box()
                .Absolute(240, 20)
                .Size(200, 200)
                .Radius(100)
                .RadialGradient(white, white.WithAlpha(0), RadialExtent.Edges);
        }, 460, 240, 1);
        host.Settle();
        RgbaImage img = host.Capture();
        await Assert.That((int)img.Pixel(120, 120)[0]).IsGreaterThan(245);
        await Assert.That((int)img.Pixel(340, 120)[0]).IsGreaterThan(245);
        // 3 px in from the rim, at the middle of the right side.
        await Assert.That((int)img.Pixel(216, 120)[0]).IsGreaterThan(60);
        await Assert.That((int)img.Pixel(436, 120)[0]).IsLessThan(10);
    }

    // Abramowitz and Stegun 7.1.26 is too coarse; this is the complementary error function to 1e-7.
    private static double Erfc(double x)
    {
        double magnitude = Math.Abs(x), factor = 1 / (1 + 0.5 * magnitude);
        double polynomial = factor * (1.00002368 + factor * (0.37409196 + factor * (0.09678418 + factor * (-0.18628806
            + factor * (0.27886807 + factor * (-1.13520398 + factor * (1.48851587 + factor * (-0.82215223
            + factor * 0.17087277))))))));
        double result = factor * Math.Exp(-magnitude * magnitude - 1.26551223 + polynomial);
        return x >= 0 ? result : 2 - result;
    }

    [Test]
    [Arguments(7, 5)]
    [Arguments(-3, 11)]
    public async Task ShadowsGradientsAndIconsMoveUnchangedByAnIntegerTranslation(int dx, int dy)
    {
        static void Both(Ui<Msg> ui, float ox, float oy)
        {
            Scenes.Effects(ui, ox, oy);
            using (ui.Row().Absolute(0, 166).Gap(8)) // placed in the padded root: it moves with it
            {
                foreach (VectorPath path in Icons.All)
                {
                    ui.Icon(path).Size(20, 20).TextColor(new ColorF(0.1f, 0.1f, 0.2f)).Role(Role.Decoration);
                }
            }
        }

        using var original = Host(ui => Both(ui, 0, 0), 420, 240);
        using var moved = Host(ui => Both(ui, dx, dy), 420, 240);
        original.Settle();
        moved.Settle();
        RgbaImage ia = original.Capture(), ib = moved.Capture();
        int compared = 0, differing = 0;
        // Away from the right and bottom edges, which the padding moves the content towards.
        for (int y = 30; y < ia.Height - 20; y++)
        {
            for (int x = 30; x < ia.Width - 20; x++)
            {
                compared++;
                Span<byte> pixel = ia.Pixel(x, y), movedPixel = ib.Pixel(x + dx, y + dy);
                for (int channel = 0; channel < 4; channel++)
                {
                    if (Math.Abs(pixel[channel] - movedPixel[channel]) > 1)
                    {
                        differing++;
                        break;
                    }
                }
            }
        }

        if (differing > 0)
        {
            Headless.SaveFailure($"effects-translate{dx}_{dy}", ia, ib);
        }

        await Assert.That(compared).IsGreaterThan(60_000);
        await Assert.That(differing).IsEqualTo(0);
    }

    [Test]
    public async Task AShadowAndGradientChangeAnimateThenSettleToTheirTarget()
    {
        bool raised = false;
        static void Card(Ui<Msg> ui, bool up)
        {
            ui.Root.Pad(40).Fill(new ColorF(0.93f, 0.94f, 0.96f));
            ui.Box().Size(120, 80).Radius(10).Animate(SpringSpec.Smooth)
                .LinearGradient(
                    up ? new ColorF(0.3f, 0.55f, 1f) : new ColorF(0.9f, 0.9f, 0.9f),
                    up ? new ColorF(0.5f, 0.2f, 0.8f) : ColorF.White,
                    up ? 90 : 180)
                .Shadow(0, up ? 12 : 2, up ? 28 : 4, new ColorF(0, 0, 0, up ? 0.4f : 0.2f));
        }

        var app = new SceneApp(ui => Card(ui, raised));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 240, Height = 200 });
        host.Settle();
        RgbaImage before = host.Capture();
        raised = true;
        app.Rerender();
        host.Advance(0.05);
        RgbaImage mid = host.Capture();
        double took = host.Settle();
        RgbaImage after = host.Capture();
        int frames = host.FramesRendered;
        host.Settle();
        await Assert.That(host.FramesRendered).IsEqualTo(frames); // idle: no more frames
        await Assert.That(took).IsLessThan(1.5);

        using var direct = Host(ui => Card(ui, true), 240, 200);
        direct.Settle();
        RgbaImage target = direct.Capture();
        await Assert.That(MaxDiff(after, target)).IsLessThanOrEqualTo(1);
        await Assert.That(MaxDiff(mid, before)).IsGreaterThan(8);  // moving ...
        await Assert.That(MaxDiff(mid, target)).IsGreaterThan(8);  // ... and not there yet
    }

    [Test]
    public async Task RemovingAShadowFadesItOut()
    {
        bool shadow = true;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(40).Fill(ColorF.White);
            Element<Msg> box = ui.Box().Size(100, 60).Fill(ColorF.White).Animate(SpringSpec.Smooth);
            if (shadow)
            {
                box.Shadow(0, 8, 16, new ColorF(0, 0, 0, 0.5f));
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 180 });
        host.Settle();
        byte under = host.Capture().Pixel(90, 104)[0]; // just under the box (bottom 100): in the shadow
        shadow = false;
        app.Rerender();
        host.Advance(0.05);
        byte fading = host.Capture().Pixel(90, 104)[0];
        host.Settle();
        byte gone = host.Capture().Pixel(90, 104)[0];
        await Assert.That(under).IsLessThan((byte)200);
        await Assert.That(fading).IsGreaterThan(under);
        await Assert.That(fading).IsLessThan((byte)255);
        await Assert.That(gone).IsEqualTo((byte)255);
    }

    [Test]
    [NotInParallel] // allocation counters and the no-GC region are process-wide
    public async Task AnimatingShadowsAndGradientsAllocatesNothing()
    {
        bool raised = false;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(24).Gap(16).Fill(new ColorF(0.93f, 0.94f, 0.96f));
            using (ui.Row().Gap(16))
            {
                for (int i = 0; i < 6; i++)
                {
                    ui.Box().Id(i + 1).Size(80, 60).Radius(10).Animate(SpringSpec.Smooth)
                        .LinearGradient(
                            raised ? Scenes.Accent : ColorF.White,
                            raised ? new ColorF(0.5f, 0.2f, 0.8f) : new ColorF(0.9f, 0.9f, 0.9f),
                            raised ? 90 : 180)
                        .Shadow(0, raised ? 12 : 2, raised ? 28 : 4, new ColorF(0, 0, 0, raised ? 0.4f : 0.2f));
                }
            }

            using (ui.Row().Gap(8))
            {
                foreach (VectorPath path in Icons.All)
                {
                    ui.Icon(path)
                        .Size(24, 24)
                        .TextColor(raised ? Scenes.Accent : Scenes.Panel)
                        .Animate(SpringSpec.Smooth)
                        .Role(Role.Decoration);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 200 });
        host.Settle();
        long worst = 0;
        int frames = 0;
        for (int round = 0; round < 6; round++)
        {
            raised = !raised;
            app.Rerender();
            int start = host.FramesRendered;
            for (int i = 0; i < 30; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                long before = GC.GetAllocatedBytesForCurrentThread();
                using (NoGc.Region())
                {
                    host.Pump(); // the change (Render, sync, commands) and every frame of the motion
                }

                if (round >= 2)
                {
                    worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
                }
            }

            frames += host.FramesRendered - start;
        }

        await Assert.That(frames).IsGreaterThan(150); // it moved on (nearly) every step
        await Allocations.AssertNone(worst);
    }

    [Test]
    [NotInParallel] // allocation counters and the no-GC region are process-wide
    public async Task ScrollingAListOfIconsAllocatesNothing()
    {
        using var host = Host(ui =>
        {
            using (var list = ui.Column().Id(1).Grow().Virtualize(500, 32))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (ui.Row().Id(row).Height(32).Gap(8).Pad(4))
                    {
                        ui.Icon(Icons.All[row % Icons.All.Length])
                            .Size(24, 24)
                            .TextColor(Scenes.Accent)
                            .Role(Role.Decoration);
                        ui.Box()
                            .Grow()
                            .Height(24)
                            .Radius(4)
                            .Fill(Scenes.Panel)
                            .Shadow(0, 2, 6, new ColorF(0, 0, 0, 0.3f));
                    }
                }
            }
        }, 300, 300);
        host.Settle();
        long worst = 0;
        for (int i = 0; i < 240; i++)
        {
            host.Wheel(100, 150, 0, i < 120 ? 40 : -40);
            host.Clock.Set(host.Now + 1.0 / 60);
            long before = GC.GetAllocatedBytesForCurrentThread();
            using (NoGc.Region())
            {
                host.Pump();
            }

            if (i >= 20)
            {
                worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
            }
        }

        await Assert.That(host.Compositor.Glyphs!.PathCount).IsEqualTo(Icons.All.Length);
        await Allocations.AssertNone(worst);
    }

    private static int MaxDiff(RgbaImage first, RgbaImage second)
    {
        int max = 0;
        for (int y = 0; y < first.Height; y++)
        {
            for (int x = 0; x < first.Width; x++)
            {
                Span<byte> firstPixel = first.Pixel(x, y), secondPixel = second.Pixel(x, y);
                for (int channel = 0; channel < 4; channel++)
                {
                    max = Math.Max(max, Math.Abs(firstPixel[channel] - secondPixel[channel]));
                }
            }
        }

        return max;
    }

    [Test]
    public async Task StripesAlternateTheirTwoColoursABandAtATime()
    {
        var red = new ColorF(1, 0, 0);
        var black = new ColorF(0, 0, 0);
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(10).Fill(ColorF.White);
            ui.Box().Size(8, 20).Stripes(red, black, 1);
            ui.Box().Size(8, 20).Stripes(red, black, 2);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 60, Height = 80 });
        host.Settle();
        RgbaImage shot = host.Capture();

        // One px bands: red, black, red... from the top; two px bands: red, red, black, black.
        string ones = Bands(shot, 14, 10, 8);
        string twos = Bands(shot, 14, 30, 8);
        await Assert.That(ones).IsEqualTo("rbrbrbrb");
        await Assert.That(twos).IsEqualTo("rrbbrrbb");
    }

    // A checker behind a transparent image: squares of a colour and of clear in turn from the top left, the clear
    // ones showing what's under them.
    [Test]
    public async Task ACheckerAlternatesSquaresAcrossAndDown()
    {
        var red = new ColorF(1, 0, 0);
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(10).Fill(ColorF.White);
            ui.Box().Width(16).Height(16).Gradient(GradientFill.Checker(red, ColorF.Transparent, 4));
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 60, Height = 60 });
        host.Settle();
        RgbaImage shot = host.Capture();

        string Squares(int y) => new([.. Enumerable.Range(0, 4).Select(square => Colour(shot, 12 + (square * 4), y))]);
        await Assert.That(Squares(12)).IsEqualTo("rwrw");
        await Assert.That(Squares(16)).IsEqualTo("wrwr");
        await Assert.That(Squares(20)).IsEqualTo("rwrw");
    }

    private static char Colour(RgbaImage shot, int x, int y)
    {
        Span<byte> pixel = shot.Pixel(x, y);
        return (pixel[0], pixel[1]) switch
        {
            ( > 200, < 60) => 'r',
            ( > 200, > 200) => 'w',
            _ => '?',
        };
    }

    private static string Bands(RgbaImage shot, int x, int top, int count)
    {
        var bands = new char[count];
        for (int i = 0; i < count; i++)
        {
            Span<byte> pixel = shot.Pixel(x, top + i);
            bands[i] = pixel[0] switch
            {
                > 200 when pixel[1] < 60 => 'r',
                < 60 when pixel[1] < 60 => 'b',
                _ => '?',
            };
        }

        return new string(bands);
    }

    [Test]
    public async Task ABorderOnOneSideDrawsOnlyThatSide()
    {
        // A 100x40 box at (20, 20), a 2 px line along its bottom and a 4 px one down its left.
        RgbaImage img = Draw(ui => ui.Box()
            .Size(100, 40)
            .Fill(ColorF.White)
            .Border(new Edges(4, 0, 0, 2), ColorF.Black));
        await Assert.That(Dark(img, 70, 59)).IsTrue();   // bottom
        await Assert.That(Dark(img, 70, 58)).IsTrue();
        await Assert.That(Dark(img, 70, 57)).IsFalse();
        await Assert.That(Dark(img, 21, 40)).IsTrue();   // left, 4 px
        await Assert.That(Dark(img, 23, 40)).IsTrue();
        await Assert.That(Dark(img, 24, 40)).IsFalse();
        await Assert.That(img.Pixel(70, 20)[0]).IsEqualTo((byte)255); // no top, not even a hairline
        await Assert.That(img.Pixel(119, 40)[0]).IsEqualTo((byte)255); // no right
    }

    [Test]
    public async Task DashedAndDottedBordersBreakAlongEachSide()
    {
        // 2 px wide: dashes 6 px with 6 px gaps; dots 2 px with 2 px gaps, fitted to the 100 px side.
        RgbaImage dashed = Draw(ui => ui.Box()
            .Size(100, 40)
            .Fill(ColorF.White)
            .Border(2, ColorF.Black)
            .BorderLine(BorderLine.Dashed));
        RgbaImage dotted = Draw(ui => ui.Box()
            .Size(100, 40)
            .Fill(ColorF.White)
            .Border(2, ColorF.Black)
            .BorderLine(BorderLine.Dotted));
        RgbaImage solid = Draw(ui => ui.Box().Size(100, 40).Fill(ColorF.White).Border(2, ColorF.Black));
        await Assert.That(Runs(solid, 20)).IsEqualTo(1);
        int dashes = Runs(dashed, 20);
        await Assert.That(dashes).IsGreaterThanOrEqualTo(7);
        await Assert.That(dashes).IsLessThanOrEqualTo(9);
        int dots = Runs(dotted, 20);
        await Assert.That(dots).IsGreaterThanOrEqualTo(20);
        await Assert.That(dots).IsLessThanOrEqualTo(30);
        await Assert.That(Dark(dashed, 20, 20)).IsTrue();  // a dash at each corner
        await Assert.That(Dark(dashed, 119, 20)).IsTrue();
        await Assert.That(Inside(dashed)).IsEqualTo((byte)255);
    }

    [Test]
    [NotInParallel("gles")]
    [Arguments(RendererBackend.D3D11)]
    [Arguments(RendererBackend.Vulkan)]
    [Arguments(RendererBackend.Metal)]
    [Arguments(RendererBackend.Gles)]
    public async Task ADashIsNotLostWhereItsCountIsOnTheHalf(RendererBackend renderer)
    {
        OwnRendererTests.SkipWithout(renderer);

        // Dashes 3 px long on 90 px come to 15.5. GPUs divide to slightly different results, and one a hair under drew
        // 15 where the others drew 16. A line a hair thicker is that hair under on every GPU.
        const float HairThicker = 1.000001f;
        foreach (float thickness in (float[])[1, HairThicker])
        {
            var app = new SceneApp(ui =>
            {
                ui.Root.Fill(ColorF.White);
                ui.Box().Absolute(20, 20).Size(90, 8).BorderTop(thickness, ColorF.Black).BorderLine(BorderLine.Dashed);
            });
            var options = new HeadlessOptions { Width = 160, Height = 40, Renderer = renderer };
            using var host = new HeadlessHost(app, options);
            host.Settle();
            await Assert.That(Runs(host.Capture(), 20)).IsEqualTo(16).Because($"{thickness} px thick");
        }
    }

    [Test]
    [Arguments(BorderLine.Dashed, 12)]
    [Arguments(BorderLine.Dotted, 40)]
    public async Task DashesAndDotsFollowARoundBorderRoundItsCorners(BorderLine line, int fewest)
    {
        // A circle 60 px across with a 2 px border: walked round the middle of its border, the dashes or dots come
        // evenly, round the curve as along a side. They were laid along the box's sides, so on a circle, all corner,
        // dots came only where the curve met the box's edges, and dashes were spaced by the box's edges, not the curve.
        RgbaImage img = Draw(ui => ui.Box()
            .Size(60)
            .Fill(ColorF.White)
            .Radius(30)
            .Border(2, ColorF.Black)
            .BorderLine(line));
        const int Samples = 720;
        var middles = new List<double>();
        int start = -1;
        bool wasDark = false;
        for (int step = 0; step < Samples * 2; step++)
        {
            // Twice round, so a dash across the start is whole; dashes are taken from the second lap.
            double angle = step * 2 * Math.PI / Samples;
            int x = (int)Math.Floor(50 + 29 * Math.Cos(angle));
            int y = (int)Math.Floor(50 + 29 * Math.Sin(angle));
            bool dark = img.Pixel(x, y)[0] < 128;
            if (dark && !wasDark)
            {
                start = step;
            }
            else if (!dark && wasDark && start >= Samples)
            {
                middles.Add((start + step - 1) * 0.5 * 360 / Samples);
            }

            wasDark = dark;
        }

        await Assert.That(middles.Count).IsGreaterThanOrEqualTo(fewest);
        double even = 360.0 / middles.Count;
        for (int i = 1; i < middles.Count; i++)
        {
            // Each the same way on from the last, give or take how the ring lands on the pixels.
            await Assert.That(middles[i] - middles[i - 1]).IsEqualTo(even).Within(even * 0.25)
                .Because($"between dashes {i - 1} and {i} at {middles[i]:0}°");
        }
    }

    private static byte Inside(RgbaImage img) => img.Pixel(70, 40)[0];

    // How many dark runs along row y of the box's top edge.
    private static int Runs(RgbaImage img, int y)
    {
        int runs = 0;
        bool inRun = false;
        for (int x = 20; x < 120; x++)
        {
            bool dark = img.Pixel(x, y)[0] < 128;
            if (dark && !inRun)
            {
                runs++;
            }

            inRun = dark;
        }

        return runs;
    }

    // ---- Rounded clipping ------------------------------------------------------------------------------------------

    [Test]
    public async Task AClipFollowsItsRoundedCorners()
    {
        // A black child fills a 100x60 box at (20, 20) that clips with a 20 px radius.
        RgbaImage img = Draw(ui =>
        {
            using (ui.Column().Size(100, 60).Radius(20).Clip())
            {
                ui.Box().Size(100, 60).Fill(ColorF.Black);
            }
        });
        await Assert.That(img.Pixel(20, 20)[0]).IsEqualTo((byte)255); // the corner is cut away
        await Assert.That(img.Pixel(22, 22)[0]).IsGreaterThan((byte)200);
        await Assert.That(img.Pixel(119, 79)[0]).IsEqualTo((byte)255);
        await Assert.That(Dark(img, 70, 21)).IsTrue();  // the straight edges are not
        await Assert.That(Dark(img, 21, 50)).IsTrue();
        await Assert.That(Dark(img, 70, 50)).IsTrue();
        // The arc is antialiased: pixels along it are part-covered.
        int partial = 0;
        for (int y = 20; y < 40; y++)
        {
            for (int x = 20; x < 40; x++)
            {
                if (img.Pixel(x, y)[0] is > 30 and < 225)
                {
                    partial++;
                }
            }
        }

        await Assert.That(partial).IsGreaterThanOrEqualTo(10);
    }

    // ---- Borders: per side, dashed, dotted ------------------------------------------------------------------------

    internal static RgbaImage Draw(Action<Ui<Msg>> box)
    {
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(20).Fill(ColorF.White);
            box(ui);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 160, Height = 100 });
        host.Settle();
        return host.Capture();
    }

    internal static bool Dark(RgbaImage img, int x, int y) => img.Pixel(x, y)[0] < 64;
}
