using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

internal sealed class LiquidState
{
    /// <summary>Space between the two shapes of each group (logical px).</summary>
    public float Gap { get; set; } = 80;
    // The smooth minimum joins shapes up to half the blend apart (here 14 px) and grows a neck from there in.
    public bool WithLiquid { get; set; } = true;
}

/// <summary>Two liquid groups over a picture: a filled one (a dot and a pill) and a glass one (the same).</summary>
internal static class LiquidScene
{
    public const int Width = 480, Height = 360;
    public const float Blend = 28;
    // Each group: a 90 px dot at (40, y) and a 140 × 70 pill whose left edge is Gap px past the dot.
    public const float FilledY = 30, GlassY = 200;

    public static void Render(Ui<Msg> ui, LiquidState state)
    {
        Theme theme = ui.Theme;
        ui.Root.LinearGradient(theme.IsDark ? new ColorF(0.10f, 0.12f, 0.30f) : new ColorF(0.55f, 0.75f, 1f),
            theme.IsDark ? new ColorF(0.35f, 0.08f, 0.30f) : new ColorF(1f, 0.80f, 0.70f), 135);
        ui.Box().Id(1).Absolute(0, 180).Size(480, 16).Fill(new ColorF(1f, 1f, 1f, 0.85f));
        ui.Box().Id(2).Absolute(150, 150).Size(120, 120).Radius(60).Fill(new ColorF(1f, 0.55f, 0.10f));
        ui.Box().Id(3).Absolute(0, 300).Size(480, 8).Fill(new ColorF(0.05f, 0.05f, 0.05f));
        if (!state.WithLiquid)
        {
            return;
        }

        Group(ui, 10, FilledY, state, glass: false);
        Group(ui, 20, GlassY, state, glass: true);
    }

    private static void Group(Ui<Msg> ui, int key, float y, LiquidState state, bool glass)
    {
        Theme theme = ui.Theme;
        Element<Msg> group = ui.Box().Id(key).Absolute(0, 0).Size(Width, Height).Liquid(Blend);
        if (glass)
        {
            group = group.Glass();
        }

        using (ui.Open(group))
        {
            ui.Box().Id(1)
                .Absolute(40, y + 10).Size(90, 90)
                .Radius(45).Fill(glass ? theme.Glass.Tint : theme.Accent).Animate(theme.Spring);
            using (ui.Row().Id(2)
                .Absolute(130 + state.Gap, y + 20).Size(140, 70)
                .Radius(35).Fill(glass ? theme.Glass.Tint : new ColorF(0.95f, 0.30f, 0.45f)).Animate(theme.Spring)
                .Center())
            {
                ui.Text("Liquid").Id(1).FontSize(18).TextColor(glass ? theme.Text : new ColorF(1, 1, 1));
            }
        }
    }

    /// <summary>The point midway across the gap, on the line through both shapes' centres.</summary>
    public static (int X, int Y) GapMiddle(LiquidState state, float y) =>
        ((int)(130 + state.Gap * 0.5f), (int)(y + 55));
}

public class LiquidTests
{
    private static HeadlessHost Open(Theme theme, float scale, FontLibrary fonts, LiquidState state, out SceneApp app)
    {
        app = new SceneApp(ui => LiquidScene.Render(ui, state)) { Theme = theme };
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = LiquidScene.Width,
            Height = LiquidScene.Height,
            Scale = scale,
            Fonts = fonts,
        });
        host.Settle();
        return host;
    }

    private static int Distance(RgbaImage first, RgbaImage second, int x, int y)
    {
        Span<byte> firstPixel = first.Pixel(x, y), secondPixel = second.Pixel(x, y);
        return Math.Abs(firstPixel[0] - secondPixel[0])
            + Math.Abs(firstPixel[1] - secondPixel[1])
            + Math.Abs(firstPixel[2] - secondPixel[2]);
    }

    [Test]
    [Arguments(4f, true)]
    [Arguments(10f, true)]
    [Arguments(60f, false)]
    public async Task ShapesCloserThanTheBlendRunTogether(float gap, bool joined)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost bare = Open(Theme.Dark, 1, fonts, new LiquidState { WithLiquid = false }, out _);
        var state = new LiquidState { Gap = gap };
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out _);
        RgbaImage background = bare.Capture(), image = host.Capture();
        // The filled group; glass over this dark picture differs from it by only a few levels (see the golden).
        (int x, int py) = LiquidScene.GapMiddle(state, LiquidScene.FilledY);
        int distance = Distance(image, background, x, py);
        if (joined)
        {
            await Assert.That(distance).IsGreaterThan(30);
        }
        else
        {
            await Assert.That(distance).IsLessThanOrEqualTo(3);
        }
    }

    [Test]
    public async Task EachGroupIsOneDrawAndTheGlassOneShares()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, new LiquidState { Gap = 10 }, out _);
        host.Capture();
        await Assert.That(host.Compositor.LastLiquidGroups).IsEqualTo(2);
        await Assert.That(host.LastBackdropSegments).IsEqualTo(1);
    }

    private static float PillX(HeadlessHost host, SceneApp app)
    {
        int group = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 10);
        host.Compositor.TryGetBounds(app.Tree.FindChild(group, 2), host.Now, out RectF bounds);
        return bounds.X;
    }

    [Test]
    public async Task MovingApartStretchesTheNeckThenSplits()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost bare = Open(Theme.Dark, 1, fonts, new LiquidState { WithLiquid = false }, out _);
        RgbaImage background = bare.Capture();
        var state = new LiquidState { Gap = 4 };
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app);
        state.Gap = 60;
        app.Rerender();
        host.Pump();
        // Part way, 10 px apart: still joined across the middle of the gap.
        float start = PillX(host, app);
        while (PillX(host, app) < start + 6)
        {
            host.Advance(1.0 / 240);
        }

        var now = new LiquidState { Gap = PillX(host, app) - 130 };
        (int x, int y) = LiquidScene.GapMiddle(now, LiquidScene.FilledY);
        await Assert.That(now.Gap).IsLessThan(14);
        await Assert.That(Distance(host.Capture(), background, x, y)).IsGreaterThan(30);
        host.Settle();
        (x, y) = LiquidScene.GapMiddle(state, LiquidScene.FilledY);
        await Assert.That(Distance(host.Capture(), background, x, y)).IsLessThanOrEqualTo(3);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task LiquidMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(dark ? Theme.Dark : Theme.Light, scale, fonts, new LiquidState { Gap = 8 },
            out _);
        ImageDiff diff = Headless.CheckGolden(host, $"liquid-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task MergingAndSplittingAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new LiquidState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, out SceneApp app);
        void Round()
        {
            state.Gap = 6;
            app.Rerender();
            host.Settle();
            state.Gap = 80;
            app.Rerender();
            host.Settle();
        }

        for (int i = 0; i < 5; i++)
        {
            Round();
        }

        int frames = host.FramesRendered;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(host.FramesRendered - frames).IsGreaterThanOrEqualTo(400);
        await Allocations.AssertNone(bytes);
    }
}
