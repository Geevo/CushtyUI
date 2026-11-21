using GpuCs.Imaging;

namespace GpuCs.Tests;

/// <summary>
/// An icon written at its own scale is drawn to fill its box, as XAML's PathIcon draws a geometry: An editor's file
/// icons mix 16-unit shapes with 512-unit ones in one set.
/// </summary>
public class VectorPathFitTests
{
    [Test]
    public async Task APathWrittenAt512UnitsFillsItsBox()
    {
        VectorPath icon = VectorPath.ParseToFit("M 100 100 H 612 V 612 H 100 Z");
        await Assert.That(icon.ViewBox).IsEqualTo(new RectF(100, 100, 512, 512));
    }

    [Test]
    public async Task AWidePathIsCentredInASquare()
    {
        VectorPath icon = VectorPath.ParseToFit("M 0 4 h 16 v 8 h -16 Z", FillRule.EvenOdd);
        await Assert.That(icon.ViewBox).IsEqualTo(new RectF(0, 0, 16, 16));
        await Assert.That(icon.Fill).IsEqualTo(FillRule.EvenOdd);
    }
}
