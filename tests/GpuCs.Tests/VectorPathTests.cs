using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.UI;

namespace GpuCs.Tests;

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
