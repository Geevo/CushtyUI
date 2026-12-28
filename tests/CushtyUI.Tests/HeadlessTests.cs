using System.Numerics;
using System.Text;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class HeadlessTests
{
    private static HeadlessHost Host(Action<Ui<Msg>> render, FontLibrary? fonts, int width = 400, int height = 300,
        float scale = 1, bool gpu = true) =>
        new(new SceneApp(render),
            new HeadlessOptions { Width = width, Height = height, Scale = scale, Fonts = fonts, Render = gpu });

    // The rounding known of Intel's and AMD's GPUs and of Windows' software driver passes; one pixel or one level past
    // it doesn't, nor any of it on another.
    [Test]
    [Arguments("Intel(R) UHD Graphics 620 (KBL GT2) via CushtyUI/vulkan", 21, 4, true)]
    [Arguments("Intel(R) UHD Graphics 620 (KBL GT2) via CushtyUI/vulkan", 33, 4, false)]
    [Arguments("Intel(R) UHD Graphics 620 (KBL GT2) via CushtyUI/vulkan", 1, 5, false)]
    [Arguments("AMD Radeon RX 9070 XT (RADV NAVI48) via CushtyUI/vulkan", 22, 3, true)]
    [Arguments("AMD Radeon RX 9070 XT (RADV NAVI48) via CushtyUI/vulkan", 341, 135, false)]
    [Arguments("Microsoft Basic Render Driver via CushtyUI/direct3d11", 4, 4, true)]
    [Arguments("Microsoft Basic Render Driver via CushtyUI/direct3d11", 39, 110, false)]
    [Arguments("NVIDIA GeForce RTX 5080 via CushtyUI/d3d11", 1, 3, false)]
    [Arguments("llvmpipe (LLVM 22.1.8, 256 bits) via CushtyUI/vulkan", 1, 3, false)]
    public async Task OnlyKnownRoundingIsLetThroughAGolden(string renderer, int pixels, int levels, bool within)
    {
        var diff = new ImageDiff(SameSize: true, levels, pixels, FirstX: 0, FirstY: 0);
        await Assert.That(Headless.LessRounding(diff, renderer).Within).IsEqualTo(within);
    }

    // The variable is the whole process's, so this runs where the suite is run with it.
    [Test]
    public async Task WithTheGpuTurnedOffAHostLaysOutAndSaysItCannotCapture()
    {
        if (!SkipUndrawn.NothingIsDrawn)
        {
            Skip.Test("for a run with CUSHTY_HEADLESS_GPU=0");
        }

        using HeadlessHost host = Host(Scenes.Shapes, null);
        host.Settle();
        await Assert.That(host.RendererDescription).IsEqualTo("none");
        await Assert.That(() => host.Capture()).ThrowsExactly<InvalidOperationException>()
            .WithMessageContaining("CUSHTY_HEADLESS_GPU=0");
    }

    [Test]
    public async Task ShapesMatchTheirGolden()
    {
        using var host = Host(Scenes.Shapes, null);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "shapes");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ShadowsAndGradientsMatchTheirGolden()
    {
        using var host = Host(Scenes.Effects, null, 420, 220);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "effects");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task TextMatchesItsGolden(float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scenes.Text, fonts, scale: scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, Headless.GoldenAt("text", scale));
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [Arguments(1f)]
    [Arguments(2f)]
    public async Task RichTextMatchesItsGolden(float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Scenes.RichText);
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 400, Height = 300, Scale = scale, Fonts = fonts });
        Scenes.SelectAcrossRichText(host, app);
        ImageDiff diff = Headless.CheckGolden(host, Headless.GoldenAt("rich-text", scale));
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ControlsMatchTheirGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scenes.Controls, fonts);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "controls");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    // Metamorphic checks: properties that hold without any golden.

    [Test]
    [Arguments(7, 5)]
    [Arguments(-3, 11)]
    public async Task AnIntegerTranslationMovesTheImageUnchanged(int dx, int dy)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        static void Both(Ui<Msg> ui, float ox, float oy)
        {
            Scenes.Shapes(ui, ox, oy);
            using (ui.Column().Absolute(220, 120)) // text drawn over the shapes' empty corner
            {
                ui.Text("Translated text 0123 Ωμέγα").FontSize(13);
            }
        }

        using var unshifted = Host(ui => Both(ui, 0, 0), fonts);
        using var shifted = Host(ui => Both(ui, dx, dy), fonts);
        unshifted.Settle();
        shifted.Settle();
        RgbaImage ia = unshifted.Capture(), ib = shifted.Capture();
        int compared = 0, differing = 0;
        // Compare the region that is inside both images after the shift.
        for (int y = Math.Max(0, -dy); y < ia.Height - Math.Max(0, dy); y++)
        {
            for (int x = Math.Max(0, -dx); x < ia.Width - Math.Max(0, dx); x++)
            {
                compared++;
                // One level of slack: lavapipe's fills vary by 1 with position; a geometry change is far larger.
                Span<byte> pixel = ia.Pixel(x, y), shiftedPixel = ib.Pixel(x + dx, y + dy);
                for (int channel = 0; channel < 4; channel++)
                {
                    if (Math.Abs(pixel[channel] - shiftedPixel[channel]) > 1)
                    {
                        differing++;
                        break;
                    }
                }
            }
        }

        if (differing > 0)
        {
            Headless.SaveFailure($"translate{dx}_{dy}", ia, ib);
        }

        await Assert.That(compared).IsGreaterThan(90_000);
        await Assert.That(differing).IsEqualTo(0);
    }

    [Test]
    public async Task ZeroOpacityDrawsChangeNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var plain = Host(Scenes.Controls, fonts);
        using var covered = Host(ui =>
        {
            Scenes.Controls(ui);
            using (ui.Column().Absolute(0, 0).Size(400, 300).Fill(new ColorF(1, 0, 0)).Opacity(0))
            {
                ui.Text("invisible").FontSize(40);
            }

            ui.Box().Absolute(10, 10).Size(200, 100).Fill(new ColorF(0, 1, 0)).Opacity(0);
        }, fonts);
        plain.Settle();
        covered.Settle();
        RgbaImage ip = plain.Capture(), ic = covered.Capture();
        ImageDiff diff = ImageDiff.Compare(ip, ic, tolerance: 0);
        if (diff.MaxDelta > 0)
        {
            Headless.SaveFailure("zero-opacity", ip, ic);
        }

        await Assert.That(diff.MaxDelta).IsEqualTo(0);
    }

    [Test]
    public async Task AOnePixelMoveFailsTheGolden()
    {
        // The comparison must be sensitive enough to catch a geometry bug, not only a broken renderer.
        using var host = Host(ui => Scenes.Shapes(ui, 1, 0), null);
        host.Settle();
        RgbaImage golden = Png.Load(Path.Combine(GoldenPath, "shapes.png"));
        ImageDiff diff = ImageDiff.Compare(golden, host.Capture(), tolerance: 2);
        await Assert.That(diff.Within).IsFalse();
        await Assert.That(diff.PixelsOverTolerance).IsGreaterThan(100);
    }

    [Test]
    public async Task ControlsUnderAnInvisibleGroupTakeNoClicks()
    {
        bool hidden = true;
        int toggles = 0;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16);
            using (ui.Column().Opacity(hidden ? 0 : 1).Animate(CushtyUI.Motion.SpringSpec.Snappy))
            {
                ui.Checkbox("Hidden box", false, Msg.Toggle).Id(1);
            }
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                toggles++;
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Render = false });
        host.Settle();
        host.Click(26, 26);
        await Assert.That(toggles).IsEqualTo(0);
        hidden = false;
        app.Rerender();
        host.PointerMove(200, 80); // invalidation takes effect after the next event
        host.Settle();
        host.Click(26, 26);
        await Assert.That(toggles).IsEqualTo(1);
    }

    private static string GoldenPath => Headless.GoldenDir();

    [Test]
    [NotInParallel] // allocation counters
    public async Task HeadlessFramesAllocateNothingOnceWarm()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool on = false;
        int toggles = 0;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(16).Gap(10);
            ui.Checkbox("Grow", on, Msg.Toggle).Id(1);
            ui.Box().Id(2)
                .Size(on ? 300 : 40, 40)
                .Fill(Scenes.Accent).Radius(8).Animate(CushtyUI.Motion.SpringSpec.Snappy);
            ui.Text(on ? "Wide" : "Narrow").Id(3);
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                on = !on;
                toggles++;
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        long worst = 0;
        int frames = 0;
        for (int round = 0; round < 6; round++)
        {
            host.Click(26, 26);
            int start = host.FramesRendered;
            for (int i = 0; i < 60; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Pump();
                if (round >= 2 && host.FramesRendered > start + i)
                {
                    worst = Math.Max(worst, host.LastFrameAllocatedBytes);
                }
            }

            frames += host.FramesRendered - start;
        }

        await Assert.That(toggles).IsEqualTo(6);
        await Assert.That(frames).IsGreaterThan(60);
        await Allocations.AssertNone(worst);
    }

    // Headless frames have no swapchain to hold the app back. On lavapipe this test's edits queued frames far ahead of
    // the GPU, each holding its uploads until it ran, and the process reached 7 GB.
    [Test]
    public async Task HeadlessFramesNeverRunMoreThanTwoAheadOfTheGpu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var text = new StringBuilder();
        while (text.Length < 10000)
        {
            text.Append("some words with a typo in teh middle and mroe here\n");
        }

        var app = new SpellApp(SpellingTests.Prose());
        app.Editor.Multiline = true;
        app.Editor.SetText(text.ToString());
        using HeadlessHost host = SpellingTests.Open(app, fonts);
        host.Settle(3);
        host.Focus("Subject", Role.TextField);
        int most = 0;
        for (int i = 0; i < 40; i++)
        {
            host.Key(Keys.End);
            host.Type(" helo");
            host.Settle();
            most = Math.Max(most, host.FramesUnfinishedOnGpu);
            for (int press = 0; press < 5; press++)
            {
                host.Key(Keys.Backspace);
            }

            host.Settle();
            most = Math.Max(most, host.FramesUnfinishedOnGpu);
        }

        await Assert.That(most).IsLessThanOrEqualTo(2);
    }
}
