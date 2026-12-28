using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Rendering;
using CushtyUI.Scene;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>Glass over a busy picture: a card with text, a row of pills and a round button.</summary>
internal static class GlassScene
{
    public const int Width = 480, Height = 360;

    public static void Render(Ui<Msg> ui, GlassSceneState state)
    {
        Theme theme = ui.Theme;
        ui.Root.LinearGradient(theme.IsDark ? new ColorF(0.10f, 0.12f, 0.30f) : new ColorF(0.55f, 0.75f, 1f),
            theme.IsDark ? new ColorF(0.35f, 0.08f, 0.30f) : new ColorF(1f, 0.80f, 0.70f), 135);
        // The picture behind: bright discs and stripes of text.
        ui.Box().Id(1).Absolute(30 + state.Shift, 40).Size(150, 150).Radius(75).Fill(new ColorF(1f, 0.55f, 0.10f));
        ui.Box().Id(2).Absolute(250, 20).Size(120, 120).Radius(60).Fill(new ColorF(0.10f, 0.80f, 0.90f));
        ui.Box().Id(3).Absolute(330, 180).Size(140, 140).Radius(70).Fill(new ColorF(0.35f, 0.90f, 0.35f));
        ui.Box().Id(4).Absolute(0, 230).Size(480, 18).Fill(new ColorF(1f, 1f, 1f, 0.85f));
        ui.Box().Id(5).Absolute(0, 262).Size(480, 6).Fill(new ColorF(0.05f, 0.05f, 0.05f));
        ui.Text("Glass shows what is behind it").Id(6)
            .Absolute(12, 300)
            .FontSize(22).TextColor(new ColorF(1f, 0.95f, 0.30f));

        if (!state.WithGlass)
        {
            ui.Box().Id(10).Absolute(60, 70).Size(260, 130).Radius(22).Fill(new ColorF(0.95f, 0.95f, 0.95f));
            return;
        }

        Element<Msg> card = ui.Column().Id(10)
            .Absolute(60, 70).Size(260, 130).Pad(16).Gap(6)
            .Radius(22);
        using (ui.Open(Glass(ui, card, state)))
        {
            if (state.CardText)
            {
                ui.Text("Now playing").Id(1).FontSize(18);
                ui.Text("A card made of glass, its text kept readable").Id(2).FontSize(13).Wrap();
            }
        }

        using (ui.Row().Id(20).Absolute(40, 220).Gap(10))
        {
            Pill(ui, 1, "Home", state);
            Pill(ui, 2, "Library", state);
            Pill(ui, 3, "Search", state);
        }

        Glass(ui, ui.Box().Id(30).Absolute(380, 60).Size(64, 64).Radius(32), state);
    }

    private static void Pill(Ui<Msg> ui, int key, string label, GlassSceneState state)
    {
        using (ui.Open(Glass(ui, ui.Row().Id(key).Size(90, 40).Radius(20), state).Center()))
        {
            ui.Text(label).Id(1);
        }
    }

    // Glass, or (Solid) what reduced transparency should draw: the theme's surface with the glass shadow.
    private static Element<Msg> Glass(Ui<Msg> ui, Element<Msg> element, GlassSceneState state) =>
        state.Solid ? element.Fill(ui.Theme.Surface).Shadow(ui.Theme.Glass.Shadow)
        : state.Look == 0 ? element.Glass() : element.Glass(Look(ui.Theme.Glass, state.Look));

    public static GlassStyle Look(in GlassStyle theme, int look) => look switch
    {
        1 => theme.Frosted(),
        2 => theme.Clear(),
        _ => theme,
    };
}

internal sealed class GlassSceneState
{
    public float Shift { get; set; }
    public bool WithGlass { get; set; } = true;
    public bool CardText { get; set; } = true;
    public bool Solid { get; set; }
    /// <summary>0: the theme's glass (liquid), 1: Frosted(), 2: Clear().</summary>
    public int Look { get; set; }
}

public class GlassTests
{
    private static HeadlessHost Open(Theme theme, float scale, FontLibrary fonts, GlassSceneState? state = null,
        bool reducedTransparency = false) =>
        Open(theme, scale, fonts, state ?? new GlassSceneState(), reducedTransparency, out _);

    private static HeadlessHost Open(Theme theme, float scale, FontLibrary fonts, GlassSceneState state,
        bool reducedTransparency, out SceneApp app)
    {
        app = new SceneApp(ui => GlassScene.Render(ui, state)) { Theme = theme };
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = GlassScene.Width,
            Height = GlassScene.Height,
            Scale = scale,
            Fonts = fonts,
        });
        host.Ui.ReducedTransparency = reducedTransparency;
        app.Rerender();
        host.Settle();
        return host;
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task GlassMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        Theme theme = dark ? Theme.Dark : Theme.Light;
        using HeadlessHost host = Open(theme, scale, fonts);
        ImageDiff diff = Headless.CheckGolden(host, $"glass-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task AllGlassInTheSceneSharesOneBackdrop()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts);
        await Assert.That(host.LastBackdropSegments).IsEqualTo(1);
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(1);
    }

    [Test]
    public async Task AStillFrameReusesTheBlurAndAMoveBehindRedoesIt()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new GlassSceneState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, false, out SceneApp app);
        RgbaImage first = host.Capture();
        RgbaImage again = host.Capture();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(1);
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(0);
        var same = ImageDiff.Compare(first, again, tolerance: 0);
        await Assert.That(same.ToString()).IsEqualTo(same.Within ? same.ToString() : "match");

        state.Shift = 12;
        app.Rerender();
        host.Settle();
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(1);

        // And a fresh window showing that state draws the same pixels as the one that redid its blur.
        using HeadlessHost fresh = Open(Theme.Dark, 1, fonts, new GlassSceneState { Shift = 12 });
        var diff = ImageDiff.Compare(fresh.Capture(), host.Capture(), tolerance: 0);
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task LargeGlassGrowingOverAStillPageIsBlurredForOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new GrowingGlassState { Inset = 60 };
        using HeadlessHost host = OpenGrowing(fonts, state, out SceneApp app);
        host.Capture();
        var blurs = new List<int>();
        foreach (float inset in new[] { 50f, 40, 30, 10, 0, -30, -30 })
        {
            state.Inset = inset;
            app.Rerender();
            host.Settle();
            blurs.Add(host.LastBackdropBlurs);
            RgbaImage grown = host.Capture();

            // The same pixels as a window that starts there, so drew all of it.
            using HeadlessHost fresh = OpenGrowing(fonts, new GrowingGlassState { Inset = inset }, out _);
            var diff = ImageDiff.Compare(fresh.Capture(), grown, tolerance: 1);
            await Assert.That($"{inset}: {diff}").IsEqualTo(diff.Within ? $"{inset}: {diff}" : "match");
        }

        await Assert.That(string.Join(' ', blurs)).IsEqualTo("1 0 0 0 0 0 0");

        state.Shift = 20;
        app.Rerender();
        host.Settle();
        RgbaImage moved = host.Capture();
        using HeadlessHost there = OpenGrowing(fonts, new GrowingGlassState { Inset = -30, Shift = 20 }, out _);
        var after = ImageDiff.Compare(there.Capture(), moved, tolerance: 1);
        await Assert.That(after.ToString()).IsEqualTo(after.Within ? after.ToString() : "match");
    }

    [Test]
    [Arguments(0f, 1f, 1)] // covers the window: what's before it isn't drawn again
    [Arguments(1f, 1f, 0)] // stops short of its edges
    [Arguments(0f, 0.9f, 0)] // see-through
    public async Task WhatStillGlassCoversIsNotDrawnAgain(float inset, float opacity, int expected)
    {
        const int Side = 100;
        var scene = new Scene.Scene();
        scene.AddQuad() = Rect(0, Side, QuadPrimitive.KindRect, 1);
        int glass = scene.AddGlass(new GlassPrimitive { Lens = new Vector4(8, 0, 0, 0) });
        QuadPrimitive pane = Rect(inset, Side - inset, QuadPrimitive.KindGlass, opacity);
        pane.Glass = glass;
        scene.AddQuad() = pane;

        var plan = new FramePlan();
        plan.Make(scene, new ColorF(0, 0, 0), 1, 0, Side, Side, 0);
        await Assert.That(plan.FirstDrawn).IsEqualTo(0); // blurred for the first time, so all of it is needed
        plan.Make(scene, new ColorF(0, 0, 0), 1, 0, Side, Side, 0);
        await Assert.That(plan.Blurs).IsEqualTo(0);
        await Assert.That(plan.FirstDrawn).IsEqualTo(expected);
        await Assert.That(plan.PassAt(0).Start).IsEqualTo(expected);
        await Assert.That(plan.PassAt(plan.PassCount - 1).End).IsEqualTo(2);
    }

    private static QuadPrimitive Rect(float from, float to, float kind, float opacity) => new()
    {
        Bounds = new Vector4(from, from, to - from, to - from),
        Clip = new Vector4(0, 0, 1000, 1000),
        Background = new Vector4(1, 1, 1, 1),
        Kind = kind,
        Opacity = opacity,
    };

    private static HeadlessHost OpenGrowing(FontLibrary fonts, GrowingGlassState state, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            GlassScene.Render(ui, new GlassSceneState { WithGlass = false, Shift = state.Shift });
            ui.Box().Id(40)
                .Absolute(state.Inset, state.Inset)
                .Size(GlassScene.Width - (2 * state.Inset), GlassScene.Height - (2 * state.Inset)).Radius(20)
                .Glass(ui.Theme.Glass.Frosted() with { Shadow = default }).Snap();
        })
        {
            Theme = Theme.Dark,
        };
        var options = new HeadlessOptions
        {
            Width = GlassScene.Width,
            Height = GlassScene.Height,
            Scale = 1,
            Fonts = fonts,
        };
        var host = new HeadlessHost(app, options);
        host.Settle();
        return host;
    }

    private sealed class GrowingGlassState
    {
        public float Inset { get; set; }
        public float Shift { get; set; }
    }

    [Test]
    public async Task AWindowWithoutGlassMakesNoBackdrop()
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, new GlassSceneState { WithGlass = false });
        host.Capture();
        await Assert.That(host.LastBackdropSegments).IsEqualTo(0);
        await Assert.That(host.LastBackdropBlurs).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task ReducedTransparencyDrawsTheSolidSurface(bool dark, float scale)
    {
        SkipUndrawn.RequireDrawing();
        using FontLibrary fonts = Headless.BundledFonts();
        Theme theme = dark ? Theme.Dark : Theme.Light;
        using HeadlessHost reduced = Open(theme, scale, fonts, reducedTransparency: true);
        using HeadlessHost solid = Open(theme, scale, fonts, new GlassSceneState { Solid = true });
        RgbaImage reducedImage = reduced.Capture(), solidImage = solid.Capture();
        await Assert.That(reduced.LastBackdropSegments).IsEqualTo(0);
        var diff = ImageDiff.Compare(reducedImage, solidImage, tolerance: 0);
        if (!diff.Within)
        {
            Headless.SaveFailure("glass-reduced", reducedImage, solidImage);
        }

        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task TextOnGlassKeepsItsContrast(bool dark, float scale) => await CheckContrast(dark, scale, 0);

    [Test]
    [Arguments(false, 1)]
    [Arguments(true, 1)]
    [Arguments(false, 2)]
    [Arguments(true, 2)]
    public async Task FrostedAndClearKeepTheContrastToo(bool dark, int look) => await CheckContrast(dark, 1, look);

    // Lit from the upper left, only the rim of two corners is brighter than the other two's. A highlight on the bevel
    // inside it fell on the corner's diagonal alone, and showed as a line or a spot on the glass.
    [Test]
    [Arguments(0f)]
    [Arguments(14f)]
    [Arguments(40f)]
    public async Task InsideItsRimGlassIsAsBrightInEachCorner(float radius)
    {
        const int Size = 160;
        const int Rim = 4;
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(new ColorF(0.08f, 0.08f, 0.1f, 1));
            ui.Box().Absolute(20, 20).Size(Size, Size).Glass().Radius(radius);
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 200, Fonts = fonts });
        host.Settle();
        RgbaImage image = host.Capture();
        // On the diagonal, from where the rim ends to the middle.
        int start = Rim + (int)MathF.Ceiling(radius * (1 - MathF.Sqrt(0.5f)));
        int widest = 0;
        for (int along = start; along < Size / 2; along++)
        {
            int lit = image.Pixel(20 + along, 20 + along)[0];
            int unlit = image.Pixel(20 + Size - 1 - along, 20 + along)[0];
            widest = Math.Max(widest, Math.Abs(lit - unlit));
        }

        await Assert.That(widest).IsLessThanOrEqualTo(3);
    }

    [Test]
    public async Task EachLookChangesWhatTheGlassShows()
    {
        // Frosted and Clear keep the theme's colours, rim and minimum contrast.
        GlassStyle liquid = Theme.Dark.Glass;
        await Assert.That(liquid.Frosted().MinContrast).IsEqualTo(liquid.MinContrast);
        await Assert.That(liquid.Clear().Rim).IsEqualTo(liquid.Rim);
        // Clear is a flat pane, with nothing of the liquid look's lens but a narrow bevel; Frosted keeps colour vivid.
        await Assert.That(liquid.Clear().Chroma).IsEqualTo(0f);
        await Assert.That(liquid.Clear().Magnify).IsEqualTo(0f);
        await Assert.That(liquid.Clear().Depth).IsLessThan(liquid.Depth / 4);
        await Assert.That(liquid.Frosted().Saturation).IsGreaterThan(1.25f);

        // What each draws, read across the orange disc's right edge behind the card (x 180 at y 115): Clear shows it
        // sharp, the theme's glass blurs it, Frosted blurs it most. Measured: 5, 16 and 30 px wide.
        using FontLibrary fonts = Headless.BundledFonts();
        var edges = new int[3];
        for (int look = 0; look < 3; look++)
        {
            using HeadlessHost host = Open(Theme.Dark, 1, fonts, new GlassSceneState { Look = look, CardText = false });
            edges[look] = Edge(host.Capture(), y: 115, from: 140, to: 220);
        }

        string seen = $"liquid {edges[0]}, frosted {edges[1]}, clear {edges[2]}";
        await Assert.That(edges[2]).IsLessThan(edges[0]).Because(seen);
        await Assert.That(edges[1]).IsGreaterThan(edges[0]).Because(seen);
    }

    // Across a row's span of an edge between two colours, how many pixels lie in the middle 80% of the change in red.
    private static int Edge(RgbaImage image, int y, int from, int to)
    {
        int low = 255;
        int high = 0;
        for (int x = from; x < to; x++)
        {
            int red = image.Pixel(x, y)[0];
            low = Math.Min(low, red);
            high = Math.Max(high, red);
        }

        int step = high - low;
        int width = 0;
        for (int x = from; x < to; x++)
        {
            int red = image.Pixel(x, y)[0];
            if (red > low + step / 10 && red < high - step / 10)
            {
                width++;
            }
        }

        return width;
    }

    private static async Task CheckContrast(bool dark, float scale, int look)
    {
        // The card without its text: every pixel where text could sit (inside the padding) must give the
        // theme's text colour at least the glass's minimum contrast, whatever lies behind.
        using FontLibrary fonts = Headless.BundledFonts();
        Theme theme = dark ? Theme.Dark : Theme.Light;
        double worst = double.MaxValue;
        foreach (float shift in (ReadOnlySpan<float>)[0f, 60f, 140f])
        {
            var scene = new GlassSceneState { CardText = false, Shift = shift, Look = look };
            using HeadlessHost host = Open(theme, scale, fonts, scene);
            RgbaImage image = host.Capture();
            double text = Luminance(theme.Text.R, theme.Text.G, theme.Text.B);
            for (int y = (int)(86 * scale); y < (int)(184 * scale); y++)
            {
                for (int x = (int)(76 * scale); x < (int)(304 * scale); x++)
                {
                    Span<byte> pixel = image.Pixel(x, y);
                    double bg = Luminance(pixel[0] / 255f, pixel[1] / 255f, pixel[2] / 255f);
                    double ratio = (Math.Max(bg, text) + 0.05) / (Math.Min(bg, text) + 0.05);
                    worst = Math.Min(worst, ratio);
                }
            }
        }

        await Assert.That(worst).IsGreaterThanOrEqualTo(theme.Glass.MinContrast);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task GlassOverAMovingPictureAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var state = new GlassSceneState();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, state, false, out SceneApp app);
        void Round()
        {
            for (int i = 1; i <= 8; i++)
            {
                state.Shift = i * 10;
                app.Rerender();
                host.Settle();
            }

            state.Shift = 0;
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
        await Assert.That(host.FramesRendered - frames).IsGreaterThanOrEqualTo(180);
        await Allocations.AssertNone(bytes);
    }

    private static double Luminance(float red, float green, float blue) =>
        0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);

    private static double Linear(float channel) =>
        channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    // A window resized while a frame is in flight (the render loop drains late commands after acquiring) drew that
    // frame's backdrop copies at the new size from a surface still the old size: a validation error, and the render
    // thread died. The frame keeps the size it was acquired at; the next one is the new size.
    [Test]
    public async Task AResizeBetweenAcquiringAndDrawingAFrameDoesNotCrash()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Light, 1, fonts);
        host.ResizeAfterAcquire = (GlassScene.Width + 37, GlassScene.Height + 1);
        RgbaImage frame = host.Capture();
        await Assert.That(frame.Width).IsEqualTo(GlassScene.Width);
        await Assert.That(host.ResizeAfterAcquire is null).IsTrue();
        RgbaImage next = host.Capture();
        await Assert.That(next.Width).IsEqualTo(GlassScene.Width + 37);
        await Assert.That(next.Height).IsEqualTo(GlassScene.Height + 1);
    }

    // On a CPU adapter (lavapipe, WARP) blurring what is behind glass costs a core each frame: the page's glass is
    // the theme's solid surface there, as with reduced transparency.
    [Test]
    public async Task AWindowDrawnOnTheCpuHasSolidGlass()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Dark, 1, fonts, new GlassSceneState(), false, out SceneApp app);
        await Assert.That(GlassDrawn(host)).IsGreaterThan(0);
        host.Ui.SoftwareRendering = true;
        app.Rerender();
        host.Settle();
        await Assert.That(host.Ui.ReducedTransparency).IsTrue();
        await Assert.That(GlassDrawn(host)).IsEqualTo(0);
    }

    // Glass the page still describes, its own or a liquid group's, is drawn as its tint with no backdrop on a CPU
    // adapter, by every renderer: the compositor gives them none.
    [Test]
    public async Task GlassOnACpuAdapterIsItsTintAlone()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(Theme.Light, 1, fonts, new GlassSceneState { Look = 1 }, false, out _);
        await Assert.That(GlassDrawn(host)).IsGreaterThan(0);
        host.Compositor.Software = true;
        await Assert.That(GlassDrawn(host)).IsEqualTo(0);
    }

    // The glass looks the frame's scene asks the renderer to draw, each a backdrop to blur.
    private static int GlassDrawn(HeadlessHost host)
    {
        var scene = new CushtyUI.Scene.Scene();
        host.Compositor.Tick(0);
        host.Compositor.BuildScene(scene, 0);
        return scene.Glasses.Length;
    }
}
