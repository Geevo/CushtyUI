using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;

namespace GpuCs.Tests;

internal static class Icons
{
    // Shapes drawn for these tests (not taken from an icon set).
    public static readonly VectorPath Heart = VectorPath.Parse("M12 21C12 21 3 14.5 3 8.5A4.5 4.5 0 0 1 12 6A4.5 4.5 0 0 1 21 8.5C21 14.5 12 21 12 21Z");
    public static readonly VectorPath Ring = VectorPath.Parse("M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 1 12 17A5 5 0 1 1 12 7Z", 24, FillRule.EvenOdd);
    public static readonly VectorPath Disc = VectorPath.Parse("M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 0 12 17A5 5 0 1 0 12 7Z");
    public static readonly VectorPath Check = VectorPath.Parse("M4 12l5 5L20 6").WithStroke(2.5f, LineCap.Round, LineJoin.Round);
    public static readonly VectorPath Plus = VectorPath.Parse("M12 5v14M5 12h14").WithStroke(2, LineCap.Square);
    public static readonly VectorPath Frame = new PathBuilder().Rect(3, 3, 18, 18, 4).Build(24, stroke: new PathStroke(2));
    public static readonly VectorPath Zigzag = VectorPath.Parse("M2 18L7 6L12 18L17 6L22 18").WithStroke(2, LineCap.Butt, LineJoin.Miter);
    public static readonly VectorPath Bevel = VectorPath.Parse("M2 18L7 6L12 18L17 6L22 18").WithStroke(2, LineCap.Butt, LineJoin.Bevel);
    public static readonly VectorPath Wave = VectorPath.Parse("M3 12Q7.5 3 12 12T21 12").WithStroke(2, LineCap.Round);
    public static readonly VectorPath Star = BuildStar();

    private static VectorPath BuildStar()
    {
        var b = new PathBuilder();
        for (int i = 0; i < 10; i++)
        {
            float a = -MathF.PI / 2 + i * MathF.PI / 5, r = i % 2 == 0 ? 10 : 4.2f;
            float x = 12 + r * MathF.Cos(a), y = 12.5f + r * MathF.Sin(a);
            if (i == 0) b.MoveTo(x, y);
            else b.LineTo(x, y);
        }
        return b.Close().Build(24);
    }

    public static readonly VectorPath[] All = [Heart, Star, Ring, Disc, Check, Plus, Frame, Zigzag, Bevel, Wave];

    /// <summary>Every icon at 16, 24 and 48 px on a light row, then in colours on a dark one.</summary>
    public static void Scene(Ui<Msg> ui) => Scene(ui, 0, 0);

    public static void Scene(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(12).Fill(new ColorF(0.95f, 0.95f, 0.97f));
        var ink = new ColorF(0.1f, 0.12f, 0.18f);
        foreach (float size in (ReadOnlySpan<float>)[16, 24, 48])
            using (ui.Row().Gap(12).Begin())
                foreach (VectorPath p in All)
                    ui.Icon(p).Size(size, size).TextColor(ink).Role(Role.Decoration);
        using (ui.Row().Gap(12).Padding(8).Fill(new ColorF(0.12f, 0.13f, 0.16f)).Radius(8).Begin())
        {
            ui.Icon(Heart).Size(32, 32).TextColor(new ColorF(0.95f, 0.3f, 0.4f)).Label("Favourite");
            ui.Icon(Star).Size(32, 32).TextColor(new ColorF(1f, 0.8f, 0.2f)).Label("Star");
            ui.Icon(Check).Size(32, 32).TextColor(new ColorF(0.3f, 0.85f, 0.5f)).Label("Done");
            ui.Icon(Ring).Size(64, 32).TextColor(new ColorF(0.4f, 0.6f, 1f)).Role(Role.Decoration); // fitted: centred 32×32
            ui.Icon(Wave).Width(60).TextColor(new ColorF(1f, 1f, 1f, 0.6f)).Role(Role.Decoration); // height from the aspect
        }
    }
}

public class VectorPathTests
{
    [Test]
    [Arguments("M1 2L3 4", "M1,2 L3,4")]
    [Arguments("m1 1 2 0 0 2z", "M1,1 L3,1 L3,3 Z")]
    [Arguments("M1 1h4v3H0V0", "M1,1 L5,1 L5,4 L0,4 L0,0")]
    [Arguments("M.5.5L-1-1e1", "M0.5,0.5 L-1,-10")]
    [Arguments("M 1,2 l 3 , 4", "M1,2 L4,6")]
    [Arguments("M0 0Q3 3 6 0", "M0,0 C2,2 4,2 6,0")]
    [Arguments("M0 0C0 1 1 2 2 2S4 3 4 4", "M0,0 C0,1 1,2 2,2 C3,2 4,3 4,4")]
    [Arguments("M0 0Q1 1 2 0T4 0", "M0,0 C0.667,0.667 1.333,0.667 2,0 C2.667,-0.667 3.333,-0.667 4,0")]
    [Arguments("M0 0L1 0Z L0 1", "M0,0 L1,0 Z M0,0 L0,1")]
    [Arguments("M0 0M2 2L3 3", "M2,2 L3,3")]
    [Arguments("M1 1e2L2 2", "M1,100 L2,2")]
    public async Task SvgPathDataParses(string data, string expected)
    {
        await Assert.That(new PathBuilderParse(data).Result).IsEqualTo(expected);
    }

    // Parse interns; a fresh builder each time keeps the cases independent of one another.
    private readonly struct PathBuilderParse(string data)
    {
        public string Result => VectorPath.Parse(data, 100).ToString();
    }

    [Test]
    [Arguments("M1")]
    [Arguments("M1 2X3")]
    [Arguments("M0 0A1 1 0 2 0 3 3")]
    [Arguments("1 2")]
    [Arguments("M0 0Z 1")]
    public async Task MalformedPathDataThrows(string data)
    {
        await Assert.That(() => VectorPath.Parse(data)).Throws<FormatException>();
    }

    [Test]
    public async Task ArcsWithCompactFlagsBecomeCubicsOnTheEllipse()
    {
        // "a5 5 0 105 5": large arc, sweep 0, flags and the next number written together.
        VectorPath p = VectorPath.Parse("M0 0a5 5 0 105 5");
        string s = p.ToString();
        await Assert.That(s).EndsWith("5,5");
        int cubics = 0;
        foreach (PathVerb v in p.Verbs) if (v == PathVerb.Cubic) cubics++;
        await Assert.That(cubics).IsEqualTo(3); // 270°
        // The large arc anticlockwise (sweep 0, y down) from (0, 0) to (5, 5) is centred on (0, 5).
        await Assert.That(MaxRadiusError(p, new Vector2(0, 5), 5)).IsLessThan(0.01f);
    }

    [Test]
    public async Task CirclesAreWithinAHundredthOfTheirRadius()
    {
        VectorPath p = new PathBuilder().Circle(12, 12, 10).Build();
        await Assert.That(MaxRadiusError(p, new Vector2(12, 12), 10)).IsLessThan(0.01f);
    }

    private static float MaxRadiusError(VectorPath p, Vector2 centre, float r)
    {
        float max = 0;
        ReadOnlySpan<Vector2> pts = p.Points;
        int pi = 0;
        Vector2 cur = default;
        foreach (PathVerb v in p.Verbs)
        {
            switch (v)
            {
                case PathVerb.Move or PathVerb.Line: cur = pts[pi++]; break;
                case PathVerb.Cubic:
                    for (float t = 0.125f; t < 1; t += 0.125f)
                    {
                        float u = 1 - t;
                        Vector2 q = u * u * u * cur + 3 * u * u * t * pts[pi] + 3 * u * t * t * pts[pi + 1] + t * t * t * pts[pi + 2];
                        max = MathF.Max(max, MathF.Abs(Vector2.Distance(q, centre) - r));
                    }
                    cur = pts[pi + 2];
                    pi += 3;
                    break;
            }
        }
        return max;
    }

    [Test]
    public async Task ParseAndWithStrokeReturnTheSamePathForTheSameArguments()
    {
        VectorPath a = VectorPath.Parse("M1 1L5 5"), b = VectorPath.Parse("M1 1L5 5");
        await Assert.That(ReferenceEquals(a, b)).IsTrue();
        await Assert.That(ReferenceEquals(a.WithStroke(2), b.WithStroke(2))).IsTrue();
        await Assert.That(ReferenceEquals(a.WithStroke(2), a.WithStroke(3))).IsFalse();
        await Assert.That(ReferenceEquals(a, VectorPath.Parse("M1 1L5 5", 24, FillRule.EvenOdd))).IsFalse();
        await Assert.That(VectorPath.Find(a.Id)).IsSameReferenceAs(a);
    }

    /// <summary>Total coverage in pixels (exact-area anti-aliasing: the drawn area).</summary>
    private static double Area(VectorPath p, float scale = 1)
    {
        var r = new PathRasterizer();
        if (!r.Rasterize(p, scale, out _, out _)) return 0;
        long sum = 0;
        for (int i = 0; i < r.Width * r.Height; i++) sum += r.Coverage[i];
        return sum / 255.0 / (scale * scale);
    }

    [Test]
    public async Task APixelAlignedSquareCoversExactlyItsPixels()
    {
        var r = new PathRasterizer();
        await Assert.That(r.Rasterize(VectorPath.Parse("M2 3H12V13H2Z", 16), 1, out int left, out int top)).IsTrue();
        await Assert.That((left, top, r.Width, r.Height)).IsEqualTo((2, 3, 10, 10));
        for (int i = 0; i < 100; i++) await Assert.That(r.Coverage[i]).IsEqualTo((byte)255);
    }

    [Test]
    [Arguments("M2.5 2.5H12.5V12.5H2.5Z", 100.0)]                  // half-pixel offset: same area
    [Arguments("M2.25 2H12.75V7L2.25 13Z", 10.5 * 8)]             // a trapezoid with a slanted edge
    public async Task FilledPolygonsCoverTheirArea(string data, double area)
    {
        await Assert.That(Math.Abs(Area(VectorPath.Parse(data, 16)) - area)).IsLessThan(0.25);
    }

    [Test]
    public async Task CirclesRingsAndFillRulesCoverTheirArea()
    {
        // At 4 px per unit: a radius-40 px disc. Flattening keeps within 0.1 px, about 0.5% of the area.
        double disc = Math.PI * 100, ring = Math.PI * (100 - 25);
        await Assert.That(Math.Abs(Area(Icons.Disc, 4) / disc - 1)).IsLessThan(0.005);    // same winding: non-zero fills the hole
        await Assert.That(Math.Abs(Area(Icons.Ring, 4) / ring - 1)).IsLessThan(0.005);    // even-odd: a hole
        // Non-zero with the inner circle wound the other way: a hole too.
        VectorPath opposite = VectorPath.Parse("M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 1 12 17A5 5 0 1 1 12 7Z");
        await Assert.That(Math.Abs(Area(opposite, 4) / ring - 1)).IsLessThan(0.005);
    }

    [Test]
    [Arguments(LineCap.Butt, 24.0)]
    [Arguments(LineCap.Square, 28.0)]
    [Arguments(LineCap.Round, 24 + Math.PI)]
    public async Task StrokeCapsAddTheirArea(LineCap cap, double area)
    {
        VectorPath p = VectorPath.Parse("M2 8H14", 16).WithStroke(2, cap);
        await Assert.That(Math.Abs(Area(p, 4) - area) / area).IsLessThan(0.005);
    }

    [Test]
    [Arguments(LineJoin.Miter, 80.0)]                     // 12² − 8²
    [Arguments(LineJoin.Bevel, 78.0)]                     // four half-pixel corners cut
    [Arguments(LineJoin.Round, 80 - 4 * (1 - Math.PI / 4))]
    public async Task StrokeJoinsAreUnionedWithoutDoubleCounting(LineJoin join, double area)
    {
        VectorPath p = VectorPath.Parse("M3 3H13V13H3Z", 16).WithStroke(2, LineCap.Butt, join);
        await Assert.That(Math.Abs(Area(p, 4) - area) / area).IsLessThan(0.005);
    }

    [Test]
    public async Task AMiterPastItsLimitBecomesABevel()
    {
        // A 7° hairpin: the miter would be 16 widths long, over the limit of 4.
        VectorPath sharp = VectorPath.Parse("M11 20L12 4L13 20", 24);
        double miter = Area(sharp.WithStroke(2, LineCap.Butt, LineJoin.Miter), 4);
        double bevel = Area(sharp.WithStroke(2, LineCap.Butt, LineJoin.Bevel), 4);
        await Assert.That(Math.Abs(miter - bevel)).IsLessThan(0.01);
        double allowed = Area(sharp.WithStroke(2, LineCap.Butt, LineJoin.Miter, 20), 4);
        await Assert.That(allowed).IsGreaterThan(bevel + 2);
    }
}

public class EffectsTests
{
    private static HeadlessHost Host(Action<Ui<Msg>> render, int w = 400, int h = 300, float scale = 1) =>
        new(new SceneApp(render), new HeadlessOptions { Width = w, Height = h, Scale = scale });

    [Test]
    public async Task IconsMatchTheirGolden()
    {
        using var host = Host(Icons.Scene, 620, 220);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "icons");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task IconsAtTwiceTheScaleMatchTheirGolden()
    {
        using var host = Host(Icons.Scene, 620, 220, 2);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "icons@2x");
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
        const float a = 0.6f, boxX = 60, boxW = 200;
        using var host = Host(ui =>
        {
            ui.Root.Fill(ColorF.White);
            ui.Box().Absolute(boxX, 40).Size(boxW, 200).Shadow(0, 0, blur, new ColorF(0, 0, 0, a));
        }, 400, 280, scale);
        host.Settle();
        RgbaImage img = host.Capture();
        double sigma = blur / 2.0, worst = 0;
        int y = (int)(140 * scale); // the middle of the box's height
        for (int px = (int)((boxX + boxW) * scale); px < (int)((boxX + boxW + 3 * blur) * scale); px++)
        {
            double d = (px + 0.5) / scale - (boxX + boxW);
            double alpha = a * 0.5 * Erfc(d / (sigma * Math.Sqrt(2)));
            double expected = 255 * (1 - alpha);
            worst = Math.Max(worst, Math.Abs(img.Pixel(px, y)[0] - expected));
        }
        await Assert.That(worst).IsLessThanOrEqualTo(3.0);
        // Under the box itself: cut out, the white shows through.
        await Assert.That(img.Pixel((int)((boxX + 20) * scale), y)[0]).IsEqualTo((byte)255);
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
            ui.Box().Absolute(240, 20).Size(200, 200).Radius(100).RadialGradient(white, white.WithAlpha(0), toEdges: true);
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
        double z = Math.Abs(x), t = 1 / (1 + 0.5 * z);
        double r = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418 + t * (-0.18628806
            + t * (0.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-0.82215223 + t * 0.17087277)))))))));
        return x >= 0 ? r : 2 - r;
    }

    [Test]
    [Arguments(7, 5)]
    [Arguments(-3, 11)]
    public async Task ShadowsGradientsAndIconsMoveUnchangedByAnIntegerTranslation(int dx, int dy)
    {
        void Both(Ui<Msg> ui, float ox, float oy)
        {
            Scenes.Effects(ui, ox, oy);
            using (ui.Row().Absolute(0, 166).Gap(8).Begin()) // placed in the padded root: it moves with it
                foreach (VectorPath p in Icons.All)
                    ui.Icon(p).Size(20, 20).TextColor(new ColorF(0.1f, 0.1f, 0.2f)).Role(Role.Decoration);
        }
        using var a = Host(ui => Both(ui, 0, 0), 420, 240);
        using var b = Host(ui => Both(ui, dx, dy), 420, 240);
        a.Settle();
        b.Settle();
        RgbaImage ia = a.Capture(), ib = b.Capture();
        int compared = 0, differing = 0;
        // Away from the right and bottom edges, which the padding moves the content towards.
        for (int y = 30; y < ia.Height - 20; y++)
            for (int x = 30; x < ia.Width - 20; x++)
            {
                compared++;
                Span<byte> p = ia.Pixel(x, y), q = ib.Pixel(x + dx, y + dy);
                for (int c = 0; c < 4; c++)
                    if (Math.Abs(p[c] - q[c]) > 1) { differing++; break; }
            }
        if (differing > 0) Headless.SaveFailure($"effects-translate{dx}_{dy}", ia, ib);
        await Assert.That(compared).IsGreaterThan(60_000);
        await Assert.That(differing).IsEqualTo(0);
    }

    [Test]
    public async Task AShadowAndGradientChangeAnimateThenSettleToTheirTarget()
    {
        bool raised = false;
        void Card(Ui<Msg> ui, bool up)
        {
            ui.Root.Padding(40).Fill(new ColorF(0.93f, 0.94f, 0.96f));
            ui.Box().Size(120, 80).Radius(10).Animate(SpringSpec.Smooth)
                .LinearGradient(up ? new ColorF(0.3f, 0.55f, 1f) : new ColorF(0.9f, 0.9f, 0.9f), up ? new ColorF(0.5f, 0.2f, 0.8f) : ColorF.White, up ? 90 : 180)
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
            ui.Root.Padding(40).Fill(ColorF.White);
            Element<Msg> e = ui.Box().Size(100, 60).Fill(ColorF.White).Animate(SpringSpec.Smooth);
            if (shadow) e.Shadow(0, 8, 16, new ColorF(0, 0, 0, 0.5f));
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
            ui.Root.Padding(24).Gap(16).Fill(new ColorF(0.93f, 0.94f, 0.96f));
            using (ui.Row().Gap(16).Begin())
                for (int i = 0; i < 6; i++)
                    ui.Box().Key(i + 1).Size(80, 60).Radius(10).Animate(SpringSpec.Smooth)
                        .LinearGradient(raised ? Scenes.Accent : ColorF.White, raised ? new ColorF(0.5f, 0.2f, 0.8f) : new ColorF(0.9f, 0.9f, 0.9f), raised ? 90 : 180)
                        .Shadow(0, raised ? 12 : 2, raised ? 28 : 4, new ColorF(0, 0, 0, raised ? 0.4f : 0.2f));
            using (ui.Row().Gap(8).Begin())
                foreach (VectorPath p in Icons.All)
                    ui.Icon(p).Size(24, 24).TextColor(raised ? Scenes.Accent : Scenes.Panel).Animate(SpringSpec.Smooth).Role(Role.Decoration);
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
                using (NoGc.Region()) host.Pump(); // the change (Render, sync, commands) and every frame of the motion
                if (round >= 2) worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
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
            using (var rows = ui.Column().Key(1).Grow().Virtualize(500, 32).Begin())
                for (int i = rows.First; i < rows.End; i++)
                    using (ui.Row().Key(i).Height(32).Gap(8).Padding(4).Begin())
                    {
                        ui.Icon(Icons.All[i % Icons.All.Length]).Size(24, 24).TextColor(Scenes.Accent).Role(Role.Decoration);
                        ui.Box().Grow().Height(24).Radius(4).Fill(Scenes.Panel).Shadow(0, 2, 6, new ColorF(0, 0, 0, 0.3f));
                    }
        }, 300, 300);
        host.Settle();
        long worst = 0;
        for (int i = 0; i < 240; i++)
        {
            host.Wheel(100, 150, 0, i < 120 ? 40 : -40);
            host.Clock.Set(host.Now + 1.0 / 60);
            long before = GC.GetAllocatedBytesForCurrentThread();
            using (NoGc.Region()) host.Pump();
            if (i >= 20) worst = Math.Max(worst, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        await Assert.That(host.Compositor.Glyphs!.PathCount).IsEqualTo(Icons.All.Length);
        await Allocations.AssertNone(worst);
    }

    private static int MaxDiff(RgbaImage a, RgbaImage b)
    {
        int max = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                Span<byte> p = a.Pixel(x, y), q = b.Pixel(x, y);
                for (int c = 0; c < 4; c++) max = Math.Max(max, Math.Abs(p[c] - q[c]));
            }
        return max;
    }
}
