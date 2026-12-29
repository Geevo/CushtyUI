using System.Numerics;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Motion;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>Vector paths: SVG path data, arcs, and the area fills and strokes cover.</summary>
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
        VectorPath path = VectorPath.Parse("M0 0a5 5 0 105 5");
        string text = path.ToString();
        await Assert.That(text).EndsWith("5,5");
        int cubics = 0;
        foreach (PathVerb verb in path.Verbs)
        {
            if (verb == PathVerb.Cubic)
            {
                cubics++;
            }
        }

        await Assert.That(cubics).IsEqualTo(3); // 270°
        // The large arc anticlockwise (sweep 0, y down) from (0, 0) to (5, 5) is centred on (0, 5).
        await Assert.That(MaxRadiusError(path, new Vector2(0, 5), 5)).IsLessThan(0.01f);
    }

    // A circle and then path data in one builder make the path the two would as one string of data.
    [Test]
    public async Task ABuilderTakesPathDataAfterAShape()
    {
        VectorPath built = new PathBuilder().Circle(12, 12, 4).Path("M2 2h4v4h-4z").Build();
        VectorPath parsed = VectorPath.Parse("M16 12A4 4 0 0 1 8 12A4 4 0 0 1 16 12ZM2 2h4v4h-4z");
        await Assert.That(built.Verbs.SequenceEqual(parsed.Verbs)).IsTrue();
        await Assert.That(built.Points.SequenceEqual(parsed.Points)).IsTrue();
        await Assert.That(built.Verbs.Length).IsGreaterThan(5);
    }

    [Test]
    public async Task CirclesAreWithinAHundredthOfTheirRadius()
    {
        VectorPath circle = new PathBuilder().Circle(12, 12, 10).Build();
        await Assert.That(MaxRadiusError(circle, new Vector2(12, 12), 10)).IsLessThan(0.01f);
    }

    private static float MaxRadiusError(VectorPath path, Vector2 centre, float radius)
    {
        float max = 0;
        ReadOnlySpan<Vector2> pts = path.Points;
        int pi = 0;
        Vector2 cur = default;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.Move or PathVerb.Line:
                    cur = pts[pi++];
                    break;
                case PathVerb.Cubic:
                    for (float along = 0.125f; along < 1; along += 0.125f)
                    {
                        float rest = 1 - along;
                        Vector2 point = rest * rest * rest * cur
                            + 3 * rest * rest * along * pts[pi]
                            + 3 * rest * along * along * pts[pi + 1]
                            + along * along * along * pts[pi + 2];
                        max = MathF.Max(max, MathF.Abs(Vector2.Distance(point, centre) - radius));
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
        VectorPath first = VectorPath.Parse("M1 1L5 5"), second = VectorPath.Parse("M1 1L5 5");
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(ReferenceEquals(first.WithStroke(2), second.WithStroke(2))).IsTrue();
        await Assert.That(ReferenceEquals(first.WithStroke(2), first.WithStroke(3))).IsFalse();
        await Assert.That(ReferenceEquals(first, VectorPath.Parse("M1 1L5 5", 24, FillRule.EvenOdd))).IsFalse();
        await Assert.That(VectorPath.Find(first.Id)).IsSameReferenceAs(first);
    }

    /// <summary>Total coverage in pixels (exact-area anti-aliasing: the drawn area).</summary>
    private static double Area(VectorPath path, float scale = 1)
    {
        var rasterizer = new PathRasterizer();
        if (!rasterizer.Rasterize(path, scale, out _, out _))
        {
            return 0;
        }

        long sum = 0;
        for (int i = 0; i < rasterizer.Width * rasterizer.Height; i++)
        {
            sum += rasterizer.Coverage[i];
        }

        return sum / 255.0 / (scale * scale);
    }

    [Test]
    public async Task APixelAlignedSquareCoversExactlyItsPixels()
    {
        var rasterizer = new PathRasterizer();
        await Assert.That(rasterizer.Rasterize(VectorPath.Parse("M2 3H12V13H2Z", 16), 1, out int left, out int top))
            .IsTrue();
        await Assert.That((left, top, rasterizer.Width, rasterizer.Height)).IsEqualTo((2, 3, 10, 10));
        for (int i = 0; i < 100; i++)
        {
            await Assert.That(rasterizer.Coverage[i]).IsEqualTo((byte)255);
        }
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
        // Same winding: non-zero fills the hole.
        await Assert.That(Math.Abs(Area(Icons.Disc, 4) / disc - 1)).IsLessThan(0.005);
        // Even-odd: a hole.
        await Assert.That(Math.Abs(Area(Icons.Ring, 4) / ring - 1)).IsLessThan(0.005);
        // Non-zero with the inner circle wound the other way: a hole too.
        VectorPath opposite = VectorPath.Parse(
            "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 1 12 17A5 5 0 1 1 12 7Z");
        await Assert.That(Math.Abs(Area(opposite, 4) / ring - 1)).IsLessThan(0.005);
    }

    [Test]
    [Arguments(LineCap.Butt, 24.0)]
    [Arguments(LineCap.Square, 28.0)]
    [Arguments(LineCap.Round, 24 + Math.PI)]
    public async Task StrokeCapsAddTheirArea(LineCap cap, double area)
    {
        VectorPath path = VectorPath.Parse("M2 8H14", 16).WithStroke(2, cap);
        await Assert.That(Math.Abs(Area(path, 4) - area) / area).IsLessThan(0.005);
    }

    [Test]
    [Arguments(LineJoin.Miter, 80.0)]                     // 12² − 8²
    [Arguments(LineJoin.Bevel, 78.0)]                     // four half-pixel corners cut
    [Arguments(LineJoin.Round, 80 - 4 * (1 - Math.PI / 4))]
    public async Task StrokeJoinsAreUnionedWithoutDoubleCounting(LineJoin join, double area)
    {
        VectorPath path = VectorPath.Parse("M3 3H13V13H3Z", 16).WithStroke(2, LineCap.Butt, join);
        await Assert.That(Math.Abs(Area(path, 4) - area) / area).IsLessThan(0.005);
    }

    // A chart drawn as one picture is painted again at each change of it: every shape of it is filled in once, and each
    // pixel is still the layers' colours over one another in order, see-through ones, edges and holes included.
    [Test]
    public async Task APicturesShapesAreFilledOnceAndBlendedInOrder()
    {
        var view = new RectF(0, 0, 160, 90);
        VectorPath area = VectorPath.Parse("M0 90L20 30L60 70L100 20L160 60V90z", view);
        VectorPath ring = VectorPath.Parse("M30 10h60v60h-60zM45 25h30v30h-30z", view, FillRule.EvenOdd);
        IconLayer[] layers =
        [
            new(VectorPath.Parse("M0 30.5h160M0 60.25h160", view).WithStroke(1), new ColorF(0.5f, 0.5f, 0.5f, 0.4f)),
            new(area, new ColorF(0.1f, 0.6f, 1, 0.3f)),
            new(ring, new ColorF(1, 0.2f, 0.1f)),
            new(VectorPath.Parse("M0 0L160 90", view).WithStroke(3), new ColorF(0, 1, 0, 0.7f))
        ];
        var cache = new GlyphCache(NoGlyphs.Instance);
        GlyphEntry picture = cache.GetPath(VectorPath.Layered(view, layers).Id, 1.5f, 160);
        await Assert.That(cache.ShapesFilled).IsEqualTo(layers.Length);

        var expected = new byte[picture.Width * picture.Height * 4];
        var rasterizer = new PathRasterizer();
        foreach (IconLayer layer in layers)
        {
            rasterizer.Rasterize(layer.Path, 1.5f, out int left, out int top);
            for (int i = 0; i < rasterizer.Width * rasterizer.Height; i++)
            {
                int column = left - picture.Left + (i % rasterizer.Width);
                int row = top + picture.Top + (i / rasterizer.Width);
                Span<byte> pixel = expected.AsSpan(((row * picture.Width) + column) * 4, 4);
                float alpha = layer.Color.A * (rasterizer.Coverage[i] / 255f);
                pixel[0] = Over(layer.Color.B * alpha, pixel[0], alpha);
                pixel[1] = Over(layer.Color.G * alpha, pixel[1], alpha);
                pixel[2] = Over(layer.Color.R * alpha, pixel[2], alpha);
                pixel[3] = Over(alpha, pixel[3], alpha);
            }
        }

        int wrongRows = 0;
        AtlasPage page = cache.Color!;
        for (int row = 0; row < picture.Height; row++)
        {
            int at = (((picture.Y + row) * page.Size) + picture.X) * 4;
            ReadOnlySpan<byte> drawn = page.Pixels.AsSpan(at, picture.Width * 4);
            wrongRows += drawn.SequenceEqual(expected.AsSpan(row * picture.Width * 4, picture.Width * 4)) ? 0 : 1;
        }

        await Assert.That(wrongRows).IsEqualTo(0);

        static byte Over(float source, byte below, float alpha) =>
            (byte)Math.Clamp(MathF.Round((source * 255) + (below * (1 - alpha))), 0, 255);
    }

    // An icon of several shapes in colours of their own, as a file-kind icon or an SVG of filled shapes is: one
    // element, each layer over the one before, a gradient across a layer, and the element's text colour not tinting
    // it. Circle and Rect give SVG's shapes, the same path for the same arguments.
    [Test]
    public async Task ALayeredIconDrawsEachLayerInItsOwnColour()
    {
        await Assert.That(VectorPath.Circle(12, 12, 6)).IsSameReferenceAs(VectorPath.Circle(12, 12, 6));
        await Assert.That(VectorPath.Rect(0, 20, 24, 4)).IsSameReferenceAs(VectorPath.Rect(0, 20, 24, 4));
        var red = new ColorF(1, 0, 0);
        var blue = new ColorF(0, 0, 1);
        var shade = new IconGradient(new Vector2(0, 0), new Vector2(24, 0), new ColorF(0, 1, 0), new ColorF(1, 1, 0));
        VectorPath icon = VectorPath.Layered(
            24,
            new IconLayer(VectorPath.Rect(0, 0, 24, 24, radius: 2), red),
            new IconLayer(VectorPath.Circle(12, 10, 6), blue),
            new IconLayer(VectorPath.Rect(0, 20, 24, 4), Gradient: shade));
        using var host = new HeadlessHost(
            new SceneApp(ui =>
            {
                ui.Root.Fill(ui.Theme.Background);
                ui.Icon(icon).Id(1).Size(96, 96).Label("Kind").Role(Role.Image).TextColor(ui.Theme.Accent);
            }),
            new HeadlessOptions { Width = 200, Height = 200 });
        host.Settle();
        RgbaImage shot = host.Capture();
        RectF box = host.Find("Kind", Role.Image).Bounds;
        string Probe(float x, float y)
        {
            Span<byte> pixel = shot.Pixel((int)(box.X + (x * 4)), (int)(box.Y + (y * 4)));
            return $"{pixel[0]},{pixel[1]},{pixel[2]}";
        }

        await Assert.That(Probe(3, 3)).IsEqualTo("255,0,0").Because("the first layer, in its colour");
        await Assert.That(Probe(12, 10)).IsEqualTo("0,0,255").Because("the circle over it");
        // Green to yellow from left to right: red rises with x (1.1 of 24 is 12 of 255, 22.9 is 243).
        await Assert.That(Probe(1, 22)).IsEqualTo("12,255,0").Because("the gradient near its start");
        await Assert.That(Probe(12, 22)).IsEqualTo("129,255,0").Because("halfway");
        await Assert.That(Probe(22.9f, 22)).IsEqualTo("243,255,0").Because("near its end");
    }

    // A layer can take its colour from the theme, be cut to a clip, and have a gradient in its own bounds, as SVG's
    // default objectBoundingBox: the left half is red in dark and blue in light, the top right a square cut to a
    // circle, the bottom right a band whose red rises from its top to its bottom.
    [Test]
    public async Task ALayerTakesAThemeColourAClipAndAGradientInItsOwnBounds()
    {
        var red = new ColorF(1, 0, 0);
        var blue = new ColorF(0, 0, 1);
        var green = new ColorF(0, 1, 0);
        VectorPath icon = VectorPath.Layered(
            24,
            new IconLayer(VectorPath.Rect(0, 0, 12, 24), ThemeColor: theme => ((Theme)theme).IsDark ? red : blue),
            new IconLayer(VectorPath.Rect(12, 0, 12, 12), green, Clip: VectorPath.Circle(18, 6, 4)),
            new IconLayer(VectorPath.Rect(12, 14, 12, 8), Gradient: IconGradient.Down(blue, new ColorF(1, 0, 1))));
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background);
            ui.Icon(icon).Id(1).Size(96, 96).Label("Kind").Role(Role.Image);
        })
        {
            Theme = Theme.Dark,
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 200, Height = 200 });
        host.Settle();
        RgbaImage shot = host.Capture();
        RectF box = host.Find("Kind", Role.Image).Bounds;
        string Probe(float x, float y)
        {
            Span<byte> pixel = shot.Pixel((int)(box.X + (x * 4)), (int)(box.Y + (y * 4)));
            return $"{pixel[0]},{pixel[1]},{pixel[2]}";
        }

        string background = Probe(30, 12);
        await Assert.That(Probe(6, 12)).IsEqualTo("255,0,0").Because("the themed layer in the dark theme");
        await Assert.That(Probe(18, 6)).IsEqualTo("0,255,0").Because("inside the clip");
        await Assert.That(Probe(13, 1)).IsEqualTo(background).Because("the square's corner, outside the clip");
        // 8 units of band at 4 px each: red 0.5 / 32 of the way at its top row, 31.5 / 32 at its bottom.
        await Assert.That(Probe(18, 14)).IsEqualTo("4,0,255").Because("the band's top");
        await Assert.That(Probe(18, 18)).IsEqualTo("131,0,255").Because("halfway down the band");
        await Assert.That(Probe(18, 21.9f)).IsEqualTo("251,0,255").Because("the band's bottom");

        app.Theme = Theme.Light;
        host.Settle();
        shot = host.Capture();
        await Assert.That(Probe(6, 12)).IsEqualTo("0,0,255").Because("the themed layer in the light theme");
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
